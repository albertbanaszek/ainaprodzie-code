using Retrofit.Organization;

namespace Retrofit.Ticket;

/// The ticket reads: every handler goes through `TicketQueries`, which enforces what the caller may see (ADR 0001).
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
}
