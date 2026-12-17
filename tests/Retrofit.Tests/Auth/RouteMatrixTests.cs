using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Retrofit.Auth;

namespace Retrofit.Tests.Auth;

[Collection("retrofit")]
public class RouteMatrixTests(RetrofitFactory factory)
{
    private const string Xsrf = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private static readonly WebApplicationFactoryClientOptions NoCookieJar = new() { HandleCookies = false };

    [Fact]
    public async Task AnUnknownApiPathIsUnauthorizedWhenAnonymous()
    {
        using var host = factory.Host.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));
        using var client = host.CreateClient(NoCookieJar);

        var response = await client.GetAsync("/api/no-such-thing");

        await AssertProblem(response, HttpStatusCode.Unauthorized, "auth/unauthenticated", "Authentication is required to access this resource.");
        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(), record => record.Message.StartsWith("Request refused: GET /api/no-such-thing"));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.EndsWith("-> 401 https://retrofit.app/problems/auth/unauthenticated principal=none", line.Message);
    }

    [Fact]
    public async Task SegmentsAreComparedCaseInsensitively()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var path in new[] { "/API/tickets", "/Api/Teams", "/actuator/INFO", "/%61pi/tickets" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/API/META")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Actuator/Health/Liveness")).StatusCode);
    }

    [Fact]
    public async Task AnyGetOutsideApiIsPermitted()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var path in new[] { "/", "/login", "/tickets/123", "/assets/missing-abc.js", "/favicon.ico" })
        {
            var status = (await client.GetAsync(path)).StatusCode;
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    [Fact]
    public async Task ANonGetOutsideApiIsUnauthorizedWhenAnonymous()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            var request = new HttpRequestMessage(method, "/login");
            request.Headers.Add("Cookie", "XSRF-TOKEN=" + Xsrf);
            request.Headers.Add("X-XSRF-TOKEN", Xsrf);
            var response = await client.SendAsync(request);
            await AssertProblem(response, HttpStatusCode.Unauthorized, "auth/unauthenticated", "Authentication is required to access this resource.");
        }
    }

    [Fact]
    public async Task ASignedInUserWithoutTheSupportRoleIsForbiddenOnTeams()
    {
        using var host = factory.Host.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));
        using var client = host.CreateClient(NoCookieJar);
        var (userId, token) = await SignIn(host, "USER", enabled: true);

        var teams = await Get(client, "/api/teams", token);
        var other = await Get(client, "/api/no-such-thing", token);

        await AssertProblem(teams, HttpStatusCode.Forbidden, "auth/forbidden", "You do not have permission to perform this action.");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(), record => record.Message.StartsWith("Request refused: GET /api/teams"));
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.EndsWith($"principal={userId}", line.Message);
    }

    [Fact]
    public async Task SupportPassesTheTeamsRule()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);
        var (_, token) = await SignIn(factory.Host, "SUPPORT", enabled: true);

        var teams = await Get(client, "/api/teams", token);

        Assert.NotEqual(HttpStatusCode.Unauthorized, teams.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, teams.StatusCode);
    }

    [Fact]
    public async Task ADisabledUserLosesTheSessionAndGetsTheSame401()
    {
        using var host = factory.Host.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));
        using var client = host.CreateClient(NoCookieJar);
        var (userId, token) = await SignIn(host, "USER", enabled: false);

        var response = await Get(client, "/api/no-such-thing", token);
        var again = await Get(client, "/api/no-such-thing", token);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "auth/unauthenticated", "Authentication is required to access this resource.");
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Contains(host.Services.GetFakeLogCollector().GetSnapshot(), record =>
            record.Level == LogLevel.Information
            && record.Message == $"Signed-in user {userId} is disabled or removed: session invalidated");
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM user_session WHERE user_id = @userId", new { userId }));
    }

    [Fact]
    public async Task ADisabledUserStillReachesMetaAndLogout()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);
        var (_, token) = await SignIn(factory.Host, "USER", enabled: false);

        var meta = await Get(client, "/api/meta", token);
        var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("Cookie", $"SESSION={token}; XSRF-TOKEN={Xsrf}");
        logout.Headers.Add("X-XSRF-TOKEN", Xsrf);
        logout.Content = new StringContent("", Encoding.UTF8);
        var response = await client.SendAsync(logout);

        Assert.Equal(HttpStatusCode.OK, meta.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<HttpResponseMessage> Get(HttpClient client, string path, string sessionToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"SESSION={sessionToken}; XSRF-TOKEN={Xsrf}");
        return client.SendAsync(request);
    }

    private async Task<(Guid UserId, string Token)> SignIn(WebApplicationFactory<Program> host, string role, bool enabled)
    {
        var organizationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await using (var connection = await factory.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
                VALUES (@organizationId, @name, 60, now(), now());
                INSERT INTO team (id, name, description, created_at, updated_at)
                VALUES (@organizationId, @name, 'Route test', now(), now());
                INSERT INTO app_user (id, email, display_name, password_hash, roles, enabled, organization_id, team_id, created_at, updated_at)
                VALUES (@userId, @email, 'Route Test', 'x', ARRAY[@role], @enabled,
                        CASE WHEN @role = 'USER' THEN @organizationId END,
                        CASE WHEN @role = 'SUPPORT' THEN @organizationId END, now(), now());
                """,
                new { organizationId, userId, role, enabled, name = $"org-{organizationId}", email = $"{userId}@example.test" });
        }

        var token = await host.Services.GetRequiredService<SessionStore>()
            .Create(userId, new HashSet<Role> { Enum.Parse<Role>(role) });
        return (userId, token);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string slug, string detail)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("https://retrofit.app/problems/" + slug, body.RootElement.GetProperty("type").GetString());
        Assert.Equal(detail, body.RootElement.GetProperty("detail").GetString());
    }
}
