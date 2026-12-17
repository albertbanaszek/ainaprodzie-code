using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Retrofit.Tests.Auth;

[Collection("retrofit")]
public class CsrfTests(RetrofitFactory factory)
{
    private const string Token = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private static readonly WebApplicationFactoryClientOptions NoCookieJar = new() { HandleCookies = false };

    [Fact]
    public async Task TheCookieIsSetOnlyWhenMissing()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        var without = await client.GetAsync("/api/meta");
        var withCookie = await Send(client, HttpMethod.Get, "/api/meta", cookie: Token);

        var line = Assert.Single(without.Headers.GetValues("Set-Cookie"));
        Assert.Matches("^XSRF-TOKEN=[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}; Path=/; SameSite=Lax$", line);
        Assert.False(withCookie.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task APostWithoutTheHeaderIsForbidden()
    {
        using var host = factory.Host.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging())));
        using var client = host.CreateClient(NoCookieJar);

        var noHeader = await Send(client, HttpMethod.Post, "/api/auth/login", cookie: Token);
        var noCookie = await Send(client, HttpMethod.Post, "/api/auth/login", header: Token);

        foreach (var response in new[] { noHeader, noCookie })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("https://retrofit.app/problems/auth/forbidden", body.RootElement.GetProperty("type").GetString());
            Assert.Equal("You do not have permission to perform this action.", body.RootElement.GetProperty("detail").GetString());
        }

        var refusal = host.Services.GetFakeLogCollector().GetSnapshot()
            .Where(record => record.Message.StartsWith("Request refused: POST /api/auth/login -> 403 "))
            .ToList();
        Assert.Equal(2, refusal.Count);
        Assert.All(refusal, record => Assert.Equal(LogLevel.Warning, record.Level));
        Assert.EndsWith("https://retrofit.app/problems/auth/forbidden principal=none", refusal[0].Message);
    }

    [Fact]
    public async Task TheHeaderIsComparedRaw()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var header in new[] { Token.ToUpperInvariant(), Token.Replace("-", "%2D"), Token + " ", "\"" + Token + "\"" })
        {
            var response = await Send(client, HttpMethod.Post, "/api/auth/login", cookie: Token, header: header);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        var exact = await Send(client, HttpMethod.Post, "/api/auth/login", cookie: Token, header: Token);
        Assert.NotEqual(HttpStatusCode.Forbidden, exact.StatusCode);
    }

    [Fact]
    public async Task SafeMethodsNeedNoHeader()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Get, "/api/meta"),
                     (HttpMethod.Head, "/actuator/health"),
                     (HttpMethod.Options, "/actuator/health"),
                 })
        {
            var response = await Send(client, method, path, cookie: Token);
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task EveryUnsafeMethodNeedsTheHeader()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);

        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            var response = await Send(client, method, "/api/auth/login", cookie: Token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task TheTokenIsRotatedOnLogin()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);
        var user = await AuthClient.CreateUser(factory.DataSource);

        var login = await AuthClient.Login(client, user.Email, user.Password);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var line = AuthClient.SetCookie(login, "XSRF-TOKEN");
        Assert.Matches("^XSRF-TOKEN=[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}; Path=/; SameSite=Lax$", line);
        Assert.NotEqual(Token, AuthClient.CookieValue(login, "XSRF-TOKEN"));
        Assert.Single(login.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("XSRF-TOKEN="));
    }

    [Fact]
    public async Task TheTokenIsClearedOnLogout()
    {
        using var client = factory.Host.CreateClient(NoCookieJar);
        var user = await AuthClient.CreateUser(factory.DataSource);
        var login = await AuthClient.Login(client, user.Email, user.Password);
        var rotated = AuthClient.CookieValue(login, "XSRF-TOKEN");
        var session = AuthClient.CookieValue(login, "SESSION");

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Cookie", $"XSRF-TOKEN={rotated}; SESSION={session}");
        request.Headers.Add("X-XSRF-TOKEN", rotated);
        var logout = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal("XSRF-TOKEN=; Expires=Thu, 01 Jan 1970 00:00:10 GMT; Path=/; SameSite=Lax", AuthClient.SetCookie(logout, "XSRF-TOKEN"));
        Assert.Equal("SESSION=; Max-Age=0; Expires=Thu, 1 Jan 1970 00:00:00 GMT; Path=/; Secure; HttpOnly; SameSite=Lax",
            AuthClient.SetCookie(logout, "SESSION"));
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string? cookie = null, string? header = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"XSRF-TOKEN={cookie}");
        }

        if (header is not null)
        {
            request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", header);
        }

        if (method != HttpMethod.Get && method != HttpMethod.Head && method != HttpMethod.Options)
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }
}
