using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Retrofit.Tests;

/// The application against the schema-only database. The Java suite's two health cases (`healthIsPublicAndUp`,
/// `livenessAndReadinessProbesArePublicAndUp`) are carried by `Platform.HealthTests`.
[Collection("retrofit")]
public sealed class ApplicationTests(RetrofitFactory factory) : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("DELETE FROM app_user WHERE email LIKE '%@x.test'");
        await connection.ExecuteAsync("DELETE FROM organization WHERE name = 'x.test'");
    }

    [Fact]
    public void TimeProviderIsRegisteredAndTellsUtcTime()
    {
        var clock = factory.Host.Services.GetRequiredService<TimeProvider>();

        var now = clock.GetUtcNow();

        Assert.Equal(TimeSpan.Zero, now.Offset);
        Assert.InRange((DateTimeOffset.UtcNow - now).Duration(), TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task SchemaChangesetsRunButDevSeedDoesNotUnderTestContext()
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        var ids = (await connection.QueryAsync<string>("SELECT id FROM databasechangelog")).ToList();

        Assert.Contains("db-202610071200-spring-session", ids);
        Assert.Contains("db-202610071201-app-user", ids);
        Assert.DoesNotContain("db-202610071202-dev-seed-users", ids);
    }

    [Fact]
    public async Task SeededAccountsAreAbsentUnderTestContext()
    {
        var count = await factory.Scalar<long>("SELECT count(*) FROM app_user WHERE email IN ('user@example.com', 'support@example.com')");

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task SchemaConstraintsRejectInvalidUsers()
    {
        var organization = await InsertOrganization();

        Assert.Contains("app_user_roles_check", (await Assert.ThrowsAsync<PostgresException>(() => InsertUser("admin@x.test", "{ADMIN}", "en", organization))).Message);
        Assert.Contains("app_user_roles_check", (await Assert.ThrowsAsync<PostgresException>(() => InsertUser("empty@x.test", "{}", "en", organization))).Message);
        Assert.Contains("app_user_language_check", (await Assert.ThrowsAsync<PostgresException>(() => InsertUser("german@x.test", "{USER}", "de", organization))).Message);

        await InsertUser("user@x.test", "{USER}", "en", organization);
        Assert.Contains("app_user_email_lower_ux", (await Assert.ThrowsAsync<PostgresException>(() => InsertUser("USER@x.test", "{USER}", "en", organization))).Message);
    }

    private async Task<Guid> InsertOrganization()
    {
        var id = Guid.NewGuid();
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at) VALUES (@id, 'x.test', 60, now(), now())",
            new { id });
        return id;
    }

    private async Task InsertUser(string email, string roles, string language, Guid organization)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, language, created_at, updated_at)
            VALUES (@id, @email, 'Test', '{noop}x', CAST(@roles AS text[]), @organization, @language, now(), now())
            """,
            new { id = Guid.NewGuid(), email, roles, organization, language });
    }
}
