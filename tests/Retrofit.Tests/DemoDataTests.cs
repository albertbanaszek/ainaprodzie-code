using Dapper;

namespace Retrofit.Tests;

/// The dev seed (`db/seed/demo-data.sql`, then its CREATED backfill `demo-data-created-audit.sql` and its LINK audit
/// alignment `demo-data-link-audit.sql`) as Liquibase applies it under the contexts `schema,dev`, so a schema change that
/// the hand-written demo data no longer satisfies fails here instead of on the next `dev` start. The queries only read.
[Collection("demo-data")]
public sealed class DemoDataTests(DemoDataFactory factory) : IClassFixture<DemoDataFactory>
{
    private const string SeedOrganizations = """
        ('00000000-0000-0000-0000-0000000b0001', '00000000-0000-0000-0000-0000000b0002',
         '00000000-0000-0000-0000-0000000b0003')
        """;

    [Fact]
    public async Task EveryTicketHasOneCreatedEntryByItsAuthorAtItsCreation()
    {
        Assert.Equal(50, await Count($"""
            SELECT count(*) FROM ticket t
            WHERE t.organization_id IN {SeedOrganizations}
              AND (SELECT count(*) FROM ticket_audit_entry a
                   WHERE a.ticket_id = t.id AND a.field = 'CREATED' AND a.actor_id = t.author_id
                     AND a.changed_at = t.created_at AND a.old_value IS NULL AND a.new_value = t.title) = 1
              AND (SELECT count(*) FROM ticket_audit_entry a WHERE a.ticket_id = t.id AND a.field = 'CREATED') = 1
            """));
    }

    /// Each side's value mirrors the relation `TicketQueries.links()` reads from that ticket, followed by the other
    /// ticket's reference.
    [Fact]
    public async Task EverySeededLinkIsAuditedOnBothTicketsWithSideAwareValues()
    {
        Assert.Equal(10, await Count($"""
            SELECT count(*) FROM ticket_audit_entry a JOIN ticket t ON t.id = a.ticket_id
            WHERE t.organization_id IN {SeedOrganizations} AND a.field = 'LINK'
            """));
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket_audit_entry a JOIN ticket t ON t.id = a.ticket_id
            WHERE t.organization_id IN {SeedOrganizations} AND a.field = 'LINK'
              AND (a.old_value ~ '^POTENTIAL_DUPLICATE RET-' OR a.new_value ~ '^POTENTIAL_DUPLICATE RET-')
            """));
        Assert.Equal(5, await Count($"""
            SELECT count(*) FROM ticket_link l
            JOIN ticket t ON t.id = l.ticket_id
            JOIN ticket linked ON linked.id = l.linked_ticket_id
            WHERE t.organization_id IN {SeedOrganizations}
              AND (SELECT count(*) FROM ticket_audit_entry a
                   WHERE a.ticket_id = l.ticket_id AND a.field = 'LINK' AND a.actor_id = l.created_by
                     AND a.changed_at = l.created_at AND a.old_value IS NULL
                     AND a.new_value = CASE WHEN l.type = 'RELATED' THEN 'RELATED' ELSE 'POTENTIAL_DUPLICATE_OF' END
                                       || ' RET-' || linked.number) = 1
              AND (SELECT count(*) FROM ticket_audit_entry a
                   WHERE a.ticket_id = l.linked_ticket_id AND a.field = 'LINK' AND a.actor_id = l.created_by
                     AND a.changed_at = l.created_at AND a.old_value IS NULL
                     AND a.new_value = CASE WHEN l.type = 'RELATED' THEN 'RELATED' ELSE 'HAS_POTENTIAL_DUPLICATE' END
                                       || ' RET-' || t.number) = 1
            """));
    }

    [Fact]
    public async Task EverySeededLinkIsStoredFromTheLaterTicketToTheEarlierOne()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket_link l
            JOIN ticket t ON t.id = l.ticket_id
            JOIN ticket linked ON linked.id = l.linked_ticket_id
            WHERE t.organization_id IN {SeedOrganizations} AND t.number < linked.number
            """));
        Assert.Equal(5, await Count($"""
            SELECT count(*) FROM ticket_link l JOIN ticket t ON t.id = l.ticket_id
            WHERE t.organization_id IN {SeedOrganizations}
            """));
    }

    [Fact]
    public async Task LinkedTicketsWereUpdatedNoEarlierThanTheirLinks()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket_link l
            JOIN ticket t ON t.id = l.ticket_id
            JOIN ticket linked ON linked.id = l.linked_ticket_id
            WHERE t.organization_id IN {SeedOrganizations} AND (t.updated_at < l.created_at OR linked.updated_at < l.created_at)
            """));
    }

    [Fact]
    public async Task SeedsThreeOrganizationsThreeTeamsTenAccountsAndFiftyTickets()
    {
        Assert.Equal(3, await Count($"SELECT count(*) FROM organization WHERE id IN {SeedOrganizations}"));
        Assert.Equal(3, await Count("SELECT count(*) FROM team WHERE name IN ('Identity', 'Projects', 'Billing')"));
        Assert.Equal(10, await Count("SELECT count(*) FROM app_user WHERE id::text LIKE '00000000-0000-0000-0000-00000000a0%'"));
        Assert.Equal(50, await Count($"SELECT count(*) FROM ticket WHERE organization_id IN {SeedOrganizations}"));
    }

    [Fact]
    public async Task UntriagedTicketsAreUnansweredAndTicketsInSupportsHandsAreAnswered()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket
            WHERE organization_id IN {SeedOrganizations}
              AND (status = 'NEW' AND first_response_at IS NOT NULL
                   OR status IN ('IN_PROGRESS', 'WAITING_FOR_CUSTOMER', 'RESOLVED') AND first_response_at IS NULL)
            """));
    }

    [Fact]
    public async Task ClosedTicketsWereClosedByTheirLastStatusChange()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket t
            WHERE t.organization_id IN {SeedOrganizations} AND t.status = 'CLOSED'
              AND t.closed_at IS DISTINCT FROM (SELECT max(a.changed_at) FROM ticket_audit_entry a
                                                WHERE a.ticket_id = t.id AND a.field = 'STATUS')
            """));
    }

    [Fact]
    public async Task NothingHappensInTheFutureOrBeforeItsTicketWasCreated()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket t
            WHERE t.organization_id IN {SeedOrganizations} AND (t.updated_at > now() OR t.updated_at < t.created_at
                OR EXISTS (SELECT 1 FROM ticket_comment c WHERE c.ticket_id = t.id
                           AND (c.created_at > now() OR c.created_at < t.created_at))
                OR EXISTS (SELECT 1 FROM ticket_audit_entry a WHERE a.ticket_id = t.id
                           AND (a.changed_at > now() OR a.changed_at < t.created_at)))
            """));
    }

    [Fact]
    public async Task EveryStatusChangeEndsInTheTicketsCurrentStatus()
    {
        Assert.Equal(0, await Count($"""
            SELECT count(*) FROM ticket t
            WHERE t.organization_id IN {SeedOrganizations}
              AND t.status <> coalesce((SELECT a.new_value FROM ticket_audit_entry a
                                        WHERE a.ticket_id = t.id AND a.field = 'STATUS'
                                        ORDER BY a.changed_at DESC LIMIT 1), 'NEW')
            """));
    }

    private async Task<long> Count(string sql)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<long>(sql);
    }
}
