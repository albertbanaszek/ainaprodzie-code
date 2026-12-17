using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dapper;

namespace Retrofit.Tests;

/// A fact that is skipped, with the reason, when no `bash` is available to run `scripts/reset-demo-data`.
public sealed class BashFactAttribute : FactAttribute
{
    public BashFactAttribute()
    {
        if (ResetDemoDataScriptTests.FindBash() is null)
        {
            Skip = "bash is not available: on Windows the script runs through Git Bash (C:\\Program Files\\Git\\bin\\bash.exe), elsewhere through bash on PATH.";
        }
    }
}

/// `scripts/reset-demo-data` against a database Liquibase seeded under the `dev` context, after the real API changed it.
/// The class fixture gives this suite a container of its own: the shared test database carries no demo data, and a reset
/// restarts the ticket numbers, which would collide with the tickets other suites keep there.
[Collection("demo-data")]
public sealed class ResetDemoDataScriptTests(DemoDataFactory factory) : IClassFixture<DemoDataFactory>
{
    [BashFact]
    public async Task ResetRestoresTheSeedAfterTheApiChangedItAndTheNextTicketIsRet1051()
    {
        var initial = await Snapshot();
        Assert.Equal("1001-1050", initial["tickets"]);
        var customer = await factory.Login("user@example.com", "password");
        var support = await factory.Login("support@example.com", "password");

        var created = await Send(HttpMethod.Post, customer, "/api/tickets", new { title = "Added by a participant" }, Key("create-key"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var comment = await Send(HttpMethod.Post, support, "/api/tickets/RET-1001/comments", new { body = "Added later" }, Key("comment-key"));
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        var link = await Send(HttpMethod.Put, support, "/api/tickets/RET-1051/links/RET-1001", new { type = "RELATED" });
        Assert.True(link.IsSuccessStatusCode);
        await Execute("UPDATE app_user SET language = 'pl', enabled = false WHERE email = 'user@example.com'");
        await Execute("UPDATE app_user SET display_name = 'Renamed' WHERE email = 'support@example.com'");
        Assert.NotEqual(initial, await Snapshot());

        var output = await Reset();

        Assert.Contains("RET-1001", output);
        Assert.Contains("RET-1050", output);
        Assert.Equal(initial, await Snapshot());
        Assert.Equal(0, await Scalar<long>("SELECT count(*) FROM idempotency_key"));
        var next = await Send(HttpMethod.Post, await factory.Login("user@example.com", "password"), "/api/tickets", new { title = "After the reset" });
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        Assert.Equal("RET-1051", await Reference(next));
    }

    [BashFact]
    public async Task AccountsAddedToADemoTeamOrOrganizationKeepItThroughTheResetAndSessionsSurvive()
    {
        await Reset();
        await AddAccountLike("support@example.com", "jane.doe@example.com", "SUPPORT");
        await AddAccountLike("user@example.com", "john.roe@example.com", "USER");
        var initial = await Snapshot();
        var customer = await factory.Login("john.roe@example.com", "password");
        var support = await factory.Login("support@example.com", "password");
        var raised = await Send(HttpMethod.Post, customer, "/api/tickets", new { title = "Raised by an added customer" }, Key("added-key"));
        Assert.Equal(HttpStatusCode.Created, raised.StatusCode);
        var answered = await Send(
            HttpMethod.Post,
            await factory.Login("jane.doe@example.com", "password"),
            $"/api/tickets/{await Reference(raised)}/comments",
            new { body = "Answered by added support staff" });
        Assert.Equal(HttpStatusCode.Created, answered.StatusCode);

        await Reset();

        Assert.Equal(initial, await Snapshot());
        Assert.Equal(await Affiliation("support@example.com"), await Affiliation("jane.doe@example.com"));
        Assert.Equal(await Affiliation("user@example.com"), await Affiliation("john.roe@example.com"));
        foreach (var session in new[] { customer, support })
        {
            using var client = factory.Http();
            var stillSignedIn = await AuthClient.Get(client, "/api/auth/session", session);
            Assert.True(stillSignedIn.StatusCode == HttpStatusCode.OK, $"session {(session == customer ? "customer" : "support")}: {stillSignedIn.StatusCode}");
        }
    }

    [BashFact]
    public async Task ResetRefusesWhileTicketsOutsideTheDemoOrganizationsExist()
    {
        var organization = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var ticket = Guid.NewGuid();
        await Execute(
            "INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at) VALUES (@id, 'Added organization', 60, now(), now())",
            new { id = organization });
        await Execute(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, language, created_at, updated_at)
            VALUES (@id, 'added@added.example', 'Added Customer', '{noop}x', ARRAY['USER']::text[], @organization, 'en', now(), now())
            """,
            new { id = customer, organization });
        await Execute(
            """
            INSERT INTO ticket (id, title, description, organization_id, author_id, created_at, updated_at)
            VALUES (@id, 'Outside the demo', '', @organization, @author, now(), now())
            """,
            new { id = ticket, organization, author = customer });
        var before = await Snapshot();
        try
        {
            var refused = await Run();

            Assert.NotEqual(0, refused.ExitCode);
            Assert.Contains("outside the demo organizations", refused.Output);
            Assert.Equal(before, await Snapshot());
        }
        finally
        {
            await Execute("DELETE FROM ticket WHERE id = @id", new { id = ticket });
            await Execute("DELETE FROM app_user WHERE id = @id", new { id = customer });
            await Execute("DELETE FROM organization WHERE id = @id", new { id = organization });
            // The insert took a ticket number; the reset restarts them for the other tests.
            await Reset();
        }
    }

    /// Git Bash on Windows (the script cannot be launched directly there), `bash` on PATH elsewhere; null when neither exists.
    internal static string? FindBash()
    {
        if (OperatingSystem.IsWindows())
        {
            const string gitBash = @"C:\Program Files\Git\bin\bash.exe";
            return File.Exists(gitBash) ? gitBash : null;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        return path.Split(Path.PathSeparator).Select(directory => Path.Combine(directory, "bash")).FirstOrDefault(File.Exists);
    }

    /// Row counts and identity of the demo data, without the timestamps the seed derives from `now()`.
    private async Task<Dictionary<string, string>> Snapshot()
    {
        var result = new Dictionary<string, string>
        {
            ["tickets"] = await Scalar<string>("SELECT min(number) || '-' || max(number) FROM ticket"),
        };
        foreach (var table in new[] { "organization", "team", "app_user", "ticket", "ticket_comment", "ticket_link", "ticket_audit_entry" })
        {
            result[table] = (await Scalar<long>($"SELECT count(*) FROM {table}")).ToString();
        }

        result["accounts"] = await Scalar<string>("SELECT string_agg(email || display_name || language || enabled, ',' ORDER BY email) FROM app_user");
        result["states"] = await Scalar<string>("SELECT string_agg(number || status || version, ',' ORDER BY number) FROM ticket");
        return result;
    }

    /// Inserts an account in the demo team or organization of `template`, as README's "Creating a user" does.
    private Task AddAccountLike(string template, string email, string role) => Execute(
        """
        INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, team_id, language, created_at, updated_at)
        SELECT gen_random_uuid(), @email, @email, password_hash, ARRAY[@role]::text[], organization_id, team_id, 'en', now(), now()
        FROM app_user WHERE email = @template
        """,
        new { email, role, template });

    /// The team of a support account or the organization of a customer.
    private Task<Guid> Affiliation(string email) =>
        Scalar<Guid>("SELECT coalesce(team_id, organization_id) FROM app_user WHERE email = @email", new { email });

    private async Task<T> Scalar<T>(string sql, object? parameters = null)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<T>(sql, parameters);
    }

    private async Task Execute(string sql, object? parameters = null)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(sql, parameters);
    }

    private async Task<string> Reset()
    {
        var result = await Run();
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output;
    }

    /// Runs the script against this suite's container instead of the compose one.
    private async Task<ScriptResult> Run()
    {
        var start = new ProcessStartInfo(FindBash()!)
        {
            WorkingDirectory = DemoDataFactory.FindRepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("scripts/reset-demo-data");
        start.Environment["RESET_DEMO_DATA_PSQL"] = factory.PsqlCommand;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new ScriptResult(process.ExitCode, await output + await errors);
    }

    private static Guid Key(string name) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));

    /// A JSON request as the signed-in SPA sends it: the session and a freshly primed CSRF token.
    private async Task<HttpResponseMessage> Send(HttpMethod method, string session, string uri, object body, Guid? idempotencyKey = null)
    {
        var csrf = await factory.PrimeCsrf();
        var request = AuthClient.Request(method, uri, $"{csrf.Cookie}; SESSION={session}", csrf.Header, JsonSerializer.Serialize(body));
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        }

        using var client = factory.Http();
        return await client.SendAsync(request);
    }

    private static async Task<string> Reference(HttpResponseMessage ticket) =>
        (await AuthClient.Body(ticket)).GetProperty("summary").GetProperty("reference").GetString()!;

    private sealed record ScriptResult(int ExitCode, string Output);
}
