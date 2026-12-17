using Dapper;
using Npgsql;
using Retrofit.Organization;

namespace Retrofit.Ticket;

/// The SQL of `TicketCommands`: its writes, and the reads it makes once `TicketQueries` has shown the caller may see
/// the ticket (the pair's link, the chosen team and assignee). Reads that depend on what the caller may see stay in
/// `TicketQueries` (ADR 0001). Every method runs on the command's open connection and transaction.
internal sealed class TicketRepository
{
    /// Opens a ticket in the author's organization: NEW, NORMAL, untriaged, version 0. Returns its number.
    public async Task<long> Insert(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        Caller.Customer author, string title, string description, string? category, DateTimeOffset now,
        CancellationToken ct = default) =>
        await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO ticket (id, title, description, organization_id, author_id, category, priority, status,
                                created_at, updated_at, version)
            VALUES (@id, @title, @description, @organizationId, @authorId, @category, @priority, @status,
                    @now, @now, 0)
            RETURNING number
            """,
            new
            {
                id,
                title,
                description,
                organizationId = author.OrganizationId,
                authorId = author.Id,
                category,
                priority = nameof(TicketPriority.NORMAL),
                status = nameof(TicketStatus.NEW),
                now,
            }, transaction, cancellationToken: ct));

    /// Stores `after` over `before` and raises the version, unless the ticket's version has moved past `before`'s.
    /// Returns whether it wrote.
    public async Task<bool> Update(NpgsqlConnection connection, NpgsqlTransaction transaction, Ticket before,
        Ticket after, DateTimeOffset now, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE ticket
            SET title = @title, description = @description, status = @status, resolution = @resolution,
                priority = @priority, category = @category, team_id = @teamId, assignee_id = @assigneeId,
                first_response_at = @firstResponseAt, closed_at = @closedAt,
                updated_at = @now, version = version + 1
            WHERE id = @id AND version = @expected
            """,
            new
            {
                title = after.Title,
                description = after.Description,
                status = after.Status.ToString(),
                resolution = after.Resolution,
                priority = after.Priority.ToString(),
                category = after.Category?.ToString(),
                teamId = after.Team?.Id,
                assigneeId = after.Assignee?.Id,
                firstResponseAt = after.FirstResponseAt,
                closedAt = after.ClosedAt,
                now,
                id = before.Id,
                expected = before.Version,
            }, transaction, cancellationToken: ct)) == 1;

    public async Task InsertComment(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id, Guid ticketId,
        Guid authorId, bool isInternal, string body, DateTimeOffset createdAt, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO ticket_comment (id, ticket_id, author_id, internal, body, created_at)
            VALUES (@id, @ticketId, @authorId, @isInternal, @body, @createdAt)
            """,
            new { id, ticketId, authorId, isInternal, body, createdAt }, transaction, cancellationToken: ct));

    public async Task Audit(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid ticketId, Guid actorId,
        DateTimeOffset changedAt, IEnumerable<Ticket.Change> changes, CancellationToken ct = default)
    {
        foreach (var change in changes)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO ticket_audit_entry (id, ticket_id, actor_id, changed_at, field, old_value, new_value)
                VALUES (@id, @ticketId, @actorId, @changedAt, @field, @oldValue, @newValue)
                """,
                new
                {
                    id = Guid.NewGuid(),
                    ticketId,
                    actorId,
                    changedAt,
                    field = change.Field.ToString(),
                    oldValue = change.OldValue,
                    newValue = change.NewValue,
                }, transaction, cancellationToken: ct));
        }
    }

    /// Locks both tickets in the database's own uuid order, the one lock order of every link command, so commands on
    /// one pair serialize instead of deadlocking. `Guid.CompareTo` orders differently, so the order is left to the
    /// database.
    public async Task LockPair(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid one, Guid another,
        CancellationToken ct = default) =>
        await connection.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM ticket WHERE id IN (@one, @another) ORDER BY id FOR UPDATE",
            new { one, another }, transaction, cancellationToken: ct));

    /// The link between two tickets, whichever it is stored from. Every link writer holds both locks to change it.
    public async Task<StoredLink?> FindLink(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid one,
        Guid another, CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<LinkRow>(new CommandDefinition(
            """
            SELECT id AS Id, ticket_id AS TicketId, type AS Type FROM ticket_link
            WHERE least(ticket_id, linked_ticket_id) = least(@one, @another)
              AND greatest(ticket_id, linked_ticket_id) = greatest(@one, @another)
            """,
            new { one, another }, transaction, cancellationToken: ct));
        return row is null ? null : new StoredLink(row.Id, row.TicketId, Enum.Parse<LinkType>(row.Type));
    }

    /// Returns whether it inserted; a link already stored between the pair is left as it is.
    public async Task<bool> InsertLink(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid later,
        Guid earlier, LinkType type, Guid createdBy, DateTimeOffset now, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO ticket_link (id, ticket_id, linked_ticket_id, type, created_by, created_at)
            VALUES (@id, @later, @earlier, @type, @createdBy, @now)
            ON CONFLICT DO NOTHING
            """,
            new { id = Guid.NewGuid(), later, earlier, type = type.ToString(), createdBy, now }, transaction,
            cancellationToken: ct)) == 1;

    /// Switches a link's type and stores it from `later` to `earlier`.
    public async Task UpdateLink(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id, LinkType type,
        Guid later, Guid earlier, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE ticket_link SET type = @type, ticket_id = @later, linked_ticket_id = @earlier WHERE id = @id",
            new { type = type.ToString(), later, earlier, id }, transaction, cancellationToken: ct));

    public async Task DeleteLink(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM ticket_link WHERE id = @id", new { id }, transaction, cancellationToken: ct));

    /// Raises both tickets' version and last-update time without a version check: a link change is last-write-wins
    /// (ADR 0003).
    public async Task TouchPair(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid one, Guid another,
        DateTimeOffset now, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE ticket SET version = version + 1, updated_at = @now WHERE id IN (@one, @another)",
            new { now, one, another }, transaction, cancellationToken: ct));

    public async Task<NamedRef?> FindTeam(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<NameRow>(new CommandDefinition(
            "SELECT id AS Id, name AS Name FROM team WHERE id = @id", new { id }, transaction, cancellationToken: ct));
        return row is null ? null : new NamedRef(row.Id, row.Name);
    }

    public async Task<SupportAccount?> FindSupportAccount(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid id, CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<AccountRow>(new CommandDefinition(
            """
            SELECT display_name AS Name, enabled AS Enabled, team_id AS TeamId FROM app_user
            WHERE id = @id AND 'SUPPORT' = ANY (roles)
            """,
            new { id }, transaction, cancellationToken: ct));
        return row is null ? null : new SupportAccount(new NamedRef(id, row.Name), row.Enabled, row.TeamId);
    }

    /// A pair's link as stored: `TicketId` is the ticket it is stored from.
    internal sealed record StoredLink(Guid Id, Guid TicketId, LinkType Type);

    internal sealed record SupportAccount(NamedRef Ref, bool Enabled, Guid? TeamId);

    private sealed class LinkRow
    {
        public Guid Id { get; set; }

        public Guid TicketId { get; set; }

        public string Type { get; set; } = "";
    }

    private sealed class NameRow
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = "";
    }

    private sealed class AccountRow
    {
        public string Name { get; set; } = "";

        public bool Enabled { get; set; }

        public Guid? TeamId { get; set; }
    }
}
