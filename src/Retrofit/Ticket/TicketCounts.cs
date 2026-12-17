namespace Retrofit.Ticket;

/// The support desk at a glance: how many tickets each of support staff's list views holds, and how many need a
/// person now, each of those as the list filter of its `Attention` keeps them. Every count is over all the tickets
/// the caller may see, whatever a list's search or filters.
internal sealed record TicketCounts(
    long All,
    long AssignedToMe,
    long MyTeam,
    long PastDeadline,
    long DueWithinHour,
    long Unassigned,
    long UnansweredCustomerComment);
