using System.Data;
using System.Data.Common;
using System.Text;
using Dapper;
using Npgsql;
using Retrofit.Organization;
using Retrofit.Platform;

namespace Retrofit.Ticket;

/// The read side of tickets for every caller, the REST API included (ADR 0001). Visibility is enforced here and
/// nowhere else. Every operation runs its statements in one read-only READ COMMITTED transaction.
internal sealed class TicketQueries(NpgsqlDataSource dataSource, CallerLookup callers, TimeProvider clock)
{
    /// Tickets with their organization, the two instants the SLA compares, named `sla.response_deadline` and
    /// `sla.waiting_until`, and the time of an unanswered customer comment, `unanswered.commented_at` (null when
    /// there is none), for every query that reads, filters, counts or sorts by them. An unanswered customer comment
    /// is the latest public comment on a ticket in progress after its first response, when a customer wrote it:
    /// support staff owe the next public comment. Before the first response the SLA measures that wait instead, and
    /// a ticket support set to waiting for customer, resolved or closed is not theirs to answer.
    private const string TicketsWithSla = """
        FROM ticket t
        JOIN organization o ON o.id = t.organization_id
        CROSS JOIN LATERAL (
            SELECT t.created_at + o.first_response_sla_minutes * interval '1 minute' AS response_deadline,
                   coalesce(t.first_response_at, t.closed_at, CAST(@now AS timestamptz)) AS waiting_until
        ) sla
        LEFT JOIN LATERAL (
            SELECT latest.created_at AS commented_at
            FROM (SELECT c.created_at, c.author_id
                  FROM ticket_comment c
                  WHERE c.ticket_id = t.id AND NOT c.internal
                  ORDER BY c.created_at DESC, c.id DESC
                  LIMIT 1) latest
            -- Only customers belong to an organization.
            JOIN app_user commenter ON commenter.id = latest.author_id AND commenter.organization_id IS NOT NULL
            WHERE t.status = 'IN_PROGRESS' AND t.first_response_at IS NOT NULL
        ) unanswered ON true

        """;

    /// The columns `Summary` reads; a query that needs more appends them after these.
    private const string SummaryColumns = """
        SELECT sla.response_deadline, sla.waiting_until > sla.response_deadline AS sla_breached,
               CAST(extract(epoch FROM sla.waiting_until - t.created_at) * 1000000 AS bigint) AS waiting_micros,
               t.number, t.title, t.category, t.priority, t.status,
               t.created_at, t.updated_at, t.first_response_at, t.closed_at, unanswered.commented_at,
               o.id AS organization_id, o.name AS organization_name,
               author.id AS author_id, author.display_name AS author_name,
               team.id AS team_id, team.name AS team_name,
               assignee.id AS assignee_id, assignee.display_name AS assignee_name
        """;

    private const string SummaryFrom = TicketsWithSla + """
        JOIN app_user author ON author.id = t.author_id
        LEFT JOIN team ON team.id = t.team_id
        LEFT JOIN app_user assignee ON assignee.id = t.assignee_id

        """;

    /// A response deadline closer than this is due soon: still within the SLA, but next in line.
    private static readonly TimeSpan DueSoon = TimeSpan.FromHours(1);

    public async Task<TicketPage> List(Guid callerId, TicketFilter filter, TicketPageRequest pageRequest, CancellationToken ct = default)
    {
        var query = new Conditions(await callers.Current(callerId, ct), clock.GetUtcNow());
        if (filter.Text is not null)
        {
            var reference = TicketReference.Parse(filter.Text);
            if (reference is not null)
            {
                query.Add("t.number = @number", "number", reference.Number);
            }
            else
            {
                query.Add("(t.title ~* @text OR t.description ~* @text)", "text", FromWordStart(filter.Text));
            }
        }

        if (filter.OrganizationId is not null)
        {
            query.Add("t.organization_id = @organizationId", "organizationId", filter.OrganizationId.Value);
        }

        if (filter.Statuses.Count > 0)
        {
            query.Add("t.status = ANY (@statuses)", "statuses", Names(filter.Statuses));
        }

        if (filter.Categories.Count > 0)
        {
            query.Add("t.category = ANY (@categories)", "categories", Names(filter.Categories));
        }

        if (filter.Priorities.Count > 0)
        {
            query.Add("t.priority = ANY (@priorities)", "priorities", Names(filter.Priorities));
        }

        if (filter.TeamId is not null)
        {
            query.Add("t.team_id = @teamId", "teamId", filter.TeamId.Value);
        }

        if (filter.AssigneeId is not null)
        {
            query.Add("t.assignee_id = @assigneeId", "assigneeId", filter.AssigneeId.Value);
        }

        if (filter.SlaBreached is not null)
        {
            query.Add("(sla.waiting_until > sla.response_deadline) = @slaBreached", "slaBreached", filter.SlaBreached.Value);
        }

        if (filter.AuthorId is not null)
        {
            query.Add("t.author_id = @authorId", "authorId", filter.AuthorId.Value);
        }

        if (filter.CreatedFrom is not null)
        {
            query.Add("t.created_at >= @createdFrom", "createdFrom", Utc(filter.CreatedFrom.Value));
        }

        if (filter.CreatedTo is not null)
        {
            query.Add("t.created_at < @createdTo", "createdTo", Utc(filter.CreatedTo.Value));
        }

        if (filter.DeadlineBefore is not null)
        {
            query.Add("t.first_response_at IS NULL AND t.closed_at IS NULL AND sla.response_deadline < @deadlineBefore",
                "deadlineBefore", Utc(filter.DeadlineBefore.Value));
        }

        if (filter.Attention is not null)
        {
            query.Add(Condition(filter.Attention.Value));
        }

        var order = pageRequest.Sort switch
        {
            TicketSort.RECENTLY_UPDATED => "t.updated_at DESC",
            TicketSort.LONGEST_WAITING => "(sla.waiting_until - t.created_at) DESC",
            TicketSort.RESPONSE_DEADLINE => """
                CASE WHEN t.closed_at IS NOT NULL THEN 2 WHEN t.first_response_at IS NOT NULL THEN 1 ELSE 0 END,
                CASE WHEN t.first_response_at IS NULL AND t.closed_at IS NULL THEN sla.response_deadline END,
                t.updated_at DESC
                """,
            _ => throw new InvalidOperationException($"Unknown sort {pageRequest.Sort}."),
        };
        return await Read(async (connection, transaction) =>
        {
            var total = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT count(*)\n" + TicketsWithSla + query.Where(), query.Parameters(), transaction, cancellationToken: ct));
            var parameters = query.Parameters();
            parameters.Add("limit", pageRequest.Size);
            parameters.Add("offset", (long)pageRequest.Page * pageRequest.Size);
            var items = await ReadAll(connection, transaction,
                SummaryColumns + "\n" + SummaryFrom + query.Where() + $"""
                    ORDER BY {order}, t.number DESC
                    LIMIT @limit OFFSET @offset

                    """,
                parameters, Summary, ct);
            return new TicketPage(items, total);
        }, ct);
    }

    /// How many tickets each of support staff's views holds and how many need a person now, in one pass over the
    /// tickets the caller may see. The desk is support staff's, so a customer is refused.
    public async Task<TicketCounts> Counts(Guid callerId, CancellationToken ct = default)
    {
        var caller = await callers.Current(callerId, ct);
        if (caller is not Caller.Support)
        {
            throw TicketProblems.Forbidden();
        }

        var query = new Conditions(caller, clock.GetUtcNow());
        var parameters = query.Parameters();
        parameters.Add("callerId", caller.Id, DbType.Guid);
        var sql = $"""
            SELECT count(*) AS all_tickets,
                   count(*) FILTER (WHERE t.assignee_id = @callerId) AS assigned_to_me,
                   count(*) FILTER (WHERE t.team_id = (SELECT u.team_id FROM app_user u WHERE u.id = @callerId))
                       AS my_team,
                   count(*) FILTER (WHERE {Condition(Attention.PAST_DEADLINE)}) AS past_deadline,
                   count(*) FILTER (WHERE {Condition(Attention.DUE_WITHIN_HOUR)}) AS due_within_hour,
                   count(*) FILTER (WHERE {Condition(Attention.UNANSWERED_CUSTOMER_COMMENT)}) AS unanswered_customer_comment,
                   count(*) FILTER (WHERE {Condition(Attention.UNASSIGNED)}) AS unassigned

            """ + TicketsWithSla + query.Where();
        return await Read(async (connection, transaction) =>
            (await ReadAll(connection, transaction, sql, parameters,
                row => new TicketCounts(row.Long("all_tickets"), row.Long("assigned_to_me"), row.Long("my_team"),
                    row.Long("past_deadline"), row.Long("due_within_hour"), row.Long("unassigned"),
                    row.Long("unanswered_customer_comment")), ct)).Single(), ct);
    }

    /// How many tickets each of a customer's views holds, over their organization's tickets only. Support staff have
    /// the desk's `Counts` instead, so they are refused.
    public async Task<CustomerTicketCounts> CustomerCounts(Guid callerId, CancellationToken ct = default)
    {
        var caller = await callers.Current(callerId, ct);
        if (caller is not Caller.Customer)
        {
            throw TicketProblems.Forbidden();
        }

        var query = new Conditions(caller, clock.GetUtcNow());
        var parameters = query.Parameters();
        parameters.Add("callerId", caller.Id, DbType.Guid);
        var sql = """
            SELECT count(*) AS all_tickets,
                   count(*) FILTER (WHERE t.status = 'WAITING_FOR_CUSTOMER') AS waiting_for_customer,
                   count(*) FILTER (WHERE t.author_id = @callerId) AS raised_by_me
            FROM ticket t

            """ + query.Where();
        return await Read(async (connection, transaction) =>
            (await ReadAll(connection, transaction, sql, parameters,
                row => new CustomerTicketCounts(row.Long("all_tickets"), row.Long("waiting_for_customer"),
                    row.Long("raised_by_me")), ct)).Single(), ct);
    }

    /// The ticket with this reference, or null when there is none or the caller may not see it.
    public async Task<TicketDetails?> Find(Guid callerId, string reference, CancellationToken ct = default) =>
        await Find(await callers.Current(callerId, ct), reference, ct);

    /// As `Find(Guid, string)` for a caller the operation has already looked up.
    public async Task<TicketDetails?> Find(Caller caller, string reference, CancellationToken ct = default) =>
        await Read((connection, transaction) => Find(connection, transaction, caller, reference, ct), ct);

    /// As `Find(Caller, string)` on a command's open transaction, so a write answers with what it has just written.
    public async Task<TicketDetails?> Find(NpgsqlConnection connection, NpgsqlTransaction transaction, Caller caller,
        string reference, CancellationToken ct = default)
    {
        var parsed = TicketReference.Parse(reference);
        if (parsed is null)
        {
            return null;
        }

        var query = new Conditions(caller, clock.GetUtcNow());
        query.Add("t.number = @number", "number", parsed.Number);
        var rows = await ReadAll(connection, transaction,
            SummaryColumns + ", t.id, t.version, t.description, t.resolution\n" + SummaryFrom + query.Where(),
            query.Parameters(),
            row => new DetailsRow(row.Uuid("id"), Summary(row), row.Long("version"), row.String("description"),
                row.OptionalString("resolution")), ct);
        if (rows.Count == 0)
        {
            return null;
        }

        var found = rows[0];
        return new TicketDetails(found.Summary, found.Version, found.Description, found.Resolution,
            await Comments(connection, transaction, found.Id, caller, ct),
            await History(connection, transaction, found.Id, caller, ct),
            await Links(connection, transaction, found.Id, caller, ct));
    }

    /// What a write decides on, or null when there is no such ticket or the caller may not see it. `forUpdate` holds
    /// the ticket row until the enclosing transaction ends; this overload opens its own, so it holds it only until the
    /// call returns.
    public async Task<Ticket?> FindState(Caller caller, string reference, bool forUpdate, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var state = await FindState(connection, transaction, caller, reference, forUpdate, ct);
        await transaction.CommitAsync(ct);
        return state;
    }

    /// As `FindState(Caller, string, bool)` on a command's open transaction, where the lock lasts to its end.
    public async Task<Ticket?> FindState(NpgsqlConnection connection, NpgsqlTransaction transaction, Caller caller,
        string reference, bool forUpdate, CancellationToken ct = default)
    {
        var parsed = TicketReference.Parse(reference);
        if (parsed is null)
        {
            return null;
        }

        var query = new Conditions(caller, clock.GetUtcNow());
        query.Add("t.number = @number", "number", parsed.Number);
        var rows = await ReadAll(connection, transaction,
            """
            SELECT t.id, t.number, t.version, t.author_id, t.title, t.description, t.status, t.priority, t.category,
                   t.resolution, t.first_response_at, t.closed_at, team.id AS team_id, team.name AS team_name,
                   assignee.id AS assignee_id, assignee.display_name AS assignee_name
            FROM ticket t
            LEFT JOIN team ON team.id = t.team_id
            LEFT JOIN app_user assignee ON assignee.id = t.assignee_id

            """ + query.Where() + (forUpdate ? "FOR UPDATE OF t\n" : ""),
            query.Parameters(),
            row => new Ticket(row.Uuid("id"), row.Long("number"), row.Long("version"), row.Uuid("author_id"),
                row.String("title"), row.String("description"), Enum.Parse<TicketStatus>(row.String("status")),
                Enum.Parse<TicketPriority>(row.String("priority")),
                row.OptionalString("category") is { } category ? Enum.Parse<TicketCategory>(category) : null,
                row.OptionalRef("team"), row.OptionalRef("assignee"), row.OptionalString("resolution"),
                row.OptionalInstant("first_response_at"), row.OptionalInstant("closed_at")), ct);
        return rows.Count == 0 ? null : rows[0];
    }

    private static Task<List<TicketComment>> Comments(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ticketId, Caller caller, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("ticketId", ticketId, DbType.Guid);
        parameters.Add("includeInternal", caller is Caller.Support);
        return ReadAll(connection, transaction, """
            SELECT c.id, c.body, c.internal, c.created_at, u.id AS author_id, u.display_name AS author_name,
                   u.roles = ARRAY['SUPPORT']::text[] AS from_support
            FROM ticket_comment c
            JOIN app_user u ON u.id = c.author_id
            WHERE c.ticket_id = @ticketId AND (@includeInternal OR NOT c.internal)
            ORDER BY c.created_at, c.id

            """, parameters,
            row => new TicketComment(row.Uuid("id"), row.Ref("author"), row.Bool("from_support"), row.Bool("internal"),
                row.String("body"), row.Instant("created_at")), ct);
    }

    /// A customer gets no entry about a link to a ticket they may not see, as with `Links`. Such an entry names the
    /// other ticket only in its value (`RELATED RET-1003`); one whose reference cannot be read is left out too.
    private static Task<List<TicketAuditEntry>> History(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ticketId, Caller caller, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("ticketId", ticketId, DbType.Guid);
        parameters.Add("callerOrganizationId", CustomerOrganization(caller), DbType.Guid);
        return ReadAll(connection, transaction, """
            SELECT a.changed_at, a.field, a.old_value, a.new_value,
                   u.id AS actor_id, u.display_name AS actor_name
            FROM ticket_audit_entry a
            JOIN app_user u ON u.id = a.actor_id
            WHERE a.ticket_id = @ticketId
              AND (CAST(@callerOrganizationId AS uuid) IS NULL OR a.field <> 'LINK'
                   OR EXISTS (SELECT 1 FROM ticket linked
                              WHERE linked.number = CAST(substring(coalesce(a.new_value, a.old_value)
                                                                   FROM ' RET-([0-9]+)$') AS bigint)
                                AND linked.organization_id = @callerOrganizationId))
            ORDER BY a.changed_at, a.id

            """, parameters,
            row => new TicketAuditEntry(row.Ref("actor"), row.Instant("changed_at"),
                Enum.Parse<AuditedField>(row.String("field")), row.OptionalString("old_value"),
                row.OptionalString("new_value")), ct);
    }

    /// Links to tickets the caller may see; a customer never learns that a link to another organization exists.
    private static Task<List<TicketLink>> Links(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ticketId, Caller caller, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("ticketId", ticketId, DbType.Guid);
        parameters.Add("callerOrganizationId", CustomerOrganization(caller), DbType.Guid);
        return ReadAll(connection, transaction, """
            SELECT CASE
                       WHEN l.type = 'RELATED' THEN 'RELATED'
                       WHEN l.ticket_id = @ticketId THEN 'POTENTIAL_DUPLICATE_OF'
                       ELSE 'HAS_POTENTIAL_DUPLICATE'
                   END AS relation,
                   other.number, other.title, other.status
            FROM ticket_link l
            JOIN ticket other
                ON other.id = CASE WHEN l.ticket_id = @ticketId THEN l.linked_ticket_id ELSE l.ticket_id END
            WHERE (l.ticket_id = @ticketId OR l.linked_ticket_id = @ticketId)
              AND (CAST(@callerOrganizationId AS uuid) IS NULL OR other.organization_id = @callerOrganizationId)
            ORDER BY other.number

            """, parameters,
            row => new TicketLink(Enum.Parse<LinkRelation>(row.String("relation")),
                new TicketReference(row.Long("number")).ToString(), row.String("title"),
                Enum.Parse<TicketStatus>(row.String("status"))), ct);
    }

    private static Guid? CustomerOrganization(Caller caller) => caller switch
    {
        Caller.Customer customer => customer.OrganizationId,
        _ => null,
    };

    /// The tickets an `Attention` keeps, as a condition on `TicketsWithSla` against the `now` and `soon` every
    /// `Conditions` carries, so a desk count and its list filter can never disagree.
    private static string Condition(Attention attention) => attention switch
    {
        Attention.PAST_DEADLINE => """
            t.first_response_at IS NULL AND t.closed_at IS NULL AND sla.response_deadline < CAST(@now AS timestamptz)
            """,
        Attention.DUE_WITHIN_HOUR => """
            t.first_response_at IS NULL AND t.closed_at IS NULL AND sla.response_deadline >= CAST(@now AS timestamptz) AND sla.response_deadline <= CAST(@soon AS timestamptz)
            """,
        Attention.UNANSWERED_CUSTOMER_COMMENT => "unanswered.commented_at IS NOT NULL",
        Attention.UNASSIGNED => "t.assignee_id IS NULL AND t.status NOT IN ('RESOLVED', 'CLOSED')",
        _ => throw new InvalidOperationException($"Unknown attention {attention}."),
    };

    /// A caller's instant bound as a `timestamptz` parameter, in UTC.
    private static DateTimeOffset Utc(DateTimeOffset instant) => instant.ToUniversalTime();

    /// The text as a literal PostgreSQL pattern anchored at the start of a word, so "sap" finds "SAP export" but not the
    /// "asap" of another ticket. A text that starts with no word character, such as "(beta)", has no word start to
    /// anchor to and matches anywhere. Every code point outside letters, numbers, `_` and Java's ASCII whitespace
    /// gets a backslash.
    internal static string FromWordStart(string text)
    {
        var literal = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            var plain = Rune.IsLetter(rune) || Rune.IsNumber(rune) || rune.Value == '_' || IsAsciiWhitespace(rune);
            if (!plain)
            {
                literal.Append('\\');
            }

            literal.Append(rune.ToString());
        }

        var first = text.EnumerateRunes().First();
        return (Rune.IsLetterOrDigit(first) || first.Value == '_' ? "\\m" : "") + literal;
    }

    /// Java's `\s`: space, tab, line feed, vertical tab, form feed and carriage return.
    private static bool IsAsciiWhitespace(Rune rune) => rune.Value is ' ' or '\t' or '\n' or '\u000B' or '\f' or '\r';

    private static string[] Names<T>(IReadOnlySet<T> values)
        where T : struct, Enum => values.Select(value => value.ToString()).ToArray();

    private static TicketSummary Summary(Row row) => new(
        new TicketReference(row.Long("number")).ToString(),
        row.String("title"),
        row.Ref("organization"),
        row.Ref("author"),
        row.OptionalString("category") is { } category ? Enum.Parse<TicketCategory>(category) : null,
        Enum.Parse<TicketPriority>(row.String("priority")),
        Enum.Parse<TicketStatus>(row.String("status")),
        row.OptionalRef("team"),
        row.OptionalRef("assignee"),
        row.Instant("created_at"),
        row.Instant("updated_at"),
        row.OptionalInstant("first_response_at"),
        row.OptionalInstant("closed_at"),
        new ResponseSla(row.Instant("response_deadline"), TimeSpan.FromTicks(row.Long("waiting_micros") * 10),
            row.Bool("sla_breached")),
        row.OptionalInstant("commented_at"));

    private sealed record DetailsRow(Guid Id, TicketSummary Summary, long Version, string Description, string? Resolution);

    /// One connection and one read-only READ COMMITTED transaction per operation.
    private async Task<T> Read<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await connection.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: transaction, cancellationToken: ct));
        var result = await work(connection, transaction);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static async Task<List<T>> ReadAll<T>(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        DynamicParameters parameters, Func<Row, T> map, CancellationToken ct)
    {
        await using var reader = await connection.ExecuteReaderAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));
        var row = new Row((DbDataReader)reader);
        var items = new List<T>();
        while (await ((DbDataReader)reader).ReadAsync(ct))
        {
            items.Add(map(row));
        }

        return items;
    }

    /// Reads the columns of the current row of a result by name.
    private sealed class Row(DbDataReader reader)
    {
        public Guid Uuid(string column) => reader.GetFieldValue<Guid>(reader.GetOrdinal(column));

        public long Long(string column) => reader.GetInt64(reader.GetOrdinal(column));

        public bool Bool(string column) => reader.GetBoolean(reader.GetOrdinal(column));

        public string String(string column) => reader.GetString(reader.GetOrdinal(column));

        public string? OptionalString(string column) =>
            reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));

        public DateTimeOffset Instant(string column) =>
            new(DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal(column)), DateTimeKind.Utc));

        public DateTimeOffset? OptionalInstant(string column) =>
            reader.IsDBNull(reader.GetOrdinal(column)) ? null : Instant(column);

        public NamedRef Ref(string prefix) => new(Uuid(prefix + "_id"), String(prefix + "_name"));

        public NamedRef? OptionalRef(string prefix) =>
            reader.IsDBNull(reader.GetOrdinal(prefix + "_id")) ? null : Ref(prefix);
    }

    /// Starts from what the caller may see and always carries `now`, the instant waiting times and SLA breaches are
    /// measured against, and `soon`, the end of the hour after it in which a response deadline is due soon.
    private sealed class Conditions
    {
        private readonly List<string> _clauses = [];
        private readonly List<(string Name, object Value, DbType? Type)> _parameters = [];

        public Conditions(Caller caller, DateTimeOffset now)
        {
            _parameters.Add(("now", now, null));
            _parameters.Add(("soon", now + DueSoon, null));
            if (CustomerOrganization(caller) is { } organizationId)
            {
                Add("t.organization_id = @callerOrganizationId", "callerOrganizationId", organizationId);
            }
        }

        public void Add(string clause, string name, object value)
        {
            _clauses.Add(clause);
            _parameters.Add((name, value, value is Guid ? DbType.Guid : null));
        }

        public void Add(string clause) => _clauses.Add(clause);

        public string Where() => _clauses.Count == 0 ? "" : "WHERE " + string.Join(" AND ", _clauses) + "\n";

        /// A fresh parameter set per statement, so a statement can add its own.
        public DynamicParameters Parameters()
        {
            var parameters = new DynamicParameters();
            foreach (var (name, value, type) in _parameters)
            {
                parameters.Add(name, value, type);
            }

            return parameters;
        }
    }
}
