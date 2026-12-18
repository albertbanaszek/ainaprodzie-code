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

/// The session login flow over the real server, sending cookies and the CSRF header by hand as the SPA does. The log
/// lines the flow writes are read from a fake logger in the host, which the Java suite read from the captured output.
[Collection("retrofit")]
public sealed class AuthFlowTests(RetrofitFactory factory) : IDisposable
{
    private const string Problems = "https://retrofit.app/problems/";

    private readonly TestUsers _users = new(factory.DataSource);
    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task LoginWithMixedCaseEmailReturnsSessionUserAndHardenedCookie()
    {
        var user = await _users.Create(Role.SUPPORT);
        var csrf = await AuthClient.PrimeCsrf(_http);

        var login = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header,
            Json(new { email = user.Email.ToUpperInvariant(), password = user.Password })));

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionCookie = AuthClient.SetCookie(login, "SESSION");
        Assert.Contains("HttpOnly", sessionCookie);
        Assert.Contains("Secure", sessionCookie);
        Assert.Contains("SameSite=Lax", sessionCookie);
        Assert.DoesNotContain("Max-Age", sessionCookie, StringComparison.OrdinalIgnoreCase);

        var loginBody = await login.Content.ReadAsStringAsync();
        var session = await AuthClient.Get(_http, "/api/auth/session", AuthClient.CookieValue(login, "SESSION"));
        var sessionBody = await session.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Equal(loginBody, sessionBody);
        var body = Assert.IsType<Dictionary<string, object?>>(AuthClient.Plain(JsonDocument.Parse(sessionBody).RootElement));
        Assert.Equal(["displayName", "email", "id", "language", "roles"], body.Keys.Order());
        Assert.Equal(user.Id.ToString(), body["id"]);
        Assert.Equal(user.Email, body["email"]);
        Assert.Equal(new List<object?> { "SUPPORT" }, body["roles"]);
        Assert.Equal("en", body["language"]);
        foreach (var response in new[] { loginBody, sessionBody })
        {
            Assert.DoesNotContain("password", response);
            Assert.DoesNotContain("$2a$", response);
            Assert.DoesNotContain("{bcrypt}", response);
        }
    }

    [Fact]
    public async Task EveryCredentialFailureIsTheSameUnauthorizedProblem()
    {
        var user = await _users.Create(Role.USER);
        var disabled = await _users.Create(Role.USER);
        await _users.Disable(disabled.Id);

        var bodies = new[]
        {
            $$"""{"email":"{{user.Email}}","password":"wrong-password"}""",
            $$"""{"email":"nobody@retrofit.test","password":"{{user.Password}}"}""",
            $$"""{"email":"{{disabled.Email}}","password":"{{disabled.Password}}"}""",
            """{"email":"","password":""}""",
            """{"email":"  ","password":" "}""",
            "{}",
        };

        var responses = new List<(HttpResponseMessage Response, string Body)>();
        foreach (var body in bodies)
        {
            var response = await PostLogin(_http, body);
            responses.Add((response, await response.Content.ReadAsStringAsync()));
        }

        foreach (var (response, body) in responses)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.True(AuthClient.IsProblemJson(response));
            Assert.Contains($"\"type\":\"{Problems}auth/invalid-credentials\"", body);
            Assert.Contains("\"detail\":\"Invalid email or password.\"", body);
            Assert.Equal(responses[0].Body, body);
        }
    }

    [Fact]
    public async Task AFailedLoginIsLoggedWithoutTheCredentials()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);
        var user = await _users.Create(Role.USER);

        await PostLogin(client, $$"""{"email":"{{user.Email}}","password":"wrong-password"}""");

        var messages = Messages(host);
        Assert.Contains(messages, message =>
            message.StartsWith($"Request refused: POST /api/auth/login -> 401 {Problems}auth/invalid-credentials"));
        Assert.DoesNotContain(messages, message => message.Contains(user.Email));
        Assert.DoesNotContain(messages, message => message.Contains("wrong-password"));
    }

    [Fact]
    public async Task ADatabaseFailureDuringLoginIsAnInternalErrorNotBadCredentials()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);
        var user = await _users.Create(Role.USER);
        var csrf = await AuthClient.PrimeCsrf(client);

        HttpResponseMessage response;
        await Execute("ALTER TABLE app_user RENAME TO app_user_unavailable");
        try
        {
            response = await client.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header,
                Json(new { email = user.Email, password = user.Password })));
        }
        finally
        {
            await Execute("ALTER TABLE app_user_unavailable RENAME TO app_user");
        }

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains($"\"type\":\"{Problems}internal\"", await response.Content.ReadAsStringAsync());
        Assert.Contains(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error && record.Message == "Authentication could not be checked");
    }

    [Fact]
    public async Task MalformedLoginBodyIsBadRequestNotUnauthorized()
    {
        var response = await PostLogin(_http, "{not json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"type\":\"{Problems}malformed-request\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LoginBodyOfAnotherMediaTypeIsUnsupportedMediaType()
    {
        var csrf = await AuthClient.PrimeCsrf(_http);
        var request = AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header);
        request.Content = new StringContent("""{"email":"a@b.c","password":"x"}""", Encoding.UTF8, "text/plain");

        var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Contains($"\"type\":\"{Problems}unsupported-media-type\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LoginWithoutCsrfHeaderIsForbiddenAndWithItIsNot()
    {
        var csrf = await AuthClient.PrimeCsrf(_http);
        const string body = """{"email":"nobody@retrofit.test","password":"x"}""";

        var withoutHeader = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, null, body));
        var withHeader = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header, body));

        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);
        Assert.True(AuthClient.IsProblemJson(withoutHeader));
        Assert.Contains($"\"type\":\"{Problems}auth/forbidden\"", await withoutHeader.Content.ReadAsStringAsync());
        Assert.NotEqual(HttpStatusCode.Forbidden, withHeader.StatusCode);
    }

    [Fact]
    public async Task ForbiddenCsrfRefusalIsLogged()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);

        await client.PostAsync("/api/auth/logout", null);

        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Message.StartsWith("Request refused: POST /api/auth/logout -> 403 "));
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.EndsWith($"{Problems}auth/forbidden principal=none", line.Message);
    }

    [Fact]
    public async Task AnonymousSessionIsUnauthenticatedAndPrimesReadableCsrfCookie()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);

        var response = await client.GetAsync("/api/auth/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(AuthClient.IsProblemJson(response));
        Assert.Equal("UTF-8", response.Content.Headers.ContentType?.CharSet, ignoreCase: true);
        var line = Assert.Single(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Message.StartsWith("Request refused: GET /api/auth/session -> 401 "));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.EndsWith($"{Problems}auth/unauthenticated principal=none", line.Message);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains($"\"type\":\"{Problems}auth/unauthenticated\"", body);
        Assert.Contains("\"status\":401", body);
        Assert.Contains("\"errors\":[]", body);
        Assert.False(string.IsNullOrWhiteSpace(AuthClient.TryCookieValue(response, "XSRF-TOKEN")));
        var xsrf = AuthClient.SetCookie(response, "XSRF-TOKEN");
        Assert.DoesNotContain("HttpOnly", xsrf, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Lax", xsrf);
    }

    [Fact]
    public async Task LoginRotatesTheCsrfTokenAndLogoutClearsIt()
    {
        var user = await _users.Create(Role.USER);
        var csrf = await AuthClient.PrimeCsrf(_http);

        var login = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header,
            Json(new { email = user.Email, password = user.Password })));

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var rotated = AuthClient.TryCookieValue(login, "XSRF-TOKEN");
        Assert.False(string.IsNullOrWhiteSpace(rotated));
        Assert.NotEqual(csrf.Header, rotated);

        var logout = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/logout",
            $"XSRF-TOKEN={rotated}; SESSION={AuthClient.CookieValue(login, "SESSION")}", rotated));

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal("", AuthClient.TryCookieValue(logout, "XSRF-TOKEN"));
        Assert.Contains("Expires=Thu, 01 Jan 1970", AuthClient.SetCookie(logout, "XSRF-TOKEN"));
    }

    [Fact]
    public async Task LoginReplacesAnExistingSession()
    {
        var user = await _users.Create(Role.USER);
        var first = await factory.LoginAs(user);
        var csrf = await AuthClient.PrimeCsrf(_http);

        var second = await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", $"{csrf.Cookie}; SESSION={first}", csrf.Header,
            Json(new { email = user.Email, password = user.Password })));
        var secondSession = AuthClient.TryCookieValue(second, "SESSION");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(secondSession));
        Assert.NotEqual(first, secondSession);
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatus(first));
        Assert.Equal(HttpStatusCode.OK, await SessionStatus(secondSession!));
    }

    [Fact]
    public async Task LogoutEndsTheSessionAndIsIdempotent()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        Assert.Equal(HttpStatusCode.NoContent, await Logout(session));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatus(session));
        Assert.Equal(HttpStatusCode.NoContent, await Logout(session));
        Assert.Equal(HttpStatusCode.NoContent, await Logout(null));
    }

    [Fact]
    public async Task DisablingTheUserEndsAccessOnTheNextSessionCall()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);
        Assert.Equal(HttpStatusCode.OK, await SessionStatus(session));

        await _users.Disable(user.Id);

        var response = await AuthClient.Get(_http, "/api/auth/session", session);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains($"\"type\":\"{Problems}auth/unauthenticated\"", await response.Content.ReadAsStringAsync());
    }

    /// `/%61pi` is `/api` with one letter percent-encoded: ASP.NET Core routes on the decoded path, so the enabled
    /// check must too.
    [Fact]
    public async Task ADisabledUsersLiveSessionIsRefusedOnEveryApiCall()
    {
        var user = await _users.Create(Role.USER);
        var sessions = new Dictionary<string, string>
        {
            ["/api/auth/language"] = await factory.LoginAs(user),
            ["/%61pi/auth/language"] = await factory.LoginAs(user),
        };

        await _users.Disable(user.Id);

        var csrf = await AuthClient.PrimeCsrf(_http);
        foreach (var (path, session) in sessions)
        {
            var response = await _http.SendAsync(AuthClient.Request(HttpMethod.Put, path, $"{csrf.Cookie}; SESSION={session}", csrf.Header,
                Json(new { language = "pl" })));

            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"PUT {path} answered {(int)response.StatusCode}");
            Assert.Contains($"\"type\":\"{Problems}auth/unauthenticated\"", await response.Content.ReadAsStringAsync());
        }

        Assert.Equal("en", await factory.Scalar<string>("SELECT language FROM app_user WHERE id = @id", new { id = user.Id }));

        await _users.Enable(user.Id);

        foreach (var (path, session) in sessions)
        {
            Assert.True(await SessionStatus(session) == HttpStatusCode.Unauthorized, $"session accepted on {path}");
        }
    }

    [Fact]
    public async Task ADisabledUsersSessionStillReadsThePublicMeta()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        await _users.Disable(user.Id);

        var response = await AuthClient.Get(_http, "/api/meta", session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AUserLookupFailureOnASignedInCallIsAnInternalError()
    {
        using var host = LoggingHost();
        using var client = host.CreateClient(AuthClient.NoCookieJar);
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        HttpResponseMessage response;
        await Execute("ALTER TABLE app_user RENAME TO app_user_unavailable");
        try
        {
            response = await AuthClient.Get(client, "/api/auth/session", session);
        }
        finally
        {
            await Execute("ALTER TABLE app_user_unavailable RENAME TO app_user");
        }

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(AuthClient.IsProblemJson(response));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains($"\"type\":\"{Problems}internal\"", body);
        Assert.Contains("\"errors\":[]", body);
        Assert.Contains(host.Services.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error && record.Message == "Signed-in user could not be checked");
    }

    private static string Json(object body) => JsonSerializer.Serialize(body);

    private static async Task<HttpResponseMessage> PostLogin(HttpClient client, string json)
    {
        var csrf = await AuthClient.PrimeCsrf(client);
        return await client.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/login", csrf.Cookie, csrf.Header, json));
    }

    private async Task<HttpStatusCode> SessionStatus(string session) =>
        (await AuthClient.Get(_http, "/api/auth/session", session)).StatusCode;

    private async Task<HttpStatusCode> Logout(string? session)
    {
        var csrf = await AuthClient.PrimeCsrf(_http);
        var cookies = session is null ? csrf.Cookie : $"{csrf.Cookie}; SESSION={session}";
        return (await _http.SendAsync(AuthClient.Request(HttpMethod.Post, "/api/auth/logout", cookies, csrf.Header))).StatusCode;
    }

    private WebApplicationFactory<Program> LoggingHost() =>
        factory.Host.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));

    private static List<string> Messages(WebApplicationFactory<Program> host) =>
        host.Services.GetFakeLogCollector().GetSnapshot().Select(record => record.Message).ToList();

    private async Task Execute(string sql)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(sql);
    }
}
