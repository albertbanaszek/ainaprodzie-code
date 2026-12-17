using Dapper;
using Npgsql;

namespace Retrofit.Tests.Platform;

[Collection("retrofit")]
public class StartupTests(RetrofitFactory factory)
{
    [Fact]
    public async Task AnUnknownPathAnswers404()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/nope");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheFixtureSchemaHasTheUserSessionTable()
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();

        var columns = (await connection.QueryAsync<string>(
            "SELECT column_name FROM information_schema.columns WHERE table_name = 'user_session' ORDER BY column_name"))
            .ToArray();
        var constraints = (await connection.QueryAsync<string>(
            "SELECT conname FROM pg_constraint WHERE conrelid = 'user_session'::regclass AND contype IN ('p', 'f', 'c') ORDER BY conname"))
            .ToArray();
        var indexes = (await connection.QueryAsync<string>(
            "SELECT indexname FROM pg_indexes WHERE tablename = 'user_session' ORDER BY indexname"))
            .ToArray();

        Assert.Equal(["created_at", "expires_at", "last_accessed_at", "roles", "token_hash", "user_id"], columns);
        Assert.Equal(
            ["ck_user_session_token_hash_length", "fk_user_session_app_user", "pk_user_session"], constraints);
        Assert.Contains("ix_user_session_user_id", indexes);
        Assert.Contains("ix_user_session_expires_at", indexes);
    }
}
