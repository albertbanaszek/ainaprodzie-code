using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace Retrofit.Auth;

internal sealed record StoredSession(Guid UserId, IReadOnlySet<Role> Roles);

/// Sessions in `user_session`, keyed by the SHA-256 of the cookie token: the token itself is never written anywhere.
internal sealed class SessionStore(NpgsqlDataSource dataSource, TimeProvider clock)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromHours(8);

    private sealed class Row
    {
        public Guid UserId { get; set; }

        public string[] Roles { get; set; } = [];
    }

    /// Stores a new session and returns the token to put in the cookie.
    public async Task<string> Create(Guid userId, IReadOnlySet<Role> roles, CancellationToken ct = default)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO user_session (token_hash, user_id, roles, created_at, last_accessed_at, expires_at)
            VALUES (@hash, @userId, @roles, @now, @now, @expiresAt)
            """,
            new
            {
                hash = Hash(token),
                userId,
                roles = roles.Select(role => role.ToString()).Order().ToArray(),
                now,
                expiresAt = now + Timeout,
            },
            cancellationToken: ct));
        return token;
    }

    /// Finds an unexpired session and, in the same statement, slides its expiry: every accepted request extends it.
    public async Task<StoredSession?> Find(string token, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            """
            UPDATE user_session
            SET last_accessed_at = @now, expires_at = @expiresAt
            WHERE token_hash = @hash AND expires_at > @now
            RETURNING user_id AS UserId, roles AS Roles
            """,
            new { hash = Hash(token), now, expiresAt = now + Timeout },
            cancellationToken: ct));
        return row is null ? null : new StoredSession(row.UserId, row.Roles.Select(Enum.Parse<Role>).ToHashSet());
    }

    public async Task Delete(string token, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM user_session WHERE token_hash = @hash", new { hash = Hash(token) }, cancellationToken: ct));
    }

    public async Task DeleteForUser(Guid userId, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM user_session WHERE user_id = @userId", new { userId }, cancellationToken: ct));
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
