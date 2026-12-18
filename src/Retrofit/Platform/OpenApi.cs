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
            new() { Name = "tickets", Description = "Tickets the signed-in user may see: a customer those of their organization without internal notes, support staff all of them." },
            new()
            {
                Name = "auth",
                Description = "Session-cookie authentication. Errors are RFC 9457 problem+json with stable type slugs under https://retrofit.app/problems/.",
            },
            new() { Name = "teams", Description = "Support teams, visible to support staff only." },
            new() { Name = "meta", Description = "Public metadata about the retrofit service (no authentication)." },
            new() { Name = "organizations", Description = "Customer organizations. Support sees all of them, a customer only their own." },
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
        DescribeTicketSchemas(document);
        DescribeTicketRequestSchemas(document);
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

    /// The ticket read records as the Java `@Schema` annotations described them, written out for the same reason as the
    /// auth ones: the generator loses the type of every property it reaches through the JSON converters. A nullable
    /// property is `anyOf` a reference and `null`, or its type and `null`; the enums the generator lists as components
    /// of their own are written inline instead.
    private static void DescribeTicketSchemas(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas!;
        OpenApiSchemaReference NamedRef() => new("NamedRef", document);
        OpenApiSchema NullableRef() => new() { AnyOf = [NamedRef(), new OpenApiSchema { Type = JsonSchemaType.Null }] };
        OpenApiSchema NullableText() => new() { Type = JsonSchemaType.String | JsonSchemaType.Null };

        schemas["NamedRef"] = Object(["id", "name"], ("id", Uuid()), ("name", Plain(JsonSchemaType.String)));
        schemas["ResponseSla"] = Object(
            ["breached", "responseDeadline", "waitingSeconds"],
            ("breached", Plain(JsonSchemaType.Boolean)),
            ("responseDeadline", Instant()),
            ("waitingSeconds", Count("Waiting time in whole seconds")));
        schemas["TicketSummary"] = Object(
            ["assignee", "author", "category", "closedAt", "createdAt", "firstResponseAt", "organization", "priority",
                "reference", "sla", "status", "team", "title", "unansweredCustomerCommentAt", "updatedAt"],
            ("assignee", NullableRef()),
            ("author", NamedRef()),
            ("category", NullableEnum(TicketCategories)),
            ("closedAt", Instant(nullable: true)),
            ("createdAt", Instant()),
            ("firstResponseAt", Instant(nullable: true)),
            ("organization", NamedRef()),
            ("priority", Enum(null, TicketPriorities)),
            ("reference", ExampleText("RET-1042")),
            ("sla", new OpenApiSchemaReference("ResponseSla", document)),
            ("status", Enum(null, TicketStatuses)),
            ("team", NullableRef()),
            ("title", Plain(JsonSchemaType.String)),
            ("unansweredCustomerCommentAt", Instant(
                "When the unanswered customer comment was written: the latest public comment, by a customer, on a ticket in "
                + "progress after its first response, so support staff owe the next public comment; null when there is none",
                nullable: true)),
            ("updatedAt", Instant()));
        schemas["TicketPage"] = Object(
            ["items", "total"],
            ("items", Array(new OpenApiSchemaReference("TicketSummary", document))),
            ("total", Count("Tickets on all pages together")));
        schemas["TicketComment"] = Object(
            ["author", "body", "createdAt", "fromSupport", "id", "internal"],
            ("author", NamedRef()),
            ("body", Plain(JsonSchemaType.String)),
            ("createdAt", Instant()),
            ("fromSupport", Plain(JsonSchemaType.Boolean)),
            ("id", Uuid()),
            ("internal", Plain(JsonSchemaType.Boolean)));
        schemas["TicketAuditEntry"] = Object(
            ["actor", "changedAt", "field", "newValue", "oldValue"],
            ("actor", NamedRef()),
            ("changedAt", Instant()),
            ("field", Enum(null, "CREATED", "TITLE", "DESCRIPTION", "CATEGORY", "PRIORITY", "STATUS", "TEAM", "ASSIGNEE", "RESOLUTION", "LINK")),
            ("newValue", NullableText()),
            ("oldValue", NullableText()));
        schemas["TicketLink"] = Object(
            ["reference", "relation", "status", "title"],
            ("reference", Plain(JsonSchemaType.String)),
            ("relation", Enum(null, "RELATED", "POTENTIAL_DUPLICATE_OF", "HAS_POTENTIAL_DUPLICATE")),
            ("status", Enum(null, TicketStatuses)),
            ("title", Plain(JsonSchemaType.String)));
        schemas["TicketDetails"] = Object(
            ["comments", "description", "history", "links", "resolution", "summary", "version"],
            ("comments", Array(new OpenApiSchemaReference("TicketComment", document))),
            ("description", Plain(JsonSchemaType.String)),
            ("history", Array(new OpenApiSchemaReference("TicketAuditEntry", document))),
            ("links", Array(new OpenApiSchemaReference("TicketLink", document))),
            ("resolution", NullableText()),
            ("summary", new OpenApiSchemaReference("TicketSummary", document)),
            ("version", Count("Rises with every change; sent as the `ETag`")));
        schemas["TicketCounts"] = Object(
            ["all", "assignedToMe", "dueWithinHour", "myTeam", "pastDeadline", "unansweredCustomerComment", "unassigned"],
            ("all", Count("Every ticket")),
            ("assignedToMe", Count("Tickets assigned to the signed-in support member")),
            ("dueWithinHour", Count("Tickets still awaiting a first response, not closed, whose response deadline falls within the next hour")),
            ("myTeam", Count("Tickets of the signed-in support member's team")),
            ("pastDeadline", Count("Tickets still awaiting a first response, not closed, past their response deadline")),
            ("unansweredCustomerComment", Count("Tickets with an unanswered customer comment: the latest public comment, by a customer, on a ticket in progress after its first response")),
            ("unassigned", Count("Tickets neither resolved nor closed without an assignee")));
        schemas["CustomerTicketCounts"] = Object(
            ["all", "raisedByMe", "waitingForCustomer"],
            ("all", Count("Every ticket of the organization")),
            ("raisedByMe", Count("Tickets the signed-in customer raised")),
            ("waitingForCustomer", Count("The organization's tickets waiting for customer: support staff await an answer")));
        foreach (var generated in new[] { "AuditedField", "LinkRelation", "TicketCategory", "TicketPriority", "TicketStatus" })
        {
            schemas.Remove(generated);
        }
    }

    /// The ticket write bodies as the Java `@Schema` annotations described them. The command owns the vocabularies, so the
    /// enums are plain strings here; the clearable fields of the merge patch are a type and `null`.
    private static void DescribeTicketRequestSchemas(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas!;
        OpenApiSchema Described(string description, JsonSchemaType type = JsonSchemaType.String, string? format = null) =>
            new() { Type = type, Format = format, Description = description };

        schemas["CreateTicketRequest"] = Object(
            ["title"],
            ("category", Text("BUG, QUESTION or FEATURE_REQUEST")),
            ("description", Text("At most 10,000 characters, stored as sent; empty when absent")),
            ("title", Text("1 to 200 characters after trimming")));
        schemas["AddCommentRequest"] = Object(
            ["body"],
            ("body", Text("1 to 10,000 characters, not blank, stored as sent")),
            ("internal", Described("An internal note, visible to support staff only; false when absent", JsonSchemaType.Boolean)));
        schemas["CloseTicketRequest"] = Object(
            ("resolution", Text("At most 2,000 characters; replaces the stored resolution, while a blank or absent one keeps it")));
        schemas["LinkTicketRequest"] = Object(
            ["type"],
            ("type", Text("RELATED or POTENTIAL_DUPLICATE; a potential duplicate is stored from the later ticket to the earlier one, whichever ticket the request addresses")));
        schemas["UpdateTicketRequest"] = Object(
            ("assigneeId", Clearable("An enabled support member of the resulting team; null unassigns", "uuid")),
            ("category", Clearable("BUG, QUESTION or FEATURE_REQUEST; null clears it")),
            ("description", Text("At most 10,000 characters, stored as sent and may be empty; sent alone or with title, never with the other fields; null is refused")),
            ("priority", Text("LOW, NORMAL, HIGH or CRITICAL")),
            ("resolution", Text("At most 2,000 characters; sent only with a resulting status of RESOLVED, and required for moving to RESOLVED unless the ticket already has one, which it replaces; null is refused and a blank one counts as absent")),
            ("status", Text("IN_PROGRESS, WAITING_FOR_CUSTOMER or RESOLVED from an open status other than itself, IN_PROGRESS from RESOLVED; nothing returns to NEW and CLOSED only through close")),
            ("teamId", Clearable("null clears the team and the assignee; a new team without an assigneeId clears the assignee", "uuid")),
            ("title", Text("1 to 200 characters after trimming; sent alone or with description, never with the other fields; null is refused")));
    }

    private static OpenApiSchema Clearable(string description, string? format = null) => new()
    {
        Type = JsonSchemaType.String | JsonSchemaType.Null,
        Format = format,
        Description = description,
    };

    private static readonly string[] TicketStatuses = ["NEW", "IN_PROGRESS", "WAITING_FOR_CUSTOMER", "RESOLVED", "CLOSED"];
    private static readonly string[] TicketCategories = ["BUG", "QUESTION", "FEATURE_REQUEST"];
    private static readonly string[] TicketPriorities = ["LOW", "NORMAL", "HIGH", "CRITICAL"];

    private static OpenApiSchema Instant(string? description = null, bool nullable = false) => new()
    {
        Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String,
        Format = "date-time",
        Description = description,
    };

    private static OpenApiSchema Count(string description) => new()
    {
        Type = JsonSchemaType.Integer,
        Format = "int64",
        Description = description,
    };

    private static OpenApiSchema Array(IOpenApiSchema items) => new() { Type = JsonSchemaType.Array, Items = items };

    private static OpenApiSchema NullableEnum(string[] values) => new()
    {
        Type = JsonSchemaType.String | JsonSchemaType.Null,
        Enum = [.. values.Select(value => (JsonNode)JsonValue.Create(value)!)],
    };

    private static OpenApiSchema ExampleText(string example) => new()
    {
        Type = JsonSchemaType.String,
#pragma warning disable CS0618 // the committed contract carries `example`, not `examples`
        Example = JsonValue.Create(example),
#pragma warning restore CS0618
    };

    private static OpenApiSchema Uuid() => new() { Type = JsonSchemaType.String, Format = "uuid" };

    private static OpenApiSchema Plain(JsonSchemaType type) => new() { Type = type };

    private static OpenApiSchema Text(string description) => new() { Type = JsonSchemaType.String, Description = description };

    private static OpenApiSchema Enum(string? description, params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Description = description,
        Enum = [.. values.Select(value => (JsonNode)JsonValue.Create(value)!)],
    };

    private static OpenApiSchema Object(params (string Name, IOpenApiSchema Schema)[] properties) => Object([], properties);

    private static OpenApiSchema Object(string[] required, params (string Name, IOpenApiSchema Schema)[] properties) => new()
    {
        Type = JsonSchemaType.Object,
        Properties = properties.ToDictionary(property => property.Name, property => property.Schema),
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
    private const string TicketNotFound = "Problem type slug: ticket/not-found (no such ticket, or one the signed-in user may not see)";
    private const string Modified = "Problem type slug: ticket/modified (a change whose If-Match is not the current ETag; `*`, weak tags and lists never match)";
    private const string PreconditionRequired = "Problem type slug: ticket/precondition-required (a change without If-Match)";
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
        ["list"] = new("One page of the tickets the signed-in user may see; every filter given applies", "tickets",
            ("200", "The page and the number of matching tickets"),
            ("400", "Problem type slug: malformed-request (a parameter of the wrong type or outside its vocabulary)"),
            ("401", Unauthenticated),
            ("422", "Problem type slug: validation (errors[].code page.invalid, size.invalid, createdFrom.invalid, createdTo.invalid or "
                + "deadlineBefore.invalid: an instant outside the years 1 to 9999, or createdFrom after createdTo)")),
        ["counts"] = new("How many tickets each of support staff's list views holds and how many need a person now, over every ticket "
            + "whatever a list's search or filters", "tickets",
            ("200", "The counts"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: ticket/forbidden (a customer)")),
        ["customerCounts"] = new("How many tickets each of a customer's list views holds, over their organization's tickets whatever a "
            + "list's search or filters", "tickets",
            ("200", "The counts"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: ticket/forbidden (support staff, who read /api/tickets/counts)")),
        ["details"] = new("A ticket with its conversation, audit history and links, as far as the signed-in user may see them", "tickets",
            ("200", "The ticket"),
            ("401", Unauthenticated),
            ("404", "Problem type slug: ticket/not-found (no such ticket, or one the signed-in user may not see: the two are "
                + "indistinguishable on purpose)")),
        ["create"] = new("Open a ticket in the signed-in customer's organization", "tickets",
            ("201", "The new ticket (or, for a replayed Idempotency-Key, that ticket as it is now)"),
            ("400", "Problem type slug: malformed-request (a body that cannot be read)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (support staff do not create tickets)"),
            ("422", "Problem type slug: validation (errors[].code field.required, field.too-long, field.invalid, category.unknown or idempotencyKey.invalid) or "
                + "idempotency/key-reused (the key was already used for a different request)")),
        ["addComment"] = new("Add a public comment or, for support staff, an internal note; a public comment by support staff on a new ticket, or by a "
            + "customer on one waiting for customer or resolved, moves it to IN_PROGRESS", "tickets",
            ("201", "The ticket with the new comment (or, for a replayed Idempotency-Key, the ticket as it is now)"),
            ("400", "Problem type slug: malformed-request (a body that cannot be read)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (customers do not add internal notes)"),
            ("404", TicketNotFound),
            ("409", "Problem type slug: ticket/closed (customers do not comment on a closed ticket)"),
            ("422", "Problem type slug: validation (errors[].code field.required, field.too-long, field.invalid or idempotencyKey.invalid) or "
                + "idempotency/key-reused (the key was already used for a different request)")),
        ["close"] = new("Close a ticket, optionally with a resolution: its author from any status, support staff once it is resolved", "tickets",
            ("200", "The closed ticket (as it is, with its current ETag and whatever If-Match, when it is already closed and the request sends no other resolution)"),
            ("400", "Problem type slug: malformed-request (a body that cannot be read)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (a customer closes only a ticket they raised)"),
            ("404", TicketNotFound),
            ("409", "Problem type slug: ticket/already-closed (the current version is already closed with another resolution than the one sent) or "
                + "ticket/not-resolved (support staff close only a resolved ticket)"),
            ("412", Modified),
            ("422", "Problem type slug: validation (errors[].code field.too-long or field.invalid)"),
            ("428", PreconditionRequired)),
        ["update"] = new("Edit a ticket's title and description (its author while it is NEW, support staff until it is closed), or change its status, "
            + "resolution, priority, category, team or assignee (support staff); a body sends one group or the other, and its fields follow merge-patch "
            + "rules: absent keeps, null clears", "tickets",
            ("200", "The ticket (unchanged, with the same ETag and whatever If-Match, when nothing changed)"),
            ("400", "Problem type slug: malformed-request (a body that is not a JSON object, a title, description, status, priority or category that is "
                + "not a string, or a teamId or assigneeId that is not a UUID string)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (a customer edits only the title and description of a ticket they raised)"),
            ("404", TicketNotFound),
            ("409", "Problem type slug: ticket/closed (an edit that would change a closed ticket) or ticket/not-editable (the author editing the title or "
                + "description of a ticket past NEW; a correction is a comment)"),
            ("412", Modified),
            ("422", "Problem type slug: validation (errors[].code field.required, field.too-long, field.invalid, field.not-combinable, status.closed, "
                + "status.not-allowed, resolution.not-resolved, status.unknown, priority.unknown, category.unknown, teamId.unknown, assigneeId.unknown "
                + "or assigneeId.not-in-team)"),
            ("428", PreconditionRequired)),
        ["link"] = new("Link two tickets (support staff), or switch the type of their link; either ticket may be addressed", "tickets",
            ("200", "The addressed ticket (unchanged, with the same ETag, when the link already has that type)"),
            ("400", "Problem type slug: malformed-request (a body that cannot be read)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (customers do not link tickets)"),
            ("404", "Problem type slug: ticket/not-found (no such ticket at either reference, or one the signed-in user may not see; the detail names that reference)"),
            ("422", "Problem type slug: validation (errors[].code field.required, type.unknown or linkedReference.self)")),
        ["unlink"] = new("Remove the link between two tickets (support staff); either ticket may be addressed", "tickets",
            ("200", "The addressed ticket (unchanged, with the same ETag, when there was no link)"),
            ("401", Unauthenticated),
            ("403", "Problem type slug: auth/forbidden (missing CSRF token) or ticket/forbidden (customers do not unlink tickets)"),
            ("404", "Problem type slug: ticket/not-found (no such ticket at either reference, or one the signed-in user may not see; the detail names that reference)"),
            ("422", "Problem type slug: validation (errors[].code linkedReference.self)")),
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

        // The ticket list reads its query from the raw query string, so the generator sees no parameters.
        if (id == "list")
        {
            operation.Parameters = TicketListParameters();
        }

        if (WriteParameters(id) is { } parameters)
        {
            operation.Parameters = parameters;
        }
        else if (id == "details")
        {
            operation.Parameters![0] = ReferenceParameter("reference", "RET-1042");
        }

        if (RequestBodies.TryGetValue(id, out var body))
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = body.Required,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = new OpenApiSchemaReference(body.Schema, context.Document) },
                },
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
                    Headers = ResponseHeaders(id, status),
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
                if (ResponseHeaders(id, status) is { } headers && ok is OpenApiResponse response)
                {
                    response.Headers = headers;
                }

                AnyMediaType(ok);
            }
        }

        return Task.CompletedTask;
    }

    private sealed record RequestBodyDoc(string Schema, bool Required);

    private static readonly Dictionary<string, RequestBodyDoc> RequestBodies = new()
    {
        ["login"] = new("LoginRequest", true),
        ["language"] = new("LanguageRequest", true),
        ["create"] = new("CreateTicketRequest", true),
        ["addComment"] = new("AddCommentRequest", true),
        ["close"] = new("CloseTicketRequest", false),
        ["update"] = new("UpdateTicketRequest", true),
        ["link"] = new("LinkTicketRequest", true),
    };

    private static OpenApiParameter ReferenceParameter(string name, string example) => new()
    {
        Name = name,
        In = ParameterLocation.Path,
        Required = true,
        Schema = Plain(JsonSchemaType.String),
        Example = JsonValue.Create(example),
    };

    private static OpenApiParameter HeaderParameter(string name, bool required, string description) => new()
    {
        Name = name,
        In = ParameterLocation.Header,
        Required = required,
        Description = description,
        Schema = Plain(JsonSchemaType.String),
    };

    /// The parameters of a write, in the order the Java signature declared them; the handlers read the headers themselves,
    /// so the generator sees none of them. Null for an operation that is not a ticket write.
    private static List<IOpenApiParameter>? WriteParameters(string id)
    {
        const string ifMatch = "The ticket's current ETag, such as \"7\"";
        const string retry = "1 to 255 visible ASCII characters; a retry with the same key and request replays the first answer instead of ";
        return id switch
        {
            "create" => [HeaderParameter("Idempotency-Key", false, retry + "creating another ticket")],
            "addComment" =>
            [
                ReferenceParameter("reference", "RET-1042"),
                HeaderParameter("Idempotency-Key", false, retry + "adding another comment"),
            ],
            "close" or "update" =>
            [
                ReferenceParameter("reference", "RET-1042"),
                HeaderParameter("If-Match", true, ifMatch),
            ],
            "link" or "unlink" =>
            [
                ReferenceParameter("reference", "RET-1042"),
                ReferenceParameter("linkedReference", "RET-1001"),
            ],
            _ => null,
        };
    }

    /// The headers a response declares: the ticket's version on every ticket answer, and the address of a new one.
    private static Dictionary<string, IOpenApiHeader>? ResponseHeaders(string id, string status)
    {
        OpenApiHeader Header(string description) => new()
        {
            Description = description,
            Schema = Plain(JsonSchemaType.String),
            Style = ParameterStyle.Simple,
        };

        const string current = "The ticket's current version in quotes";
        if (status == "412")
        {
            return new() { ["ETag"] = Header(current) };
        }

        if (status is not ("200" or "201") || id is not ("details" or "create" or "addComment" or "close" or "update" or "link" or "unlink"))
        {
            return null;
        }

        var version = id switch
        {
            "details" => "7",
            "create" => "0",
            _ => "8",
        };
        var headers = new Dictionary<string, IOpenApiHeader>
        {
            ["ETag"] = Header("The ticket's version in quotes, such as \"" + version + "\""),
        };
        if (id == "create")
        {
            headers["Location"] = Header("The ticket's URL, such as /api/tickets/RET-1042");
        }

        return headers;
    }

    /// The query of `GET /api/tickets` as the Java `@Parameter` and `@RequestParam` annotations declared it, in order.
    private static List<IOpenApiParameter> TicketListParameters()
    {
        static OpenApiParameter Query(string name, OpenApiSchema schema, string? description = null) => new()
        {
            Name = name,
            In = ParameterLocation.Query,
            Required = false,
            Description = description,
            Schema = schema,
        };

        static OpenApiSchema Set(params string[] values) => new()
        {
            Type = JsonSchemaType.Array,
            Items = Enum(null, values),
            UniqueItems = true,
        };

        static OpenApiSchema Instant() => new() { Type = JsonSchemaType.String, Format = "date-time" };

        static OpenApiSchema Number(int fallback) => new()
        {
            Type = JsonSchemaType.Integer,
            Format = "int32",
            Default = JsonValue.Create(fallback),
        };

        var sort = Enum(null, "RECENTLY_UPDATED", "LONGEST_WAITING", "RESPONSE_DEADLINE");
        sort.Default = JsonValue.Create("RECENTLY_UPDATED");
        return
        [
            Query("text", Plain(JsonSchemaType.String), "A reference such as RET-1042, or text to find in the title or description, from the start of a word"),
            Query("organizationId", Uuid()),
            Query("status", Set(TicketStatuses)),
            Query("category", Set(TicketCategories)),
            Query("priority", Set(TicketPriorities)),
            Query("teamId", Uuid()),
            Query("assigneeId", Uuid()),
            Query("slaBreached", Plain(JsonSchemaType.Boolean)),
            Query("authorId", Uuid(), "Tickets raised by this customer"),
            Query("createdFrom", Instant(), "Tickets created at or after this instant (ISO-8601)"),
            Query("createdTo", Instant(), "Tickets created before this instant (ISO-8601); not before createdFrom"),
            Query("deadlineBefore", Instant(),
                "Tickets still awaiting a first response, not closed, whose response deadline falls before this instant (ISO-8601), the breached ones included"),
            Query("attention", Enum(null, "PAST_DEADLINE", "DUE_WITHIN_HOUR", "UNANSWERED_CUSTOMER_COMMENT", "UNASSIGNED"),
                "The tickets one of the desk's counts holds (GET /api/tickets/counts), measured against now"),
            Query("sort", sort),
            Query("page", Number(0), "Counts from 0"),
            Query("size", Number(20), "1 to 100"),
        ];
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
