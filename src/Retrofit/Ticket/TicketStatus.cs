namespace Retrofit.Ticket;

/// Spelled exactly as the `ticket_status_check` constraint spells it.
internal enum TicketStatus
{
    NEW,
    IN_PROGRESS,
    WAITING_FOR_CUSTOMER,
    RESOLVED,
    CLOSED,
}

internal static class TicketStatusRules
{
    /// Whether support staff may set `target` from this status (ADR 0004). Nothing returns to NEW, a resolved ticket
    /// only reopens, and CLOSED is reached only through close.
    public static bool CanMoveTo(this TicketStatus status, TicketStatus target) => status switch
    {
        TicketStatus.NEW or TicketStatus.IN_PROGRESS or TicketStatus.WAITING_FOR_CUSTOMER =>
            target != status && target != TicketStatus.NEW && target != TicketStatus.CLOSED,
        TicketStatus.RESOLVED => target == TicketStatus.IN_PROGRESS,
        _ => false,
    };
}
