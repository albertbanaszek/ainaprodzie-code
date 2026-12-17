using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Retrofit.Organization;
using Retrofit.Platform;

namespace Retrofit.Ticket;

/// The ticket reads and writes: every read goes through `TicketQueries`, which enforces what the caller may see (ADR 0001), and
/// every write through `TicketCommands` (ADR 0002). The handlers only bind the request and set the headers of the answer.
internal static class TicketEndpoints
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var tickets = routes.MapGroup("/api/tickets");
        tickets.MapGet("", List)
            .WithName("list")
            .Produces<TicketPage>(StatusCodes.Status200OK, "application/json");
        tickets.MapGet("/counts", Counts)
            .WithName("counts")
            .Produces<TicketCounts>(StatusCodes.Status200OK, "application/json");
        tickets.MapGet("/customer-counts", CustomerCounts)
            .WithName("customerCounts")
            .Produces<CustomerTicketCounts>(StatusCodes.Status200OK, "application/json");
        tickets.MapGet("/{reference}", Details)
            .WithName("details")
            .Produces<TicketDetails>(StatusCodes.Status200OK, "application/json");
        tickets.MapPost("", Create)
            .WithName("create")
            .Produces<TicketDetails>(StatusCodes.Status201Created, "application/json");
        tickets.MapPost("/{reference}/comments", AddComment)
            .WithName("addComment")
            .Produces<TicketDetails>(StatusCodes.Status201Created, "application/json");
        tickets.MapPost("/{reference}/close", Close)
            .WithName("close")
            .Produces<TicketDetails>(StatusCodes.Status200OK, "application/json");
        tickets.MapPatch("/{reference}", Update)
            .WithName("update")
            .Produces<TicketDetails>(StatusCodes.Status200OK, "application/json");
        tickets.MapPut("/{reference}/links/{linkedReference}", Link)
            .WithName("link")
            .Produces<TicketDetails>(StatusCodes.Status200OK, "application/json");
        tickets.MapDelete("/{reference}/links/{linkedReference}", Unlink)
            .WithName("unlink")
            .Produces<TicketDetails>(StatusCodes.Status200OK, "application/json");
    }

    // The query is read from the raw query string: Spring's conversions are not the ones minimal APIs bind by.
    private static async Task<TicketPage> List(HttpContext context, CallerLookup callers, TicketQueries queries)
    {
        var (filter, page) = TicketListRequest.Bind(context.Request);
        var caller = await callers.Current(context.User, context.RequestAborted);
        return await queries.List(caller.Id, filter, page, context.RequestAborted);
    }

    private static async Task<TicketCounts> Counts(HttpContext context, CallerLookup callers, TicketQueries queries)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        return await queries.Counts(caller.Id, context.RequestAborted);
    }

    private static async Task<CustomerTicketCounts> CustomerCounts(HttpContext context, CallerLookup callers, TicketQueries queries)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        return await queries.CustomerCounts(caller.Id, context.RequestAborted);
    }

    private static async Task<TicketDetails> Details(string reference, HttpContext context, CallerLookup callers, TicketQueries queries)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await queries.Find(caller, reference, context.RequestAborted)
            ?? throw TicketProblems.NotFound(reference);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<IResult> Create(HttpContext context, CallerLookup callers, TicketCommands commands)
    {
        var body = await ReadBody<CreateTicketRequest>(context);
        var caller = await callers.Current(context.User, context.RequestAborted);
        var created = await commands.Create(caller.Id, body.Title, body.Description, body.Category, Header(context, IdempotencyKeys.Header),
            context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(created.Version);
        return TypedResults.Created("/api/tickets/" + created.Summary.Reference, created);
    }

    private static async Task<IResult> AddComment(string reference, HttpContext context, CallerLookup callers, TicketCommands commands)
    {
        var body = await ReadBody<AddCommentRequest>(context);
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await commands.AddComment(caller.Id, reference, body.Body, body.Internal, Header(context, IdempotencyKeys.Header),
            context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return TypedResults.Json(details, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<TicketDetails> Close(string reference, HttpContext context, CallerLookup callers, TicketCommands commands)
    {
        var body = await ReadBody<CloseTicketRequest>(context, required: false);
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await commands.Close(caller.Id, reference, body?.Resolution, Header(context, HeaderNames.IfMatch), context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    // Read by hand: the body is a merge patch, where a field sent as `null` differs from one left out, and a body that
    // is not JSON, not an object or of the wrong media type is refused before the ticket is looked up.
    private static async Task<TicketDetails> Update(string reference, HttpContext context, CallerLookup callers, TicketCommands commands)
    {
        var body = await ReadJson(context, required: true)
            is { ValueKind: JsonValueKind.Object } patch ? patch : throw Unreadable();
        TicketChanges.Field<string> title, description;
        TicketChanges changes;
        try
        {
            title = TicketChanges.Text(body, "title");
            description = TicketChanges.Text(body, "description");
            changes = TicketChanges.Read(body);
        }
        catch (ProblemException wrongType) when (wrongType.Status == StatusCodes.Status400BadRequest)
        {
            // The command-side message names the field; the answer is the one for any unreadable body.
            throw Unreadable();
        }

        var editsContent = !(title is TicketChanges.Field<string>.Absent && description is TicketChanges.Field<string>.Absent);
        if (editsContent && !changes.IsEmpty)
        {
            RefuseCombined(title, description);
        }

        var caller = await callers.Current(context.User, context.RequestAborted);
        var ifMatch = Header(context, HeaderNames.IfMatch);
        var details = editsContent
            ? await commands.Edit(caller.Id, reference, title, description, ifMatch, context.RequestAborted)
            : await commands.Update(caller.Id, reference, changes, ifMatch, context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<TicketDetails> Link(string reference, string linkedReference, HttpContext context,
        CallerLookup callers, TicketCommands commands)
    {
        var body = await ReadBody<LinkTicketRequest>(context);
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await commands.Link(caller.Id, reference, linkedReference, body.Type, context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<TicketDetails> Unlink(string reference, string linkedReference, HttpContext context, CallerLookup callers,
        TicketCommands commands)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await commands.Unlink(caller.Id, reference, linkedReference, context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    /// Editing the content and changing the other fields are separate commands, each with its own permission, so a PATCH
    /// body sends one group or the other. The refusal names each content field sent and depends on the body alone, so it
    /// comes before the ticket is looked up.
    private static void RefuseCombined(TicketChanges.Field<string> title, TicketChanges.Field<string> description)
    {
        var errors = new List<FieldError>();
        if (title is not TicketChanges.Field<string>.Absent)
        {
            errors.Add(NotCombinable("title"));
        }

        if (description is not TicketChanges.Field<string>.Absent)
        {
            errors.Add(NotCombinable("description"));
        }

        Validations.ThrowIfInvalid(errors);
    }

    private static FieldError NotCombinable(string field) =>
        new(field, "field.not-combinable", "Send the title and description without other fields.");

    /// The body of a request, which Spring read from `application/json` only: another media type is a 415 (a request
    /// without a content type and without a body is allowed when the body is optional) and a body that is empty, not JSON
    /// or of the wrong shape is a 400. Read here rather than bound, because the framework answers a body of another media
    /// type with a 405 once the route carries a body parameter.
    private static async Task<T> ReadBody<T>(HttpContext context)
        where T : class =>
        await ReadBody<T>(context, required: true) ?? throw Unreadable();

    private static async Task<T?> ReadBody<T>(HttpContext context, bool required)
        where T : class
    {
        if (await ReadJson(context, required) is not { } json)
        {
            return null;
        }

        try
        {
            return json.Deserialize<T>(context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions) ?? (required ? throw Unreadable() : null);
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    private static async Task<JsonElement?> ReadJson(HttpContext context, bool required)
    {
        var request = context.Request;
        var ct = context.RequestAborted;
        using var buffer = new MemoryStream();
        var json = MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            && mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
        if (!json && (required || !string.IsNullOrEmpty(request.ContentType)))
        {
            throw new BadHttpRequestException("Unsupported media type.", StatusCodes.Status415UnsupportedMediaType);
        }

        await request.Body.CopyToAsync(buffer, ct);
        if (buffer.Length == 0)
        {
            return required ? throw Unreadable() : null;
        }

        if (!json)
        {
            throw new BadHttpRequestException("Unsupported media type.", StatusCodes.Status415UnsupportedMediaType);
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
            return document.RootElement.ValueKind == JsonValueKind.Null && !required ? null : document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    private static ProblemException Unreadable() => ProblemException.MalformedRequest("The request body could not be read.");

    /// The raw value of a header the command interprets itself; null when it is not sent.
    private static string? Header(HttpContext context, string name) =>
        context.Request.Headers.TryGetValue(name, out var values) && values.Count > 0 ? values.ToString() : null;
}
