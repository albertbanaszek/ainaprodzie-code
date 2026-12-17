using Dapper;
using Npgsql;

namespace Retrofit.Tests.Organization;

/// Constraints of the organization and team tables that the endpoints rely on, exercised with real inserts.
[Collection("retrofit")]
public sealed class OrganizationSchemaTests(RetrofitFactory factory)
{
    [Fact]
    public async Task CustomerWithUnknownOrganizationIsRejected()
    {
        var failure = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = await factory.DataSource.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, language,
                                      created_at, updated_at)
                VALUES (@id, @email, 'Test', '{noop}x', ARRAY['USER']::text[], @organizationId, 'en', now(), now())
                """,
                new { id = Guid.NewGuid(), email = $"orphan-{Token()}@x.test", organizationId = Guid.NewGuid() });
        });

        Assert.Contains("app_user_organization_fk", failure.Message);
    }

    [Fact]
    public async Task OrganizationWithoutPositiveSlaIsRejected()
    {
        Assert.Contains("organization_sla_positive_check", (await Assert.ThrowsAsync<PostgresException>(() => InsertOrganization($"zero-{Token()}", 0))).Message);
        Assert.Contains("organization_sla_positive_check", (await Assert.ThrowsAsync<PostgresException>(() => InsertOrganization($"negative-{Token()}", -1))).Message);
        Assert.Contains("first_response_sla_minutes", (await Assert.ThrowsAsync<PostgresException>(() => InsertOrganization($"missing-{Token()}", null))).Message);
    }

    [Fact]
    public async Task OrganizationAndTeamNamesAreUnique()
    {
        var organizationName = $"Acme-{Token()}";
        await InsertOrganization(organizationName, 60);
        var duplicateOrganization = await Assert.ThrowsAsync<PostgresException>(() => InsertOrganization(organizationName, 60));
        Assert.Contains("organization_name_ux", duplicateOrganization.Message);

        var teamId = await new TestOrganizations(factory.DataSource).CreateTeam("Helpdesk-");
        var teamName = await factory.Scalar<string>("SELECT name FROM team WHERE id = @id", new { id = teamId });
        var duplicateTeam = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = await factory.DataSource.OpenConnectionAsync();
            await connection.ExecuteAsync(
                "INSERT INTO team (id, name, description, created_at, updated_at) VALUES (@id, @name, 'Test team.', now(), now())",
                new { id = Guid.NewGuid(), name = teamName });
        });
        Assert.Contains("team_name_ux", duplicateTeam.Message);
    }

    private async Task InsertOrganization(string name, int? slaMinutes)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
            VALUES (@id, @name, @slaMinutes, now(), now())
            """,
            new { id = Guid.NewGuid(), name, slaMinutes });
    }

    private static string Token() => Guid.NewGuid().ToString("N")[..8];
}
