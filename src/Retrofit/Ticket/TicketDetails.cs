namespace Retrofit.Ticket;

/// `Version` rises with every change and is sent as the `ETag`. `Comments` and `History` are in chronological order.
internal sealed record TicketDetails(
    TicketSummary Summary,
    long Version,
    string Description,
    string? Resolution,
    IReadOnlyList<TicketComment> Comments,
    IReadOnlyList<TicketAuditEntry> History,
    IReadOnlyList<TicketLink> Links);
