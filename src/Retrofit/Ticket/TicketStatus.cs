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
