using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Retrofit.Ticket;

namespace Retrofit.Tests;

/// Contract export: this test IS the generator for `docs/api/openapi.json` (the committed OpenAPI contract, single source
/// of truth for the API). Frontend types are generated from the committed file via `pnpm -C frontend generate:api`, and
/// the drift check is `git diff --exit-code`.
[Collection("retrofit")]
public class OpenApiExportTests(RetrofitFactory factory)
{
    private static readonly string ContractPath = Path.Combine(FindRepoRoot(), "docs", "api", "openapi.json");

    /// Writes the contract. The assertion is a non-vacuity floor and nothing more: the committed file is the inventory.
    [Fact]
    public async Task TheExportWritesTheContractFile()
    {
        var document = await FetchAsync();

        File.WriteAllText(ContractPath, Layout.Render(document), new UTF8Encoding(false));

        var paths = document["paths"]!.AsObject();
        foreach (var path in new[]
        {
            "/api/meta", "/api/auth/login", "/api/auth/logout", "/api/auth/session", "/api/auth/language", "/api/tickets",
            "/api/tickets/{reference}", "/api/organizations", "/api/organizations/{id}", "/api/teams",
        })
        {
            Assert.True(paths.ContainsKey(path), "an export that wrote nothing must not pass silently: " + path);
        }
    }

    [Fact]
    public async Task TheDocumentHoldsEveryCommittedOperationAndComponent()
    {
        var document = await FetchAsync();

        var operations = document["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject().Select(operation => operation.Value!["operationId"]!.GetValue<string>()))
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expectedOperations =
        [
            "addComment", "close", "counts", "create", "customerCounts", "details", "language", "link", "list",
            "listOrganizations", "getOrganization", "listTeams", "login", "logout", "meta", "session", "unlink", "update",
        ];
        Assert.Equal(expectedOperations.Order(StringComparer.Ordinal), operations);

        Assert.Equal(23, document["components"]!["schemas"]!.AsObject().Count);
    }

    [Fact]
    public async Task ResponseSchemasRequireEveryFieldTheServerAlwaysSends()
    {
        var schemas = await SchemasAsync();

        Assert.Equal(["displayName", "email", "id", "language", "roles"], Required(schemas, "SessionUser").Order(StringComparer.Ordinal));
        Assert.Equal(["apiVersion", "service"], Required(schemas, "MetaResponse").Order(StringComparer.Ordinal));
        Assert.Equal(["firstResponseSlaMinutes", "id", "name"], Required(schemas, "Organization").Order(StringComparer.Ordinal));
        Assert.Equal(["description", "id", "member", "members", "name"], Required(schemas, "Team").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TicketDetailsRequireTheVersion() =>
        Assert.Contains("version", Required(await SchemasAsync(), "TicketDetails"));

    [Fact]
    public async Task TicketCommentsRequireTheirId() =>
        Assert.Contains("id", Required(await SchemasAsync(), "TicketComment"));

    [Fact]
    public async Task TeamsRequireTheirMembers() =>
        Assert.Contains("members", Required(await SchemasAsync(), "Team"));

    [Fact]
    public async Task PathsListTheTicketWriteOperations()
    {
        var paths = (await FetchAsync())["paths"]!.AsObject();

        Assert.True(paths["/api/tickets"]!.AsObject().ContainsKey("post"));
        Assert.True(paths["/api/tickets/{reference}/comments"]!.AsObject().ContainsKey("post"));
        Assert.True(paths["/api/tickets/{reference}/close"]!.AsObject().ContainsKey("post"));
        Assert.True(paths["/api/tickets/{reference}"]!.AsObject().ContainsKey("patch"));
        var links = paths["/api/tickets/{reference}/links/{linkedReference}"]!.AsObject();
        Assert.True(links.ContainsKey("put"));
        Assert.True(links.ContainsKey("delete"));
    }

    [Fact]
    public async Task LinkTicketRequestRequiresTheType() =>
        Assert.Contains("type", Required(await SchemasAsync(), "LinkTicketRequest"));

    /// `null` in the PATCH body clears these fields, so the contract has to let the client send it.
    [Fact]
    public async Task UpdateTicketRequestAcceptsNullForTheClearableFields()
    {
        var properties = (await SchemasAsync())["UpdateTicketRequest"]!["properties"]!;

        foreach (var field in new[] { "category", "teamId", "assigneeId" })
        {
            var types = properties[field]!["type"]!.AsArray().Select(type => type!.GetValue<string>());
            Assert.Contains("null", types);
        }
    }

    [Fact]
    public async Task NullableReferencesAreAnyOfTheReferenceAndNull()
    {
        var team = (await SchemasAsync())["TicketSummary"]!["properties"]!["team"]!.AsObject();

        Assert.Equal(["anyOf"], team.Select(property => property.Key));
        Assert.Equal(
            """[{"$ref":"#/components/schemas/NamedRef"},{"type":"null"}]""",
            team["anyOf"]!.ToJsonString());
    }

    /// The vocabularies are written out in `Platform/OpenApi.cs`, apart from the enums they mirror, so the contract keeps
    /// them in step only through this test.
    [Fact]
    public async Task EnumVocabulariesInTheContractMatchTheEnums()
    {
        var document = await FetchAsync();
        var summary = document["components"]!["schemas"]!["TicketSummary"]!["properties"]!;
        var listParameters = document["paths"]!["/api/tickets"]!["get"]!["parameters"]!.AsArray();

        AssertVocabulary<TicketStatus>(summary["status"], ListParameter(listParameters, "status"));
        AssertVocabulary<TicketCategory>(summary["category"], ListParameter(listParameters, "category"));
        AssertVocabulary<TicketPriority>(summary["priority"], ListParameter(listParameters, "priority"));
    }

    private static JsonNode? ListParameter(JsonArray parameters, string name) =>
        parameters.Single(parameter => parameter!["name"]!.GetValue<string>() == name)!["schema"]!["items"];

    private static void AssertVocabulary<TEnum>(params JsonNode?[] schemas)
        where TEnum : struct, Enum
    {
        foreach (var schema in schemas)
        {
            Assert.Equal(Enum.GetNames<TEnum>(), schema!["enum"]!.AsArray().Select(value => value!.GetValue<string>()));
        }
    }

    /// The document is the committed contract: the layout writer reproduces it, so the fields the .NET generator words
    /// differently are pinned here and not left to the byte comparison of `git diff` alone.
    [Fact]
    public async Task TheWriterSpellsTheContractAsCommitted()
    {
        var text = Layout.Render(await FetchAsync());

        Assert.StartsWith("{\n  \"components\" : {\n", text);
        Assert.Contains("\"openapi\" : \"3.1.0\"", text);
        Assert.Contains("\"type\" : [\n", text);
        Assert.DoesNotContain("[\n              \"null\",\n              \"string\"", text);
        Assert.EndsWith("}\n", text);
        // The committed tag order is springdoc's hash order, not alphabetical: a reader of the diff expects it unchanged.
        Assert.Equal(
            ["tickets", "auth", "teams", "meta", "organizations"],
            (await FetchAsync())["tags"]!.AsArray().Select(tag => tag!["name"]!.GetValue<string>()));
        Assert.DoesNotContain('\r', text);
    }

    private async Task<JsonObject> FetchAsync()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private async Task<JsonObject> SchemasAsync() => (await FetchAsync())["components"]!["schemas"]!.AsObject();

    private static List<string> Required(JsonObject schemas, string name) =>
        [.. schemas[name]!["required"]!.AsArray().Select(item => item!.GetValue<string>())];

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "api", "openapi.json")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    /// Jackson's pretty printer as the committed file was written: ordinal key order at every level, two-space indent,
    /// `" : "` between key and value, `[ ]` and `{ }` for empty values, LF and a trailing newline.
    private static class Layout
    {
        private static readonly JsonSerializerOptions Scalars = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static string Render(JsonNode document)
        {
            var copy = document.DeepClone();
            copy["openapi"] = "3.1.0";
            Normalise(copy);
            var text = new StringBuilder();
            Write(text, copy, 0);
            return text.Append('\n').ToString();
        }

        /// The .NET document says `required` only when true on a query or header parameter, and lists `null` first in a type array.
        private static void Normalise(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj["in"]?.GetValue<string>() is "query" or "header" && obj["required"] is null)
                    {
                        obj["required"] = false;
                    }

                    if (obj["type"] is JsonArray types)
                    {
                        var ordered = types.Select(type => type!.GetValue<string>())
                            .OrderBy(type => type == "null" ? 1 : 0)
                            .ToList();
                        obj["type"] = new JsonArray([.. ordered.Select(type => (JsonNode)JsonValue.Create(type)!)]);
                    }

                    foreach (var (_, child) in obj) Normalise(child);
                    break;
                case JsonArray array:
                    foreach (var child in array) Normalise(child);
                    break;
            }
        }

        private static void Write(StringBuilder text, JsonNode? node, int depth)
        {
            var indent = new string(' ', 2 * (depth + 1));
            switch (node)
            {
                case JsonObject { Count: 0 }:
                    text.Append("{ }");
                    break;
                case JsonObject obj:
                    text.Append("{\n");
                    var first = true;
                    foreach (var (key, child) in obj.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (!first) text.Append(",\n");
                        first = false;
                        text.Append(indent).Append(JsonSerializer.Serialize(key, Scalars)).Append(" : ");
                        Write(text, child, depth + 1);
                    }

                    text.Append('\n').Append(' ', 2 * depth).Append('}');
                    break;
                case JsonArray { Count: 0 }:
                    text.Append("[ ]");
                    break;
                case JsonArray array:
                    text.Append("[\n");
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (i > 0) text.Append(",\n");
                        text.Append(indent);
                        Write(text, array[i], depth + 1);
                    }

                    text.Append('\n').Append(' ', 2 * depth).Append(']');
                    break;
                case null:
                    text.Append("null");
                    break;
                default:
                    text.Append(node.ToJsonString(Scalars));
                    break;
            }
        }
    }
}
