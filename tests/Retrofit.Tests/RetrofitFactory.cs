using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dapper;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Retrofit.Tests;

[CollectionDefinition("retrofit")]
public class RetrofitCollection : ICollectionFixture<RetrofitFactory>;

/// One postgres:18 container with the schema applied by the Liquibase image (context `schema`), shared by every test class.
/// xUnit needs public test and fixture types while `Program` is internal, so the host factory is an internal member.
public sealed class RetrofitFactory : IAsyncLifetime
{
    private const string Database = "retrofit";
    private const string Username = "retrofit";
    private const string Password = "retrofit";

    private static readonly string RepoRoot = FindRepoRoot();

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly PostgreSqlContainer _postgres;

    public RetrofitFactory()
    {
        _postgres = new PostgreSqlBuilder("postgres:18")
            .WithDatabase(Database)
            .WithUsername(Username)
            .WithPassword(Password)
            .WithNetwork(_network)
            .WithNetworkAliases("db")
            .Build();
    }

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    internal WebApplicationFactory<Program> Host { get; private set; } = null!;

    public HttpClient CreateClient() => Host.CreateClient();

    /// A client that keeps no cookies and answers every status as a response: the tests send the `Cookie` and
    /// `X-XSRF-TOKEN` headers by hand, as the SPA does.
    public HttpClient Http() => Host.CreateClient(AuthClient.NoCookieJar);

    /// Fetches a CSRF token the way the SPA does: any response, the anonymous session 401 included, sets it.
    public async Task<CsrfPair> PrimeCsrf()
    {
        using var client = Http();
        return await AuthClient.PrimeCsrf(client);
    }

    /// Signs in through the real endpoint and returns the `SESSION` cookie value.
    public async Task<string> Login(string email, string password)
    {
        using var client = Http();
        var response = await AuthClient.Login(client, email, password);
        var session = AuthClient.TryCookieValue(response, "SESSION");
        if (!response.IsSuccessStatusCode || session is null)
        {
            throw new InvalidOperationException($"Login of {email} failed with {(int)response.StatusCode}.");
        }

        return session;
    }

    /// The single value a query against the test database returns, for assertions on what the server stored.
    public async Task<T> Scalar<T>(string sql, object? parameters = null)
    {
        await using var connection = await DataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<T>(sql, parameters);
    }

    internal Task<string> LoginAs(TestUser user) => Login(user.Email, user.Password);

    public async Task InitializeAsync()
    {
        await _network.CreateAsync();
        await _postgres.StartAsync();
        await ApplySchemaAsync();
        DataSource = NpgsqlDataSource.Create(_postgres.GetConnectionString());
        Host = new RetrofitHost(_postgres.GetConnectionString());
    }

    private async Task ApplySchemaAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithName("retrofit-liquibase:5.0.4")
            .WithDockerfileDirectory(Path.Combine(RepoRoot, "docker", "liquibase"))
            .WithDockerfile("Dockerfile")
            .WithDeleteIfExists(false)
            .Build();
        await image.CreateAsync();

        // The same arguments as `scripts/migrate-db update` with context `schema`.
        await using var liquibase = new ContainerBuilder(image)
            .WithNetwork(_network)
            .WithBindMount(Path.Combine(RepoRoot, "src", "main", "resources"), "/liquibase/changelog-root", AccessMode.ReadOnly)
            .WithCommand(
                "--search-path=/liquibase/changelog-root",
                "--changelog-file=db/changelog/db.changelog-master.yaml",
                $"--url=jdbc:postgresql://db:5432/{Database}",
                $"--username={Username}",
                $"--password={Password}",
                "update",
                "--context-filter=schema")
            .Build();
        await liquibase.StartAsync();

        // The container state a Testcontainers handle reports is not refreshed after exit, so ask the docker CLI.
        using var wait = Process.Start(new ProcessStartInfo("docker", ["wait", liquibase.Id])
        {
            RedirectStandardOutput = true,
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var exitCode = int.Parse((await wait.StandardOutput.ReadToEndAsync(timeout.Token)).Trim());
        if (exitCode != 0)
        {
            var (stdout, stderr) = await liquibase.GetLogsAsync();
            throw new InvalidOperationException($"Liquibase exited with {exitCode}.\n{stdout}\n{stderr}");
        }
    }

    private sealed class RetrofitHost(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Default", connectionString);
            // The fixture shell, whatever a local SPA build left in src/Retrofit/wwwroot: in Development the static web
            // assets manifest of that build is layered over the configured web root, so replace the provider itself.
            var webRoot = Path.Combine(AppContext.BaseDirectory, "Static");
            builder.UseWebRoot(webRoot);
            builder.ConfigureServices((context, _) => context.HostingEnvironment.WebRootFileProvider = new PhysicalFileProvider(webRoot));
        }
    }

    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await DataSource.DisposeAsync();
        await _postgres.DisposeAsync();
        await _network.DisposeAsync();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Retrofit.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Retrofit.slnx not found above the test binaries.");
    }
}

/// A CSRF token as the SPA sends it: `Cookie` for the Cookie header, `Header` for X-XSRF-TOKEN.
public sealed record CsrfPair(string Cookie, string Header);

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
        var cookie = $"XSRF-TOKEN={token}" + (session is null ? "" : $"; SESSION={session}");
        return client.SendAsync(Request(HttpMethod.Post, "/api/auth/login", cookie, token, JsonSerializer.Serialize(new { email, password })));
    }

    /// A request carrying the `Cookie` and `X-XSRF-TOKEN` headers and a JSON body only when given.
    public static HttpRequestMessage Request(HttpMethod method, string uri, string? cookie = null, string? csrfHeader = null, string? json = null)
    {
        var request = new HttpRequestMessage(method, uri);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (csrfHeader is not null)
        {
            request.Headers.Add("X-XSRF-TOKEN", csrfHeader);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    /// Any response sets a CSRF cookie when the request carries none, the anonymous session 401 included.
    public static async Task<CsrfPair> PrimeCsrf(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/session");
        var token = TryCookieValue(response, "XSRF-TOKEN")
            ?? throw new InvalidOperationException("GET /api/auth/session set no XSRF-TOKEN cookie");
        return new CsrfPair("XSRF-TOKEN=" + token, token);
    }

    public static Task<HttpResponseMessage> Get(HttpClient client, string uri, string? session = null) =>
        client.SendAsync(Request(HttpMethod.Get, uri, session is null ? null : $"SESSION={session}"));

    /// The value of cookie `name` set by the response, or null when it sets none.
    public static string? TryCookieValue(HttpResponseMessage response, string name) =>
        TrySetCookie(response, name)?.Split(';')[0][(name.Length + 1)..];

    public static string CookieValue(HttpResponseMessage response, string name) =>
        SetCookie(response, name).Split(';')[0][(name.Length + 1)..];

    public static string? TrySetCookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.FirstOrDefault(cookie => cookie.StartsWith(name + "=", StringComparison.Ordinal))
            : null;

    public static string SetCookie(HttpResponseMessage response, string name) =>
        TrySetCookie(response, name) ?? throw new InvalidOperationException($"No Set-Cookie for {name}");

    public static bool IsProblemJson(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType == "application/problem+json";

    /// A response header as written on the wire: the typed header collections parse and reorder `Cache-Control`.
    public static string Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? values.ToString() : "";

    public static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    /// A JSON value as plain objects (dictionaries, lists, strings, numbers, booleans) that compare by content.
    public static object? Plain(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(property => property.Name, property => Plain(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var number) ? (object)number : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
