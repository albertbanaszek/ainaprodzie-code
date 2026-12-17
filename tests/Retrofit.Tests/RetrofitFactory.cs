using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
            builder.UseWebRoot(Path.Combine(RepoRoot, "src", "test", "resources", "static"));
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
