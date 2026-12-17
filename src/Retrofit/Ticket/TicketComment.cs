namespace Retrofit.Ticket;

internal sealed record TicketComment(Guid Id, NamedRef Author, bool FromSupport, bool Internal, string Body, DateTimeOffset CreatedAt);
