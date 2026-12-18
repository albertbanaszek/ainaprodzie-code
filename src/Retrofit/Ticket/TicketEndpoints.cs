using System.Text.Json;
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
    private static async Task<TicketPage> List(HttpContext context, TicketQueries queries)
    {
        var (filter, page) = TicketListRequest.Bind(context.Request);
        var callerId = CallerLookup.Id(context.User);
        return await queries.List(callerId, filter, page, context.RequestAborted);
    }

    private static async Task<TicketCounts> Counts(HttpContext context, TicketQueries queries)
    {
        var callerId = CallerLookup.Id(context.User);
        return await queries.Counts(callerId, context.RequestAborted);
    }

    private static async Task<CustomerTicketCounts> CustomerCounts(HttpContext context, TicketQueries queries)
    {
        var callerId = CallerLookup.Id(context.User);
        return await queries.CustomerCounts(callerId, context.RequestAborted);
    }

    private static async Task<TicketDetails> Details(string reference, HttpContext context, CallerLookup callers, TicketQueries queries)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        var details = await queries.Find(caller, reference, context.RequestAborted)
            ?? throw TicketProblems.NotFound(reference);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<IResult> Create(HttpContext context, TicketCommands commands)
    {
        var body = await RequestBodyReader.Read<CreateTicketRequest>(context);
        var callerId = CallerLookup.Id(context.User);
        var created = await commands.Create(callerId, body.Title, body.Description, body.Category, Header(context, IdempotencyKeys.Header),
            context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(created.Version);
        return TypedResults.Created("/api/tickets/" + created.Summary.Reference, created);
    }

    private static async Task<IResult> AddComment(string reference, HttpContext context, TicketCommands commands)
    {
        var body = await RequestBodyReader.Read<AddCommentRequest>(context);
        var callerId = CallerLookup.Id(context.User);
        var details = await commands.AddComment(callerId, reference, body.Body, body.Internal, Header(context, IdempotencyKeys.Header),
            context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return TypedResults.Json(details, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<TicketDetails> Close(string reference, HttpContext context, TicketCommands commands)
    {
        var body = await RequestBodyReader.Read<CloseTicketRequest>(context, required: false);
        var callerId = CallerLookup.Id(context.User);
        var details = await commands.Close(callerId, reference, body?.Resolution, Header(context, HeaderNames.IfMatch), context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    // Read by hand: the body is a merge patch, where a field sent as `null` differs from one left out, and a body that
    // is not JSON, not an object or of the wrong media type is refused before the ticket is looked up.
    private static async Task<TicketDetails> Update(string reference, HttpContext context, TicketCommands commands)
    {
        var body = await RequestBodyReader.ReadJson(context, required: true)
            is { ValueKind: JsonValueKind.Object } patch ? patch : throw RequestBodyReader.Unreadable();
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
            throw RequestBodyReader.Unreadable();
        }

        var editsContent = !(title is TicketChanges.Field<string>.Absent && description is TicketChanges.Field<string>.Absent);
        if (editsContent && !changes.IsEmpty)
        {
            RefuseCombined(title, description);
        }

        var callerId = CallerLookup.Id(context.User);
        var ifMatch = Header(context, HeaderNames.IfMatch);
        var details = editsContent
            ? await commands.Edit(callerId, reference, title, description, ifMatch, context.RequestAborted)
            : await commands.Update(callerId, reference, changes, ifMatch, context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<TicketDetails> Link(string reference, string linkedReference, HttpContext context,
        TicketCommands commands)
    {
        var body = await RequestBodyReader.Read<LinkTicketRequest>(context);
        var callerId = CallerLookup.Id(context.User);
        var details = await commands.Link(callerId, reference, linkedReference, body.Type, context.RequestAborted);
        context.Response.Headers.ETag = EntityTags.Format(details.Version);
        return details;
    }

    private static async Task<TicketDetails> Unlink(string reference, string linkedReference, HttpContext context,
        TicketCommands commands)
    {
        var callerId = CallerLookup.Id(context.User);
        var details = await commands.Unlink(callerId, reference, linkedReference, context.RequestAborted);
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

    /// The raw value of a header the command interprets itself; null when it is not sent.
    private static string? Header(HttpContext context, string name) =>
        context.Request.Headers.TryGetValue(name, out var values) && values.Count > 0 ? values.ToString() : null;
}
