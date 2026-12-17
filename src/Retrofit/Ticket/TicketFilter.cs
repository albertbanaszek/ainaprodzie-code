using Retrofit.Platform;

namespace Retrofit.Ticket;

/// Narrows a ticket list; all criteria apply together. A criterion left null or empty matches every ticket, and a
/// set matches a ticket whose value is any of its members.
///
/// `Text` is either a reference (`RET-1042`, matched exactly) or text that must appear literally, ignoring case, in
/// the title or the description, starting at the start of a word: "sap" finds "SAP" but not "asap". Surrounding
/// whitespace is dropped, and blank text matches every ticket.
///
/// `CreatedFrom` and `CreatedTo` bound the creation time as a half-open range, the start included and the end
/// excluded, so consecutive ranges never share a ticket. A range that starts after it ends, and an instant whose UTC
/// year lies outside 1 to 9999, are a validation problem (422) for every caller, naming the field. A
/// `DateTimeOffset` always lies in those years, so the binder reports an instant it could not hold through the
/// `*OutOfRange` flags of `Validate`.
///
/// `DeadlineBefore` keeps the tickets still awaiting a first response, not closed, whose response deadline falls
/// before this instant: those that will be breached by then unless answered, the breached ones included.
///
/// `Attention` keeps the tickets one of the desk's counts holds (`TicketCounts`), measured against now.
internal sealed record TicketFilter
{
    public TicketFilter(
        string? text = null,
        Guid? organizationId = null,
        IEnumerable<TicketStatus>? statuses = null,
        IEnumerable<TicketCategory>? categories = null,
        IEnumerable<TicketPriority>? priorities = null,
        Guid? teamId = null,
        Guid? assigneeId = null,
        bool? slaBreached = null,
        Guid? authorId = null,
        DateTimeOffset? createdFrom = null,
        DateTimeOffset? createdTo = null,
        DateTimeOffset? deadlineBefore = null,
        Attention? attention = null)
    {
        Text = text is null || JavaText.IsBlank(text) ? null : JavaText.Strip(text);
        OrganizationId = organizationId;
        Statuses = (statuses ?? []).ToHashSet();
        Categories = (categories ?? []).ToHashSet();
        Priorities = (priorities ?? []).ToHashSet();
        TeamId = teamId;
        AssigneeId = assigneeId;
        SlaBreached = slaBreached;
        AuthorId = authorId;
        CreatedFrom = createdFrom;
        CreatedTo = createdTo;
        DeadlineBefore = deadlineBefore;
        Attention = attention;
        var errors = new List<FieldError>();
        Validate(errors, createdFrom, createdTo, deadlineBefore);
        Validations.ThrowIfInvalid(errors);
    }

    public string? Text { get; }

    public Guid? OrganizationId { get; }

    public IReadOnlySet<TicketStatus> Statuses { get; }

    public IReadOnlySet<TicketCategory> Categories { get; }

    public IReadOnlySet<TicketPriority> Priorities { get; }

    public Guid? TeamId { get; }

    public Guid? AssigneeId { get; }

    public bool? SlaBreached { get; }

    public Guid? AuthorId { get; }

    public DateTimeOffset? CreatedFrom { get; }

    public DateTimeOffset? CreatedTo { get; }

    public DateTimeOffset? DeadlineBefore { get; }

    public Attention? Attention { get; }

    /// The constructor's checks without throwing, so a caller can report them with the page's in one problem. An
    /// `*OutOfRange` flag marks a bound the caller read but no `DateTimeOffset` can hold (a year outside 1 to 9999):
    /// that field is `<field>.invalid`, and a bound refused this way takes no part in the range check.
    public static void Validate(
        List<FieldError> errors,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdTo,
        DateTimeOffset? deadlineBefore,
        bool createdFromOutOfRange = false,
        bool createdToOutOfRange = false,
        bool deadlineBeforeOutOfRange = false)
    {
        var from = Storable(errors, "createdFrom", createdFrom, createdFromOutOfRange);
        var to = Storable(errors, "createdTo", createdTo, createdToOutOfRange);
        Storable(errors, "deadlineBefore", deadlineBefore, deadlineBeforeOutOfRange);
        if (from is not null && to is not null && to < from)
        {
            errors.Add(new FieldError("createdTo", "createdTo.invalid", "Must not be before createdFrom."));
        }
    }

    private static DateTimeOffset? Storable(List<FieldError> errors, string field, DateTimeOffset? instant, bool outOfRange)
    {
        if (!outOfRange)
        {
            return instant;
        }

        errors.Add(new FieldError(field, field + ".invalid", "Must lie in the years 1 to 9999 (UTC)."));
        return null;
    }
}
