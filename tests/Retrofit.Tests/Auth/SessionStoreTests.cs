using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Retrofit.Auth;

namespace Retrofit.Tests.Auth;

[Collection("retrofit")]
public class SessionStoreTests(RetrofitFactory factory)
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SessionRow
    {
        public byte[] TokenHash { get; set; } = [];

        public Guid UserId { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime LastAccessedAt { get; set; }

        public DateTime ExpiresAt { get; set; }
    }

    [Fact]
    public async Task CreateStoresTheSha256OfTheTokenNeverTheToken()
    {
        var userId = await InsertUser();
        var store = new SessionStore(factory.DataSource, new TestClock(Start));

        var token = await store.Create(userId, new HashSet<Role> { Role.USER });

        var row = (await Rows(userId)).Single();
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), row.TokenHash);
        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        Assert.Equal(Start.UtcDateTime, row.CreatedAt);
        Assert.Equal(Start.UtcDateTime, row.LastAccessedAt);
        Assert.Equal(Start.AddHours(8).UtcDateTime, row.ExpiresAt);
        var found = await store.Find(token);
        Assert.Equal(userId, found!.UserId);
        Assert.Equal(new HashSet<Role> { Role.USER }, found.Roles);
    }

    [Fact]
    public async Task RolesAreStoredInDeclarationOrderWhateverOrderTheSetHolds()
    {
        var userId = await InsertUser();
        var store = new SessionStore(factory.DataSource, new TestClock(Start));

        await store.Create(userId, new HashSet<Role> { Role.SUPPORT, Role.USER });

        await using var connection = await factory.DataSource.OpenConnectionAsync();
        var stored = await connection.QuerySingleAsync<string[]>("SELECT roles FROM user_session WHERE user_id = @userId", new { userId });
        Assert.Equal(["USER", "SUPPORT"], stored);
    }

    [Fact]
    public async Task AnAcceptedLookupSlidesTheExpiryByEightHours()
    {
        var userId = await InsertUser();
        var clock = new TestClock(Start);
        var store = new SessionStore(factory.DataSource, clock);
        var token = await store.Create(userId, new HashSet<Role> { Role.USER });

        clock.Now = Start.AddHours(3);
        Assert.NotNull(await store.Find(token));

        var row = (await Rows(userId)).Single();
        Assert.Equal(Start.AddHours(3).UtcDateTime, row.LastAccessedAt);
        Assert.Equal(Start.AddHours(11).UtcDateTime, row.ExpiresAt);
        Assert.Equal(Start.UtcDateTime, row.CreatedAt);
    }

    [Fact]
    public async Task AnExpiredRowIsRefused()
    {
        var userId = await InsertUser();
        var clock = new TestClock(Start);
        var store = new SessionStore(factory.DataSource, clock);
        var token = await store.Create(userId, new HashSet<Role> { Role.USER });

        clock.Now = Start.AddHours(8);

        Assert.Null(await store.Find(token));
        Assert.Equal(Start.AddHours(8).UtcDateTime, (await Rows(userId)).Single().ExpiresAt);
        Assert.Null(await store.Find("not-a-token"));
    }

    [Fact]
    public async Task TheSweepDeletesOnlyExpiredRows()
    {
        var userId = await InsertUser();
        var live = await new SessionStore(factory.DataSource, TimeProvider.System).Create(userId, new HashSet<Role> { Role.USER });
        var expired = await new SessionStore(factory.DataSource, new TestClock(DateTimeOffset.UtcNow.AddDays(-2)))
            .Create(userId, new HashSet<Role> { Role.USER });
        var sweeper = new ExpiredSessionSweeper(factory.DataSource, TimeProvider.System, NullLogger<ExpiredSessionSweeper>.Instance);

        await sweeper.Sweep();

        var remaining = (await Rows(userId)).Select(row => row.TokenHash).ToList();
        Assert.Contains(SHA256.HashData(Encoding.UTF8.GetBytes(live)), remaining, new BytesComparer());
        Assert.DoesNotContain(SHA256.HashData(Encoding.UTF8.GetBytes(expired)), remaining, new BytesComparer());
        Assert.Single(remaining);
    }

    [Fact]
    public async Task DeleteRemovesTheRow()
    {
        var userId = await InsertUser();
        var store = new SessionStore(factory.DataSource, TimeProvider.System);
        var token = await store.Create(userId, new HashSet<Role> { Role.USER });
        var other = await store.Create(userId, new HashSet<Role> { Role.USER });

        await store.Delete(token);

        Assert.Null(await store.Find(token));
        Assert.NotNull(await store.Find(other));
        Assert.Single(await Rows(userId));
    }

    [Fact]
    public async Task AnAnonymousApiRequestCreatesNoSessionAndNoSessionCookie()
    {
        var before = await CountSessions();
        using var client = factory.CreateClient();

        var api = await client.GetAsync("/api/meta");
        var actuator = await client.GetAsync("/actuator/health");
        var post = await client.PostAsync("/api/auth/login", new StringContent("{}", Encoding.UTF8, "application/json"));

        foreach (var response in new[] { api, actuator, post })
        {
            Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("SESSION=")));
        }

        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Equal(before, await CountSessions());
    }

    private sealed class BytesComparer : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[]? x, byte[]? y) => x!.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj) => BitConverter.ToInt32(obj, 0);
    }

    private async Task<Guid> InsertUser()
    {
        var organizationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
            VALUES (@organizationId, @name, 60, now(), now());
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, created_at, updated_at)
            VALUES (@userId, @email, 'Session Test', 'x', ARRAY['USER'], @organizationId, now(), now());
            """,
            new { organizationId, userId, name = $"org-{organizationId}", email = $"{userId}@example.test" });
        return userId;
    }

    private async Task<List<SessionRow>> Rows(Guid userId)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        return (await connection.QueryAsync<SessionRow>(
            """
            SELECT token_hash AS TokenHash, user_id AS UserId, created_at AS CreatedAt,
                   last_accessed_at AS LastAccessedAt, expires_at AS ExpiresAt
            FROM user_session WHERE user_id = @userId
            """,
            new { userId })).ToList();
    }

    private async Task<long> CountSessions()
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM user_session");
    }
}
