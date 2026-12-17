using Retrofit.Platform;

namespace Retrofit.Ticket;

internal static class TicketProblems
{
    /// The one body for a missing ticket and for one the caller may not see, so neither reveals which it was.
    public static ProblemException NotFound(string reference) =>
        ProblemException.NotFound("ticket/not-found", "Ticket not found", "There is no ticket " + reference + " you can see.");

    /// The caller may see the ticket (or, for create, is signed in) but this operation is not open to their role.
    public static ProblemException Forbidden() =>
        ProblemException.Forbidden("ticket/forbidden", "Operation not allowed", "Your role does not allow this operation.");

    /// A customer writing to a closed ticket; support may still comment on it.
    public static ProblemException Closed(string reference) =>
        ProblemException.Conflict("ticket/closed", "Ticket closed", "Ticket " + reference + " is closed. To follow up, create a new ticket.");

    /// The author editing a ticket that is past NEW: support staff are working from its text, so a correction is a
    /// comment.
    public static ProblemException NotEditable(string reference) =>
        ProblemException.Conflict("ticket/not-editable", "Ticket not editable",
            "Support is already working on ticket " + reference + ". Add a comment instead.");

    /// Closing a ticket that is already closed, from its current version.
    public static ProblemException AlreadyClosed(string reference) =>
        ProblemException.Conflict("ticket/already-closed", "Ticket already closed", "Ticket " + reference + " is already closed.");

    /// Support staff closing a ticket that is not resolved: every closed ticket says why it ended.
    public static ProblemException NotResolved(string reference) =>
        ProblemException.Conflict("ticket/not-resolved", "Ticket not resolved", "Resolve ticket " + reference + " before closing it.");

    /// The `If-Match` does not name the ticket's current version; `version` is that version, sent back as the `ETag`.
    public static ProblemException Modified(long version) =>
        ProblemException.PreconditionFailed("ticket/modified", "Ticket modified",
            "The ticket changed after you read it. Reload it and try again.", EntityTags.Format(version));

    /// A conditional write sent without `If-Match`.
    public static ProblemException PreconditionRequired() =>
        ProblemException.PreconditionRequired("ticket/precondition-required", "If-Match required",
            "Send the ticket's current ETag in If-Match.");

    /// The `Idempotency-Key` already stands for another request of this user: another payload, operation or ticket.
    public static ProblemException KeyReused() =>
        ProblemException.Unprocessable("idempotency/key-reused", "Idempotency key reused",
            "This Idempotency-Key was already used for a different request.");
}
