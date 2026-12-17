using Dapper;
using Npgsql;

namespace Retrofit.Tests;

/// Creates organizations and teams for server suites and moves `TestUsers` accounts into them, always through the real
/// schema: a customer moves to another organization, support staff to another team.
internal sealed class TestOrganizations(NpgsqlDataSource dataSource)
{
    /// An organization named `namePrefix` plus a random token.
    public async Task<Guid> CreateOrganization(string namePrefix, int slaMinutes)
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
            VALUES (@id, @name, @slaMinutes, now(), now())
            """,
            new { id, name = namePrefix + Token(), slaMinutes });
        return id;
    }

    /// A team named `namePrefix` plus a random token.
    public async Task<Guid> CreateTeam(string namePrefix)
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO team (id, name, description, created_at, updated_at)
            VALUES (@id, @name, 'Test team.', now(), now())
            """,
            new { id, name = namePrefix + Token() });
        return id;
    }

    public async Task MoveCustomer(Guid userId, Guid organizationId)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE app_user SET organization_id = @organizationId, updated_at = now() WHERE id = @userId",
            new { organizationId, userId });
    }

    public async Task MoveSupport(Guid userId, Guid teamId)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE app_user SET team_id = @teamId, updated_at = now() WHERE id = @userId",
            new { teamId, userId });
    }

    private static string Token() => Guid.NewGuid().ToString("N")[..8];
}
