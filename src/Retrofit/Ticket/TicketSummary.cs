namespace Retrofit.Ticket;

/// `UnansweredCustomerCommentAt` is when the unanswered customer comment was written: the latest public comment, by a
/// customer, on a ticket in progress after its first response, so support staff owe the next public comment; null
/// when there is none.
internal sealed record TicketSummary(
    string Reference,
    string Title,
    NamedRef Organization,
    NamedRef Author,
    TicketCategory? Category,
    TicketPriority Priority,
    TicketStatus Status,
    NamedRef? Team,
    NamedRef? Assignee,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? FirstResponseAt,
    DateTimeOffset? ClosedAt,
    ResponseSla Sla,
    DateTimeOffset? UnansweredCustomerCommentAt);
