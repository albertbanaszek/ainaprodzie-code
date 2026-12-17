using Dapper;
using Npgsql;

namespace Retrofit.Tests.Ticket;

/// Constraints of the audit, idempotency and link tables that ticket writes rely on, exercised with real inserts.
[Collection("retrofit")]
public class TicketWriteSchemaTests(RetrofitFactory factory)
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);

    [Fact]
    public async Task AuditEntryForTicketCreationIsAccepted()
    {
        var author = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(author).Title("Cannot log in").Insert();

        await _fixtures.Audit(ticket.Id, author, ticket.CreatedAt, "CREATED", null, "Cannot log in");

        await using var connection = await factory.DataSource.OpenConnectionAsync();
        Assert.Equal("Cannot log in", await connection.QuerySingleAsync<string>(
            "SELECT new_value FROM ticket_audit_entry WHERE ticket_id = @id AND field = 'CREATED'", new { id = ticket.Id }));
    }

    [Fact]
    public async Task IdempotencyKeyIsUniquePerUser()
    {
        var user = await _fixtures.Customer(await _fixtures.Organization());
        await InsertKey(user, "retry-1", null);

        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertKey(user, "retry-1", null));

        Assert.Equal("idempotency_key_pkey", violation.ConstraintName);
    }

    [Fact]
    public async Task IdempotencyKeyForUnknownTicketIsRejected()
    {
        var user = await _fixtures.Customer(await _fixtures.Organization());

        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertKey(user, "retry-1", Guid.NewGuid()));

        Assert.Equal("idempotency_key_ticket_fk", violation.ConstraintName);
    }

    [Fact]
    public async Task SecondLinkOfAPairInEitherDirectionIsRejected()
    {
        var author = await _fixtures.Customer(await _fixtures.Organization());
        var support = await _fixtures.Support(await _fixtures.Team());
        var earlier = await _fixtures.Ticket(author).Insert();
        var later = await _fixtures.Ticket(author).Insert();
        await _fixtures.Link(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", support);

        var violation = await Assert.ThrowsAsync<PostgresException>(
            () => _fixtures.Link(earlier.Id, later.Id, "RELATED", support));

        Assert.Equal("ticket_link_pair_ux", violation.ConstraintName);
    }

    private async Task InsertKey(Guid userId, string key, Guid? ticketId)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO idempotency_key (user_id, key, request_hash, ticket_id, comment_id, response_status, created_at)
            VALUES (@userId, @key, 'hash', @ticketId, NULL, NULL, @createdAt)
            """,
            new { userId, key, ticketId, createdAt = DateTime.UtcNow });
    }
}
