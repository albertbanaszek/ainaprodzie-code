namespace Retrofit.Ticket;

internal sealed record TicketLink(LinkRelation Relation, string Reference, string Title, TicketStatus Status);
