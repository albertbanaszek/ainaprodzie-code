namespace Retrofit.Ticket;

/// `Total` is the number of tickets on all pages together.
internal sealed record TicketPage(IReadOnlyList<TicketSummary> Items, long Total);
