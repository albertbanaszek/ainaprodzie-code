using Dapper;
using Npgsql;

namespace Retrofit.Tests.Ticket;

internal sealed record InsertedTicket(Guid Id, string Reference, DateTimeOffset CreatedAt);

/// Inserts organizations, teams, accounts and tickets straight into the schema for read suites. Names carry a random
/// suffix, so suites sharing the test database never collide on unique names.
internal sealed class TicketFixtures(NpgsqlDataSource dataSource)
{
    public Task<Guid> Organization() => Organization(TimeSpan.FromHours(4));

    public async Task<Guid> Organization(TimeSpan firstResponseSla)
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
            VALUES (@id, @name, @sla, now(), now())
            """,
            new { id, name = "Organization " + Suffix(), sla = (int)firstResponseSla.TotalMinutes });
        return id;
    }

    public async Task<Guid> Team()
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO team (id, name, description, created_at, updated_at)
            VALUES (@id, @name, 'Test team', now(), now())
            """,
            new { id, name = "Team " + Suffix() });
        return id;
    }

    public Task<Guid> Customer(Guid organizationId) => User("USER", organizationId, null);

    public Task<Guid> Support(Guid teamId) => User("SUPPORT", null, teamId);

    public NewTicket Ticket(Guid authorId) => new(dataSource, authorId);

    public async Task Comment(Guid ticketId, Guid authorId, bool internalNote, string body, DateTimeOffset createdAt)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_comment (id, ticket_id, author_id, internal, body, created_at)
            VALUES (@id, @ticketId, @authorId, @internalNote, @body, @createdAt)
            """,
            new { id = Guid.NewGuid(), ticketId, authorId, internalNote, body, createdAt });
    }

    public async Task Link(Guid ticketId, Guid linkedTicketId, string type, Guid createdBy)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_link (id, ticket_id, linked_ticket_id, type, created_by, created_at)
            VALUES (@id, @ticketId, @linkedTicketId, @type, @createdBy, now())
            """,
            new { id = Guid.NewGuid(), ticketId, linkedTicketId, type, createdBy });
    }

    public async Task Audit(Guid ticketId, Guid actorId, DateTimeOffset changedAt, string field, string? oldValue, string? newValue)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_audit_entry (id, ticket_id, actor_id, changed_at, field, old_value, new_value)
            VALUES (@id, @ticketId, @actorId, @changedAt, @field, @oldValue, @newValue)
            """,
            new { id = Guid.NewGuid(), ticketId, actorId, changedAt, field, oldValue, newValue });
    }

    /// Sets a ticket's creation time directly, for instants no fixture helper reaches.
    public async Task SetCreatedAt(Guid ticketId, string timestamptzLiteral)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE ticket SET created_at = CAST(@at AS timestamptz) WHERE id = @id",
            new { id = ticketId, at = timestamptzLiteral });
    }

    private async Task<Guid> User(string role, Guid? organizationId, Guid? teamId)
    {
        var id = Guid.NewGuid();
        var suffix = Suffix();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, team_id, language,
                                  created_at, updated_at)
            VALUES (@id, @email, @displayName, @passwordHash, ARRAY[@role]::text[], @organizationId, @teamId, 'en',
                    now(), now())
            """,
            new
            {
                id,
                email = "person-" + suffix + "@tickets.test",
                displayName = "Person " + suffix,
                passwordHash = "{noop}x",
                role,
                organizationId,
                teamId,
            });
        return id;
    }

    private static string Suffix() => Random.Shared.Next().ToString("x8");

    /// A ticket by a customer of its organization, created an hour ago, untriaged, unanswered and open unless told
    /// otherwise.
    internal sealed class NewTicket(NpgsqlDataSource dataSource, Guid authorId)
    {
        private string _title = "Ticket " + Suffix();
        private string _description = "Something does not work.";
        private string _status = "NEW";
        private string _priority = "NORMAL";
        private string? _category;
        private Guid? _teamId;
        private Guid? _assigneeId;
        private string? _resolution;
        private DateTimeOffset _createdAt = Now() - TimeSpan.FromHours(1);
        private DateTimeOffset? _firstResponseAt;
        private DateTimeOffset? _closedAt;
        private DateTimeOffset? _updatedAt;

        public NewTicket Title(string title)
        {
            _title = title;
            return this;
        }

        public NewTicket Description(string description)
        {
            _description = description;
            return this;
        }

        public NewTicket Status(string status)
        {
            _status = status;
            return this;
        }

        public NewTicket Priority(string priority)
        {
            _priority = priority;
            return this;
        }

        public NewTicket Category(string category)
        {
            _category = category;
            return this;
        }

        public NewTicket Team(Guid teamId)
        {
            _teamId = teamId;
            return this;
        }

        public NewTicket Assignee(Guid assigneeId)
        {
            _assigneeId = assigneeId;
            return this;
        }

        public NewTicket Resolution(string resolution)
        {
            _resolution = resolution;
            return this;
        }

        public NewTicket CreatedAgo(TimeSpan age)
        {
            _createdAt = Now() - age;
            return this;
        }

        public NewTicket AnsweredAfter(TimeSpan waitingTime)
        {
            _firstResponseAt = _createdAt + waitingTime;
            return this;
        }

        public NewTicket ClosedAfter(TimeSpan age)
        {
            _status = "CLOSED";
            _closedAt = _createdAt + age;
            return this;
        }

        public NewTicket UpdatedAgo(TimeSpan age)
        {
            _updatedAt = Now() - age;
            return this;
        }

        public async Task<InsertedTicket> Insert()
        {
            var id = Guid.NewGuid();
            await using var connection = await dataSource.OpenConnectionAsync();
            var number = await connection.ExecuteScalarAsync<long>(
                """
                INSERT INTO ticket (id, title, description, organization_id, author_id, category, priority, status,
                                    team_id, assignee_id, resolution, created_at, updated_at, first_response_at, closed_at,
                                    version)
                SELECT @id, @title, @description, organization_id, id, CAST(@category AS varchar), @priority, @status,
                       CAST(@teamId AS uuid), CAST(@assigneeId AS uuid), CAST(@resolution AS varchar), @createdAt,
                       @updatedAt, CAST(@firstResponseAt AS timestamptz), CAST(@closedAt AS timestamptz), 0
                FROM app_user WHERE id = @authorId
                RETURNING number
                """,
                new
                {
                    id,
                    title = _title,
                    description = _description,
                    category = _category,
                    priority = _priority,
                    status = _status,
                    teamId = _teamId,
                    assigneeId = _assigneeId,
                    resolution = _resolution,
                    createdAt = _createdAt,
                    updatedAt = _updatedAt ?? _createdAt,
                    firstResponseAt = _firstResponseAt,
                    closedAt = _closedAt,
                    authorId,
                });
            return new InsertedTicket(id, "RET-" + number, _createdAt);
        }

        /// The current instant at the microsecond precision the database keeps.
        private static DateTimeOffset Now() => new(DateTime.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
    }
}
