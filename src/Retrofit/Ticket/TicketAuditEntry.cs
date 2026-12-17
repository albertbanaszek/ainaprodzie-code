namespace Retrofit.Ticket;

/// One change in a ticket's audit history. Values are text as shown at the time of the change: enum names, the team
/// name, the assignee's display name, or for a link its type and the other ticket's reference. Display names are not
/// unique, so an assignee change between namesakes shows one name twice.
internal sealed record TicketAuditEntry(NamedRef Actor, DateTimeOffset ChangedAt, AuditedField Field, string? OldValue, string? NewValue);
