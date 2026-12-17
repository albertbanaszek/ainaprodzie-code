using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

/// Builds a `TicketFilter` one criterion at a time, every criterion absent unless set. It is mutable, so each filter
/// starts from a new builder.
internal sealed class FilterBuilder
{
    private string? _text;
    private Guid? _organizationId;
    private IReadOnlySet<TicketStatus> _statuses = new HashSet<TicketStatus>();
    private IReadOnlySet<TicketCategory> _categories = new HashSet<TicketCategory>();
    private IReadOnlySet<TicketPriority> _priorities = new HashSet<TicketPriority>();
    private Guid? _teamId;
    private Guid? _assigneeId;
    private bool? _slaBreached;
    private Guid? _authorId;
    private DateTimeOffset? _createdFrom;
    private DateTimeOffset? _createdTo;
    private DateTimeOffset? _deadlineBefore;
    private Attention? _attention;

    public TicketFilter Build() => new(_text, _organizationId, _statuses, _categories, _priorities, _teamId, _assigneeId,
        _slaBreached, _authorId, _createdFrom, _createdTo, _deadlineBefore, _attention);

    public FilterBuilder WithText(string text)
    {
        _text = text;
        return this;
    }

    public FilterBuilder WithOrganization(Guid organizationId)
    {
        _organizationId = organizationId;
        return this;
    }

    public FilterBuilder WithStatuses(params TicketStatus[] statuses)
    {
        _statuses = statuses.ToHashSet();
        return this;
    }

    public FilterBuilder WithCategories(params TicketCategory[] categories)
    {
        _categories = categories.ToHashSet();
        return this;
    }

    public FilterBuilder WithPriorities(params TicketPriority[] priorities)
    {
        _priorities = priorities.ToHashSet();
        return this;
    }

    public FilterBuilder WithTeam(Guid teamId)
    {
        _teamId = teamId;
        return this;
    }

    public FilterBuilder WithAssignee(Guid assigneeId)
    {
        _assigneeId = assigneeId;
        return this;
    }

    public FilterBuilder WithSlaBreached(bool slaBreached)
    {
        _slaBreached = slaBreached;
        return this;
    }

    public FilterBuilder WithAuthor(Guid authorId)
    {
        _authorId = authorId;
        return this;
    }

    public FilterBuilder WithCreatedFrom(DateTimeOffset createdFrom)
    {
        _createdFrom = createdFrom;
        return this;
    }

    public FilterBuilder WithCreatedTo(DateTimeOffset createdTo)
    {
        _createdTo = createdTo;
        return this;
    }

    public FilterBuilder WithDeadlineBefore(DateTimeOffset deadlineBefore)
    {
        _deadlineBefore = deadlineBefore;
        return this;
    }

    public FilterBuilder WithAttention(Attention attention)
    {
        _attention = attention;
        return this;
    }
}
