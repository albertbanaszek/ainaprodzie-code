using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Retrofit.Platform;

/// Bends the .NET 10 document into the shape of the committed `docs/api/openapi.json`.
internal static class OpenApi
{
    public static void Add(IServiceCollection services) =>
        services.AddOpenApi("v1", options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer(TransformDocument);
            options.AddSchemaTransformer(TransformSchema);
            options.AddOperationTransformer(TransformOperation);
        });

    private static Task TransformDocument(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Servers = null;
        document.Info = new OpenApiInfo { Title = "OpenAPI definition", Version = "v0" };
        document.Tags = new HashSet<OpenApiTag>
        {
            new()
            {
                Name = "auth",
                Description = "Session-cookie authentication. Errors are RFC 9457 problem+json with stable type slugs under https://retrofit.app/problems/.",
            },
            new() { Name = "organizations", Description = "Customer organizations. Support sees all of them, a customer only their own." },
            new() { Name = "teams", Description = "Support teams, visible to support staff only." },
            new() { Name = "meta", Description = "Public metadata about the retrofit service (no authentication)." },
        };
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas["ProblemDetail"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["instance"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" },
                ["properties"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    AdditionalProperties = new OpenApiSchema(),
                },
            },
        };
        DescribeMetaResponse(document);
        DescribeAuthSchemas(document);
        DescribeOrganizationSchemas(document);
        return Task.CompletedTask;
    }

    /// The descriptions and examples of the Java `@Schema` annotations; the document is complete by now, so the property types are set.
    private static void DescribeMetaResponse(OpenApiDocument document)
    {
        if (document.Components!.Schemas!["MetaResponse"] is not OpenApiSchema meta) return;
        meta.Properties!["service"] = Text(
            "Always retrofit: lets a client tell this service from a captive portal or proxy page answering the same path.",
            "retrofit");
        meta.Properties["apiVersion"] = Text("Version of this server build (the Maven project version).", "0.0.1-SNAPSHOT");
    }

    /// The auth records as the Java `@Schema` annotations described them. The generator marks a `string?` property nullable
    /// and every constructor parameter required, and lists an enum under a name of its own: written out here instead,
    /// the document is what the contract says whatever the generator does.
    private static void DescribeAuthSchemas(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas!;
        schemas["LoginRequest"] = Object(("email", Plain(JsonSchemaType.String)), ("password", Plain(JsonSchemaType.String)));
        schemas["LanguageRequest"] = Object(["language"], ("language", Text("en or pl")));
        schemas["SessionUser"] = Object(
            ["displayName", "email", "id", "language", "roles"],
            ("displayName", Plain(JsonSchemaType.String)),
            ("email", Plain(JsonSchemaType.String)),
            ("id", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }),
            ("language", Enum("UI language of a user.", "en", "pl")),
            ("roles", new OpenApiSchema
            {
                Type = JsonSchemaType.Array,
                Items = Enum("User role. USER is a customer, SUPPORT is support staff.", "USER", "SUPPORT"),
            }));
        schemas.Remove("Language");
        schemas.Remove("Role");
    }

    /// The organization records, written out for the same reason as the auth ones. `Team.members` refers to `TeamMember`.
    private static void DescribeOrganizationSchemas(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas!;
        schemas["Organization"] = Object(
            ["firstResponseSlaMinutes", "id", "name"],
            ("firstResponseSlaMinutes", new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" }),
            ("id", Uuid()),
            ("name", Plain(JsonSchemaType.String)));
        schemas["TeamMember"] = Object(["id", "name"], ("id", Uuid()), ("name", Plain(JsonSchemaType.String)));
        schemas["Team"] = Object(
            ["description", "id", "member", "members", "name"],
            ("description", Plain(JsonSchemaType.String)),
            ("id", Uuid()),
            ("member", new OpenApiSchema { Type = JsonSchemaType.Boolean, Description = "true when this is the signed-in user's team" }),
            ("members", new OpenApiSchema
            {
                Type = JsonSchemaType.Array,
                Description = "The team's enabled support staff, sorted by name ignoring case",
                Items = new OpenApiSchemaReference("TeamMember", document),
            }),
            ("name", Plain(JsonSchemaType.String)));
    }

    private static OpenApiSchema Uuid() => new() { Type = JsonSchemaType.String, Format = "uuid" };

    private static OpenApiSchema Plain(JsonSchemaType type) => new() { Type = type };

    private static OpenApiSchema Text(string description) => new() { Type = JsonSchemaType.String, Description = description };

    private static OpenApiSchema Enum(string description, params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Description = description,
        Enum = [.. values.Select(value => (JsonNode)JsonValue.Create(value)!)],
    };

    private static OpenApiSchema Object(params (string Name, OpenApiSchema Schema)[] properties) => Object([], properties);

    private static OpenApiSchema Object(string[] required, params (string Name, OpenApiSchema Schema)[] properties) => new()
    {
        Type = JsonSchemaType.Object,
        Properties = properties.ToDictionary(property => property.Name, property => (IOpenApiSchema)property.Schema),
        Required = required.Length == 0 ? null : new SortedSet<string>(required, StringComparer.Ordinal),
    };

    private static OpenApiSchema Text(string description, string example) => new()
    {
        Type = JsonSchemaType.String,
        Description = description,
#pragma warning disable CS0618 // the committed contract carries `example`, not `examples`
        Example = JsonValue.Create(example),
#pragma warning restore CS0618
    };

    /// Every property of a response record is required (the standard's honest schemas); later groups add component names here.
    private static Task TransformSchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken ct)
    {
        if (schema.Properties is { Count: > 0 } && context.JsonTypeInfo.Type.Name.EndsWith("Response", StringComparison.Ordinal))
        {
            schema.Required = new SortedSet<string>(schema.Properties.Keys, StringComparer.Ordinal);
        }
        return Task.CompletedTask;
    }

    private sealed record OperationDoc(string Summary, string Tag, params (string Status, string Description)[] Responses);

    private const string Unauthenticated = "Problem type slug: auth/unauthenticated";
    private const string MissingCsrf = "Problem type slug: auth/forbidden (missing CSRF token)";

    /// The summary, tag and response descriptions of the Java `@Operation` and `@ApiResponse` annotations, by operation id.
    private static readonly Dictionary<string, OperationDoc> Operations = new()
    {
        ["listOrganizations"] = new("The organizations visible to the signed-in user, sorted by name ignoring case", "organizations",
            ("200", "Support: every organization; customer: their own"),
            ("401", Unauthenticated)),
        ["getOrganization"] = new("One organization visible to the signed-in user", "organizations",
            ("200", "The organization"),
            ("400", "Problem type slug: malformed-request (id is not a UUID)"),
            ("401", Unauthenticated),
            ("404", "Problem type slug: organization/not-found (identical body for an unknown id and for another organization's id)")),
        ["listTeams"] = new("Every support team, sorted by name ignoring case, marking the signed-in user's own team and listing its enabled support staff", "teams",
            ("200", "Every support team with its members"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (caller without SUPPORT)")),
        ["meta"] = new("Metadata of the service, read before any session exists", "meta", ("200", "Service metadata")),
        ["login"] = new("Log in with email and password; establishes the session cookie", "auth",
            ("200", "Logged in; SESSION cookie set"),
            ("400", "Problem type slug: malformed-request (body is not JSON)"),
            ("401", "Problem type slug: auth/invalid-credentials (identical body for every authentication failure, blank or missing fields included)"),
            ("403", MissingCsrf)),
        ["logout"] = new("Log out; invalidates the current session (idempotent)", "auth",
            ("204", "Session invalidated (also when no session existed)"),
            ("403", MissingCsrf)),
        ["session"] = new("The signed-in user, read fresh from the database on every call", "auth",
            ("200", "Authenticated session"),
            ("401", "Problem type slug: auth/unauthenticated (no session, or the user has since been disabled or removed)")),
        ["language"] = new("Store the signed-in user's UI language", "auth",
            ("204", "Language stored"),
            ("401", Unauthenticated),
            ("403", MissingCsrf),
            ("422", "Problem type slug: validation (errors[].code field.required or language.unknown)")),
    };

    private static Task TransformOperation(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        if (operation.OperationId is not { } id || !Operations.TryGetValue(id, out var doc))
        {
            return Task.CompletedTask;
        }

        operation.Summary = doc.Summary;
        if (id == "getOrganization")
        {
            // The id is parsed by hand from a string, so the generator cannot know it is a uuid.
            operation.Parameters![0] = new OpenApiParameter
            {
                Name = "id",
                In = ParameterLocation.Path,
                Required = true,
                Schema = Uuid(),
            };
        }

        operation.Tags = new HashSet<OpenApiTagReference> { new(doc.Tag) };
        operation.Responses ??= new OpenApiResponses();
        foreach (var (status, description) in doc.Responses)
        {
            if (int.Parse(status) >= 400)
            {
                operation.Responses[status] = new OpenApiResponse
                {
                    Description = description,
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/problem+json"] = new()
                        {
                            Schema = new OpenApiSchemaReference("ProblemDetail", context.Document),
                        },
                    },
                };
            }
            else if (operation.Responses.TryGetValue(status, out var ok))
            {
                ok.Description = description;
                AnyMediaType(ok);
            }
        }

        return Task.CompletedTask;
    }

    /// springdoc lists a response body under `*/*`, as the committed contract does; .NET lists the media type the endpoint declares.
    private static void AnyMediaType(IOpenApiResponse response)
    {
        if (response.Content is not { Count: 1 } content || content.ContainsKey("*/*")) return;
        var only = content.Single();
        content.Clear();
        content["*/*"] = only.Value;
    }
}
