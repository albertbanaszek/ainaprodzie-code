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

    private static Task TransformOperation(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        if (operation.OperationId == "meta")
        {
            operation.Summary = "Metadata of the service, read before any session exists";
            operation.Tags = new HashSet<OpenApiTagReference> { new("meta") };
            if (operation.Responses?.TryGetValue("200", out var ok) == true)
            {
                ok.Description = "Service metadata";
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
