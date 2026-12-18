Conventions for the test toolchain and the checks every change must pass.

# Test Infrastructure Standards

### Testcontainers with Real PostgreSQL
Backend integration tests use xUnit with Testcontainers running a real PostgreSQL instance (`postgres:18`): no SQLite, EF Core in-memory or other substitutes. `RetrofitFactory` is a public `IAsyncLifetime` collection fixture (`[Collection("retrofit")]`, xUnit v2 needs public fixtures while `Program` is internal) that starts one container for the whole run, applies the real changelog to it with the Liquibase image of `scripts/migrate-db` (context `schema` only, so tests see the production schema and never the dev seed) and builds the host, the internal `WebApplicationFactory<Program>` member `Host`, on its connection string in the `Development` environment. A test class takes the factory and uses its `CreateClient()`, `DataSource` and HTTP helpers (`Http()`, a client that keeps no cookies so the test sends them explicitly, `PrimeCsrf`, `Login`). The exceptions are the suites whose point is another database: `DemoDataTests` and `ResetDemoDataScriptTests` (it tests `scripts/reset-demo-data`, so it needs the seed) each take their own `DemoDataFactory` class fixture, a container migrated with the contexts `schema,dev`, never the shared one.

### One Container, Hosts Per Difference
Starting a container and applying the changelog is the expensive part of a run, so there is one per run. A suite that needs the host configured differently (a fake log provider, a failing dependency) builds its own host from the shared one with `factory.Host.WithWebHostBuilder(...)` over the same database. Log assertions use `AddFakeLogging` from `Microsoft.Extensions.Diagnostics.Testing`, never a hand-written logger.

### Every SPA API Path Is Checked Against the Contract by the Type Checker
Every `/api/...` path the SPA calls must exist in the exported OpenAPI contract. A screen whose hook calls an endpoint the backend never mapped is dead in the running app, and nothing else catches it: backend tests never call the endpoint, frontend unit tests mock `fetch`, and `docs/api/openapi.json` faithfully records the gap, so the contract drift check stays green on a contract that is accurate and incomplete.

The guard is the type checker. Each path is a named constant in its feature hook (`frontend/src/features/auth/use-auth.ts`, `frontend/src/features/meta/use-meta.ts`) declared with `satisfies keyof paths`, where `paths` comes from the generated `frontend/src/api/types.gen.ts`; `pnpm typecheck` then fails on a path the contract does not have. Never pass an inline `/api/...` string to `api()`: declare the constant first. A path with parameters is declared in its templated contract form (`'/api/tickets/{id}' satisfies keyof paths`) and filled in at the call site.

### Contract Export and the Drift Check
`OpenApiExportTests` **is** the contract generator: it writes `docs/api/openapi.json` on every run of the test project. The export depends on no other test, so a filtered run writes the same file as a full one and a partial run does no harm. The generated SPA types are the second half of the drift check.

A change that adds to the contract something the SPA already uses (a new response field, a new path constant) cannot get there in one full build when the build includes the SPA: `tsc -b` checks the code against the old `types.gen.ts`, so it fails on the very field the tests would export. Export with the SPA build skipped, regenerate the types, then build with the SPA:

```
dotnet test tests/Retrofit.Tests -p:SkipFrontend=true --filter OpenApiExportTests
pnpm -C frontend generate:api
dotnet test tests/Retrofit.Tests
```

Run the drift check before every commit that touches the API:

```
dotnet test tests/Retrofit.Tests -p:SkipFrontend=true --filter OpenApiExportTests
pnpm -C frontend generate:api
git diff --exit-code docs/api/openapi.json frontend/src/api/types.gen.ts
```

A non-empty diff means the committed contract or the generated types are stale: commit the regenerated files together with the change that caused them.

### Frontend Tooling Runs on Node 24
`frontend/package.json` requires `node >=24` (`engines`) and pins pnpm 12.4.2 (`packageManager`), which corepack provides (`corepack enable`), and the repository root's `.nvmrc` says 24; on an older default Node, Vitest aborts before loading any test (`webidl.util.markAsUncloneable is not a function` from undici/jsdom), which reads like a broken suite rather than a wrong runtime. Every frontend command (`pnpm test`, `pnpm typecheck`, `pnpm lint`, `pnpm format`, `pnpm format:check`, `pnpm dev`) runs with Node 24 on PATH, whether it comes from a version manager that reads `.nvmrc` (`nvm use`, `fnm use`) or from a system package; an agent or script that finds Vitest failing on import checks the Node version first. The .NET build downloads no Node: a build that includes the SPA (the `BuildSpa` target of `Retrofit.csproj`) needs Node 24 and pnpm on PATH, and `-p:SkipFrontend=true` skips it, which every backend test command passes unless the SPA itself is under test.
