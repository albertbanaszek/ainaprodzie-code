using System.Net;
using System.Net.Sockets;
using System.Text;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Retrofit.Auth;

namespace Retrofit.Tests.Platform;

/// What only the running host decides: the background sweep, forwarded headers, and the requests an in-memory client cannot
/// send (an empty header value and a percent-encoded path reach the application as the socket delivers them).
[Collection("retrofit")]
public sealed class HostBehaviourTests(RetrofitFactory factory)
{
    [Fact]
    public void TheExpiredSessionSweepRunsAsAHostedService()
    {
        var hosted = factory.Host.Services.GetServices<IHostedService>();

        Assert.Single(hosted.OfType<ExpiredSessionSweeper>());
    }

    [Fact]
    public async Task TheSweepDeletesExpiredRowsWhenTheTenMinuteTimerTicks()
    {
        var user = await AuthClient.CreateUser(factory.DataSource);
        var tokenHash = new byte[32];
        Random.Shared.NextBytes(tokenHash);
        await using (var connection = await factory.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO user_session (token_hash, user_id, roles, created_at, last_accessed_at, expires_at)
                VALUES (@tokenHash, @userId, ARRAY['USER']::text[], now() - interval '2 days', now() - interval '2 days', now() - interval '1 day')
                """,
                new { tokenHash, userId = user.Id });
        }

        var clock = new ManualClock();
        using var sweeper = new ExpiredSessionSweeper(factory.DataSource, clock, NullLogger<ExpiredSessionSweeper>.Instance);
        await sweeper.StartAsync(CancellationToken.None);
        try
        {
            var timer = await clock.NextTimer();
            Assert.Equal(TimeSpan.FromMinutes(10), timer.Period);
            Assert.Equal(1, await CountSessions(user.Id));

            timer.Tick();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await CountSessions(user.Id) != 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
        }
        finally
        {
            await sweeper.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, await CountSessions(user.Id));
    }

    [Fact]
    public async Task XForwardedProtoHttpsMakesTheXsrfCookieSecureAndAddsHsts()
    {
        using var client = factory.Http();

        var plain = await client.GetAsync("/api/auth/session");
        var forwarded = await client.SendAsync(WithProto(HttpMethod.Get, "/api/auth/session", "https"));

        Assert.DoesNotContain("; Secure", AuthClient.SetCookie(plain, "XSRF-TOKEN"));
        Assert.False(plain.Headers.Contains("Strict-Transport-Security"));
        Assert.EndsWith("; Path=/; SameSite=Lax; Secure", AuthClient.SetCookie(forwarded, "XSRF-TOKEN"));
        Assert.Equal("max-age=31536000 ; includeSubDomains", forwarded.Headers.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task XForwardedProtoHttpKeepsTheXsrfCookieInsecure()
    {
        using var client = factory.Http();

        var response = await client.SendAsync(WithProto(HttpMethod.Get, "/api/auth/session", "http"));

        Assert.DoesNotContain("; Secure", AuthClient.SetCookie(response, "XSRF-TOKEN"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task AnEmptyIdempotencyKeyHeaderOverARealSocketIsRefusedAsInvalid()
    {
        var user = await AuthClient.CreateUser(factory.DataSource);
        var session = await factory.Login(user.Email, user.Password);
        const string csrf = "0f8fad5b-d9cb-469f-a165-70867728950e";
        const string body = """{"title":"Keyed"}""";

        var response = await RawRequest(
            $"POST /api/tickets HTTP/1.1\r\nCookie: SESSION={session}; XSRF-TOKEN={csrf}\r\nX-XSRF-TOKEN: {csrf}\r\nIdempotency-Key:\r\n"
            + $"Content-Type: application/json\r\nContent-Length: {body.Length}\r\n", body);

        Assert.StartsWith("HTTP/1.1 422", response);
        Assert.Contains("idempotencyKey.invalid", response);
    }

    [Fact]
    public async Task APercentEncodedApiPathIsStillBehindTheRouteMatrixOverARealSocket()
    {
        var anonymous = await RawRequest("GET /%61pi/tickets HTTP/1.1\r\n");

        Assert.StartsWith("HTTP/1.1 401", anonymous);
        Assert.Contains("auth/unauthenticated", anonymous);
    }

    /// A clock whose timer fires only when the test says so; records the period the sweeper asked for.
    private sealed class ManualClock : TimeProvider
    {
        private readonly TaskCompletionSource<ManualTimer> _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ManualTimer> NextTimer() => _created.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, period);
            _created.TrySetResult(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan period) : ITimer
    {
        public TimeSpan Period { get; } = period;

        public void Tick() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private async Task<int> CountSessions(Guid userId) =>
        await factory.Scalar<int>("SELECT count(*)::int FROM user_session WHERE user_id = @userId", new { userId });

    private static HttpRequestMessage WithProto(HttpMethod method, string uri, string proto)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("X-Forwarded-Proto", proto);
        return request;
    }

    /// Sends `head` (request line and headers, each ending in CRLF) and `body` to the application served by Kestrel, so the
    /// bytes are parsed by the real server rather than handed over as an in-memory request.
    private async Task<string> RawRequest(string head, string body = "")
    {
        await using var kestrel = factory.Host.WithWebHostBuilder(_ => { });
        kestrel.UseKestrel(0);
        kestrel.StartServer();
        var address = kestrel.ClientOptions.BaseAddress;

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(address.Host, address.Port);
        var stream = tcp.GetStream();
        var bytes = Encoding.UTF8.GetBytes($"{head}Host: {address.Host}:{address.Port}\r\nConnection: close\r\n\r\n{body}");
        await stream.WriteAsync(bytes);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }
}
