using System.Text.Json.Nodes;

namespace Retrofit.Tests;

/// The generated document is compared with the committed `docs/api/openapi.json`, the contract the SPA types come from.
[Collection("retrofit")]
public class ContractTests(RetrofitFactory factory)
{
    private static readonly string CommittedPath = Path.Combine(FindRepoRoot(), "docs", "api", "openapi.json");

    [Fact]
    public async Task TheMetaPathEqualsTheCommittedContract()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        AssertEqual(committed["paths"]!["/api/meta"], generated["paths"]!["/api/meta"]);
        AssertEqual(committed["components"]!["schemas"]!["MetaResponse"], generated["components"]!["schemas"]!["MetaResponse"]);
    }

    [Fact]
    public async Task TheAuthPathsEqualTheCommittedContract()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        foreach (var path in new[] { "/api/auth/login", "/api/auth/logout", "/api/auth/session", "/api/auth/language" })
        {
            AssertEqual(committed["paths"]![path], generated["paths"]![path]);
        }

        foreach (var schema in new[] { "LoginRequest", "LanguageRequest", "SessionUser" })
        {
            AssertEqual(committed["components"]!["schemas"]![schema], generated["components"]!["schemas"]![schema]);
        }

        Assert.Contains(generated["tags"]!.AsArray(), tag => tag!["name"]!.GetValue<string>() == "auth");
        AssertEqual(
            committed["tags"]!.AsArray().Single(tag => tag!["name"]!.GetValue<string>() == "auth"),
            generated["tags"]!.AsArray().Single(tag => tag!["name"]!.GetValue<string>() == "auth"));
    }

    [Fact]
    public async Task TheOrganizationPathsEqualTheCommittedContract()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        foreach (var path in new[] { "/api/organizations", "/api/organizations/{id}" })
        {
            AssertEqual(committed["paths"]![path], generated["paths"]![path]);
        }

        AssertEqual(committed["components"]!["schemas"]!["Organization"], generated["components"]!["schemas"]!["Organization"]);
        AssertEqual(Tag(committed, "organizations"), Tag(generated, "organizations"));
    }

    [Fact]
    public async Task TheTeamPathsEqualTheCommittedContract()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        AssertEqual(committed["paths"]!["/api/teams"], generated["paths"]!["/api/teams"]);
        foreach (var schema in new[] { "Team", "TeamMember" })
        {
            AssertEqual(committed["components"]!["schemas"]![schema], generated["components"]!["schemas"]![schema]);
        }

        AssertEqual(Tag(committed, "teams"), Tag(generated, "teams"));
    }

    [Fact]
    public async Task TheTicketReadPathsEqualTheCommittedContract()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        foreach (var path in new[] { "/api/tickets", "/api/tickets/counts", "/api/tickets/customer-counts", "/api/tickets/{reference}" })
        {
            AssertEqual(committed["paths"]![path]!["get"], WithExplicitRequired(generated["paths"]![path]!["get"]!));
        }

        foreach (var schema in new[]
        {
            "NamedRef", "ResponseSla", "TicketSummary", "TicketPage", "TicketComment", "TicketAuditEntry", "TicketLink",
            "TicketDetails", "TicketCounts", "CustomerTicketCounts",
        })
        {
            AssertEqual(SortedTypes(committed["components"]!["schemas"]![schema]!), SortedTypes(generated["components"]!["schemas"]![schema]!));
        }

        AssertEqual(Tag(committed, "tickets"), Tag(generated, "tickets"));
    }

    /// Microsoft.OpenApi lists `null` first in a nullable `type` array, springdoc last; the export writer of phase 5
    /// orders them as committed, so here the order of a type array is left out of the comparison.
    private static JsonNode SortedTypes(JsonNode schema)
    {
        var copy = schema.DeepClone();
        var pending = new Stack<JsonNode>([copy]);
        while (pending.TryPop(out var node))
        {
            if (node is JsonObject obj)
            {
                if (obj["type"] is JsonArray types)
                {
                    var sorted = types.Select(type => type!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
                    obj["type"] = new JsonArray([.. sorted.Select(type => (JsonNode)JsonValue.Create(type)!)]);
                }

                foreach (var (_, child) in obj)
                {
                    if (child is not null) pending.Push(child);
                }
            }
            else if (node is JsonArray array)
            {
                foreach (var child in array)
                {
                    if (child is not null) pending.Push(child);
                }
            }
        }

        return copy;
    }

    /// The generator leaves out `required: false`, the default of a query parameter, which springdoc wrote out; the two
    /// documents say the same.
    private static JsonNode WithExplicitRequired(JsonNode operation)
    {
        foreach (var parameter in operation["parameters"]?.AsArray() ?? [])
        {
            parameter!["required"] ??= false;
        }

        return operation;
    }

    private static JsonNode Tag(JsonNode document, string name) =>
        document["tags"]!.AsArray().Single(tag => tag!["name"]!.GetValue<string>() == name)!;

    [Fact]
    public async Task InfoMatchesAndServersAreAbsent()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        // Microsoft.OpenApi writes 3.1.1 for OpenApi3_1; the committed file says 3.1.0 and phase 5 writes the file itself.
        Assert.StartsWith("3.1.", generated["openapi"]!.GetValue<string>());
        AssertEqual(committed["info"], generated["info"]);
        Assert.Null(generated["servers"]);
        Assert.Null(committed["servers"]);
    }

    [Fact]
    public async Task TheProblemDetailSchemaEqualsTheCommittedOne()
    {
        var generated = await GeneratedAsync();
        var committed = Committed();

        AssertEqual(committed["components"]!["schemas"]!["ProblemDetail"], generated["components"]!["schemas"]!["ProblemDetail"]);
    }

    private async Task<JsonNode> GeneratedAsync()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static JsonNode Committed() => JsonNode.Parse(File.ReadAllText(CommittedPath))!;

    private static void AssertEqual(JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual),
            $"expected:\n{expected?.ToJsonString()}\nactual:\n{actual?.ToJsonString()}");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "api", "openapi.json")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
