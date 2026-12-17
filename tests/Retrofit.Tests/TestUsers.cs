using Dapper;
using Npgsql;
using Retrofit.Auth;

namespace Retrofit.Tests;

internal sealed record TestUser(Guid Id, string Email, string Password);

/// Creates `app_user` rows for server suites through the real schema, hashed as the application verifies them.
internal sealed class TestUsers(NpgsqlDataSource dataSource)
{
    private const string Password = "correct horse battery staple";

    /// An enabled user with a unique mixed-case email, language `en` and a known password. A customer (`USER`) gets an
    /// organization of their own and support staff (`SUPPORT`) a team of their own, as the schema requires.
    public async Task<TestUser> Create(Role role)
    {
        var id = Guid.NewGuid();
        var email = $"Test.User-{id:N}@Retrofit.test";
        var affiliationId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        if (role == Role.USER)
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
                VALUES (@id, @name, 240, now(), now())
                """,
                new { id = affiliationId, name = $"Test Organization {id:N}" });
        }
        else
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO team (id, name, description, created_at, updated_at)
                VALUES (@id, @name, 'Test team', now(), now())
                """,
                new { id = affiliationId, name = $"Test Team {id:N}" });
        }

        await connection.ExecuteAsync(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, team_id, language,
                                  created_at, updated_at)
            VALUES (@id, @email, 'Test User', @passwordHash, ARRAY[@role]::text[],
                    CASE WHEN @role = 'USER' THEN @affiliationId END, CASE WHEN @role = 'SUPPORT' THEN @affiliationId END,
                    'en', now(), now())
            """,
            new { id, email, passwordHash = "{bcrypt}" + BCrypt.Net.BCrypt.HashPassword(Password, 4), role = role.ToString(), affiliationId });
        return new TestUser(id, email, Password);
    }

    public async Task Disable(Guid id)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE app_user SET enabled = false WHERE id = @id", new { id });
    }

    public async Task Enable(Guid id)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE app_user SET enabled = true WHERE id = @id", new { id });
    }
}
