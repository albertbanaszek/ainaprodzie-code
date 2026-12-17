namespace Retrofit.Ticket;

/// How many tickets each of a customer's list views holds: their organization's tickets, those awaiting a customer's
/// answer and those the customer raised. Every count is over the organization's tickets, whatever a list's search or
/// filters.
internal sealed record CustomerTicketCounts(long All, long WaitingForCustomer, long RaisedByMe);
