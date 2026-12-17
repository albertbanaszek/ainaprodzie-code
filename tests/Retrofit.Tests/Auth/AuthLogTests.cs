using System.Net;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;

namespace Retrofit.Tests.Auth;

/// The log lines of the auth flow, which the Java oracle cannot see over HTTP.
[Collection("retrofit")]
public class AuthLogTests(RetrofitFactory factory)
{
    private const string Problems = "https://retrofit.app/problems/";

    [Fact]
    public async Task AFailedLoginIsLoggedWithoutTheCredentials()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);
        var user = await AuthClient.CreateUser(factory.DataSource);

        var response = await AuthClient.Login(client, user.Email, "wrong-password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var messages = host.Services.GetFakeLogCollector().GetSnapshot().Select(record => record.Message).ToList();
        Assert.Contains(messages, message =>
            message.StartsWith("Request refused: POST /api/auth/login -> 401 " + Problems + "auth/invalid-credentials"));
        Assert.DoesNotContain(messages, message => message.Contains(user.Email) || message.Contains("wrong-password"));
    }

    [Fact]
    public async Task ADatabaseFailureDuringLoginIsLoggedAtErrorAndAnswered500()
    {
        const string Unreachable = "Host=127.0.0.1;Port=1;Database=retrofit;Username=retrofit;Password=retrofit;Timeout=3";
        using var host = factory.Host.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", Unreachable);
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging()));
        });
        using var client = host.CreateClient(AuthClient.NoCookieJar);

        var response = await AuthClient.Login(client, "someone@example.test", "secret");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(Problems + "internal", await response.Content.ReadAsStringAsync());
        Assert.Contains(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error && record.Message == "Authentication could not be checked");
    }

    [Fact]
    public async Task AMissingCsrfTokenIsLoggedAsAWarning()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);

        var response = await client.PostAsync("/api/auth/logout", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Message.StartsWith("Request refused: POST /api/auth/logout -> 403 "));
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.EndsWith(Problems + "auth/forbidden principal=none", line.Message);
    }

    [Fact]
    public async Task AnAnonymousSessionProbeIsLoggedAtInfoAndSetsTheCsrfCookie()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);

        var response = await client.GetAsync("/api/auth/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("XSRF-TOKEN="));
        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Message.StartsWith("Request refused: GET /api/auth/session -> 401 "));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.EndsWith(Problems + "auth/unauthenticated principal=none", line.Message);
    }

    [Fact]
    public async Task AUserLookupFailureOnASignedInCallIsLoggedAtErrorAndAnswered500()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);
        var user = await AuthClient.CreateUser(factory.DataSource);
        var login = await AuthClient.Login(client, user.Email, user.Password);
        var session = AuthClient.CookieValue(login, "SESSION");

        HttpResponseMessage response;
        await Execute("ALTER TABLE app_user RENAME TO app_user_unavailable");
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
            request.Headers.Add("Cookie", $"SESSION={session}");
            response = await client.SendAsync(request);
        }
        finally
        {
            await Execute("ALTER TABLE app_user_unavailable RENAME TO app_user");
        }

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(Problems + "internal", await response.Content.ReadAsStringAsync());
        Assert.Contains(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error && record.Message == "Signed-in user could not be checked");
    }

    private WebApplicationFactory<Program> LoggingHost() =>
        factory.Host.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));

    private async Task Execute(string sql)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(sql);
    }
}

/// A user the tests can sign in as, and the requests a script-less client sends: the CSRF cookie and header by hand.
internal sealed record TestLogin(Guid Id, string Email, string Password);

internal static class AuthClient
{
    public static readonly WebApplicationFactoryClientOptions NoCookieJar = new() { HandleCookies = false };

    public static async Task<TestLogin> CreateUser(NpgsqlDataSource dataSource, string role = "USER", bool enabled = true)
    {
        var id = Guid.NewGuid();
        var email = $"Test.User-{id:N}@Retrofit.test";
        const string password = "correct horse battery staple";
        await using var connection = await dataSource.OpenConnectionAsync();
        var affiliation = Guid.NewGuid();
        if (role == "USER")
        {
            await connection.ExecuteAsync(
                "INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at) VALUES (@id, @name, 240, now(), now())",
                new { id = affiliation, name = $"org-{affiliation}" });
        }
        else
        {
            await connection.ExecuteAsync(
                "INSERT INTO team (id, name, description, created_at, updated_at) VALUES (@id, @name, 'Test team', now(), now())",
                new { id = affiliation, name = $"team-{affiliation}" });
        }

        await connection.ExecuteAsync(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, enabled, organization_id, team_id, language, created_at, updated_at)
            VALUES (@id, @email, 'Test User', @hash, ARRAY[@role]::text[], @enabled,
                    CASE WHEN @role = 'USER' THEN @affiliation END, CASE WHEN @role = 'SUPPORT' THEN @affiliation END, 'en', now(), now())
            """,
            new { id, email, hash = "{bcrypt}" + BCrypt.Net.BCrypt.HashPassword(password, 4), role, enabled, affiliation });
        return new TestLogin(id, email, password);
    }

    /// Primes the CSRF cookie with a throwaway token and posts the login with it.
    public static Task<HttpResponseMessage> Login(HttpClient client, string email, string password, string? session = null)
    {
        const string token = "0f8fad5b-d9cb-469f-a165-70867728950e";
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        request.Headers.Add("Cookie", $"XSRF-TOKEN={token}" + (session is null ? "" : $"; SESSION={session}"));
        request.Headers.Add("X-XSRF-TOKEN", token);
        request.Content = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new { email, password }), Encoding.UTF8, "application/json");
        return client.SendAsync(request);
    }

    public static string CookieValue(HttpResponseMessage response, string name) =>
        SetCookie(response, name).Split(';')[0][(name.Length + 1)..];

    public static string SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").Single(cookie => cookie.StartsWith(name + "=", StringComparison.Ordinal));
}
