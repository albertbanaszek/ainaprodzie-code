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
