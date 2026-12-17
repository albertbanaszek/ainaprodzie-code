using System.Diagnostics;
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

[CollectionDefinition("demo-data")]
public class DemoDataCollection;

/// A postgres:18 container of its own whose Liquibase run uses the contexts `schema,dev`, so it holds the dev seed. The shared
/// `RetrofitFactory` database carries no demo data and a reset restarts the ticket numbers, which would collide with the
/// tickets other suites keep there; each class that needs the seed takes its own instance as a class fixture.
public sealed class DemoDataFactory : IAsyncLifetime
{
    private const string Database = "retrofit";
    private const string Username = "retrofit";
    private const string Password = "retrofit";

    private static readonly string RepoRoot = FindRepoRoot();

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly PostgreSqlContainer _postgres;

    public DemoDataFactory()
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

    /// The command that runs `psql` against this database, for `RESET_DEMO_DATA_PSQL`.
    public string PsqlCommand => $"docker exec -i {_postgres.Id} psql -U {Username} -d {Database}";

    /// A client that keeps no cookies and answers every status as a response.
    public HttpClient Http() => Host.CreateClient(AuthClient.NoCookieJar);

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

    public async Task InitializeAsync()
    {
        await _network.CreateAsync();
        await _postgres.StartAsync();
        await ApplySchemaAndSeedAsync();
        DataSource = NpgsqlDataSource.Create(_postgres.GetConnectionString());
        Host = new DemoHost(_postgres.GetConnectionString());
    }

    private async Task ApplySchemaAndSeedAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithName("retrofit-liquibase:5.0.4")
            .WithDockerfileDirectory(Path.Combine(RepoRoot, "docker", "liquibase"))
            .WithDockerfile("Dockerfile")
            .WithDeleteIfExists(false)
            .Build();
        await image.CreateAsync();

        // The same arguments as `scripts/migrate-db update` with the contexts the dev profile applies.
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
                "--context-filter=schema,dev")
            .Build();
        await liquibase.StartAsync();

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

    private sealed class DemoHost(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Default", connectionString);
            var webRoot = Path.Combine(RepoRoot, "src", "test", "resources", "static");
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

    internal static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Retrofit.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Retrofit.slnx not found above the test binaries.");
    }
}
