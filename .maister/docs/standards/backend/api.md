## API Design

### Resources and Commands
Paths sit under `/api`, name resources by plural nouns in lowercase kebab-case (`/api/tickets`, `/api/tickets/customer-counts`) and nest at most two resource levels, with a command's noun after them (`/api/tickets/{reference}/links/{linkedReference}`, `/api/tickets/{reference}/close`). Filters, sorting and paging are query parameters. A ticket write that does one thing is a command of its own (`POST /api/tickets/{reference}/close`, `/comments`). The fields a form saves together are one merge patch (`PATCH /api/tickets/{reference}`), whose body tells an absent field from `null` through a closed set of variants: an abstract record with sealed nested records (`TicketChanges.Field<T>`: `Absent`, `Cleared`, `Present`) (ADR 0002).

### No Version in the Path
The API has no version segment: the SPA ships in the same container as the API, and the committed contract with its drift check keeps the two in step ([architecture.md](architecture.md)).

### Status Codes Say What the Caller Can Do
`201` for a created resource, `401` without a session, `403` for an action the caller may not take, `404` for what does not exist or is not visible to the caller, `409` for a conflict with the current state, `412` and `428` for a stale or missing `If-Match` (ADR 0003), `422` for invalid fields ([validation.md](../global/validation.md)). Every refusal is problem+json ([error-handling.md](../global/error-handling.md)).

### Honest OpenAPI Schemas for Generated Clients
The committed OpenAPI contract is the source of truth for generated TypeScript types and the contract drift check: a schema that misstates a field's shape propagates wrong types to every consumer. The generator of `Microsoft.AspNetCore.OpenApi` marks every `T?` as nullable, loses the types of some properties and lists enums under names of its own, so the response and request schemas are written out in the transformers of `Platform/OpenApi.cs`, and a document test pins the result. List every property a response always sends under `required`, so generated clients carry no dead null-fallbacks; a field that is always present but sometimes null is required **and** nullable. A nullable object reference is `anyOf: [{$ref}, {"type": "null"}]`: a `$ref` with a sibling `nullable` is read as non-null by the generated type.

```yaml
# Broken: sibling nullable is ignored, type claims non-null
lastComment:
  $ref: '#/components/schemas/CommentSummary'
  nullable: true

# Correct
lastComment:
  anyOf:
    - $ref: '#/components/schemas/CommentSummary'
    - type: 'null'
```

The generator's schemas are never trusted by default: a feature that adds a response type writes its schema into the transformer and the export tests (`OpenApiExportTests`), which count the components and assert the required properties, grow with it.

### Optional Request Fields Are Nullable
A field the published contract marks optional is a nullable type on the request record (`string? Resolution`, `bool? Internal`), and the command, not the binder, owns the vocabulary and the limits and answers `422` with a field error. A non-nullable component would take its default when the field is absent, so a missing field would look like a value the caller sent. Request bodies, login and language included, are read in the handler with `RequestBodyReader.Read<T>` (`Platform/RequestBodyReader.cs`), not bound as a handler parameter: the framework turns a wrong media type on a route with a body parameter into a `405`, where the contract promises `415`. State the invariant as a pairing, **optional in the contract means nullable in the record**, and keep a primitive for a field marked required.

```csharp
// Broken: the contract says optional, the SPA omits it, false is read as a decision
internal sealed record AddCommentRequest(string? Body, bool Internal);

// Correct: optional in the contract, nullable in the record
internal sealed record AddCommentRequest(string? Body, bool? Internal);
```

### An Enum Vocabulary in the Contract Is Written Out and Pinned by a Test
A status, category or priority reaches the contract as a string `enum` that `Platform/OpenApi.cs` writes out (`TicketStatuses`, `TicketCategories`, `TicketPriorities`), because the generator would list the same enum under a component name of its own or widen it to `string`. The lists are written out rather than derived from the enums because `Platform` may not reference `Ticket`. `OpenApiExportTests.EnumVocabulariesInTheContractMatchTheEnums` pins them: the `TicketSummary` status, category and priority schemas and the `/api/tickets` list query parameters must carry exactly `Enum.GetNames<TEnum>()`, in declaration order, so the test fails when a list and its enum differ. Without it, a vocabulary the generator lost would reach every generated client unnoticed: the server still accepts only the valid values and the SPA still compiles. A new vocabulary added to the contract gets a line in that test.

These rules form one family: **every one is a contract defect no ordinary test layer can see.** Unit tests pass, the service behaves, the client is simply built against a contract that misdescribes it, which is why each is guarded by a contract test over the generated `openapi.json` rather than by a test of the code that produced it.
