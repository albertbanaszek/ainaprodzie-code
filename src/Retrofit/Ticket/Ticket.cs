namespace Retrofit.Ticket;

/// A ticket as a write decides on it, read only when the caller may see it. Each command turns it into the ticket it
/// asks for, and <see cref="ChangesTo"/> names what that changes, which is both the audit history and the test of a
/// command that changes nothing (ADR 0003). Who may make a change, and in which status, is the command's to check.
internal sealed record Ticket(
    Guid Id,
    long Number,
    long Version,
    Guid AuthorId,
    string Title,
    string Description,
    TicketStatus Status,
    TicketPriority Priority,
    TicketCategory? Category,
    NamedRef? Team,
    NamedRef? Assignee,
    string? Resolution,
    DateTimeOffset? FirstResponseAt,
    DateTimeOffset? ClosedAt)
{
    public string Reference() => new TicketReference(Number).ToString();

    public Ticket WithContent(string title, string description) => this with { Title = title, Description = description };

    public Ticket WithFacts(TicketStatus status, string? resolution, TicketPriority priority, TicketCategory? category,
        NamedRef? team, NamedRef? assignee) =>
        this with
        {
            Status = status,
            Resolution = resolution,
            Priority = priority,
            Category = category,
            Team = team,
            Assignee = assignee,
        };

    /// A `null` resolution keeps the stored one. A ticket closed before keeps its closing time.
    public Ticket Closed(string? resolution, DateTimeOffset now) =>
        this with { Status = TicketStatus.CLOSED, Resolution = resolution ?? Resolution, ClosedAt = ClosedAt ?? now };

    /// The ticket after a comment (ADR 0004). A public comment hands it to whoever acts next: support's first reply
    /// takes up a new ticket, and a customer's comment on a ticket waiting for customer or resolved is the awaited
    /// answer or a sign the resolution did not work. Support's earliest public reply is the first response, except on
    /// a closed ticket, which keeps the waiting time and SLA it closed with. An internal note changes nothing.
    public Ticket Commented(bool fromSupport, bool note, DateTimeOffset now)
    {
        if (note)
        {
            return this;
        }

        var next = Status switch
        {
            TicketStatus.NEW => fromSupport ? TicketStatus.IN_PROGRESS : Status,
            TicketStatus.WAITING_FOR_CUSTOMER or TicketStatus.RESOLVED => fromSupport ? Status : TicketStatus.IN_PROGRESS,
            _ => Status,
        };
        var firstResponse = fromSupport && Status != TicketStatus.CLOSED && FirstResponseAt is null ? now : FirstResponseAt;
        return this with { Status = next, FirstResponseAt = firstResponse };
    }

    /// The audited fields that differ in `after`, in history order, with the text snapshots the history shows. Team
    /// and assignee are compared by id, so an assignee change between namesakes is a change whose two snapshots are
    /// equal.
    public List<Change> ChangesTo(Ticket after)
    {
        var changes = new List<Change>();
        if (Title != after.Title)
        {
            changes.Add(new Change(AuditedField.TITLE, Title, after.Title));
        }

        if (Description != after.Description)
        {
            changes.Add(new Change(AuditedField.DESCRIPTION, Description, after.Description));
        }

        if (Status != after.Status)
        {
            changes.Add(new Change(AuditedField.STATUS, Status.ToString(), after.Status.ToString()));
        }

        if (Resolution != after.Resolution)
        {
            changes.Add(new Change(AuditedField.RESOLUTION, Resolution, after.Resolution));
        }

        if (Priority != after.Priority)
        {
            changes.Add(new Change(AuditedField.PRIORITY, Priority.ToString(), after.Priority.ToString()));
        }

        if (Category != after.Category)
        {
            changes.Add(new Change(AuditedField.CATEGORY, Category?.ToString(), after.Category?.ToString()));
        }

        if (Team?.Id != after.Team?.Id)
        {
            changes.Add(new Change(AuditedField.TEAM, Team?.Name, after.Team?.Name));
        }

        if (Assignee?.Id != after.Assignee?.Id)
        {
            changes.Add(new Change(AuditedField.ASSIGNEE, Assignee?.Name, after.Assignee?.Name));
        }

        return changes;
    }

    /// One entry of the audit history, with the text snapshots it shows.
    public sealed record Change(AuditedField Field, string? OldValue, string? NewValue);
}
