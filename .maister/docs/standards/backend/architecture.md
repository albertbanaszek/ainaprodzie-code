Structural conventions for the ASP.NET Core backend: project layout, auth, the API contract and migrations.

# Backend Architecture Standards

### One Project, Folders by Feature
The backend is one ASP.NET Core project (`src/Retrofit/Retrofit.csproj`, `Microsoft.NET.Sdk.Web`, `net10.0`) that also serves the built SPA from `wwwroot`, with no multitenancy and no MVC controllers. Code is organised in plain feature folders, each its own namespace:

- `Retrofit.Platform`: cross-cutting infrastructure (problem+json errors, validation helpers, request body reading, JSON and OpenAPI setup, SPA serving and static cache headers, `GET /api/meta`, health).
- `Retrofit.Auth`: session login, CSRF, the `app_user` and `user_session` tables and the session endpoints.
- `Retrofit.Organization` and `Retrofit.Ticket`: organizations and teams, tickets.
- Future features are new sibling folders, `Retrofit.<Feature>`, not sub-folders of `Platform` or `Auth`.

A feature folder holds its endpoints, services, repositories and records side by side; there are no `Controllers`/`Services`/`Repositories` layer folders. Endpoints are a static class per resource (`TicketEndpoints`, `TeamEndpoints`) whose `Map(IEndpointRouteBuilder)` creates one `MapGroup` and maps static handler methods. `Program.cs` is the only composition root: it registers the services (singletons: stateless, one `NpgsqlDataSource`, `TimeProvider.System`), builds the middleware order and calls each `Map`, and holds no business code.

### Internal by Default, Boundaries by Allowlist
Every type is `internal`; a type another feature needs stays `internal` and is named on that feature's allowlist, which `ArchitectureTests` (ArchUnitNET) enforces. The allowlist is the standard's statement of what a feature may use of another:
- `Platform` depends on no feature.
- `Auth` uses only the Platform types `ProblemException`, `FieldError`, `Validations`, `RefusalLog`, `JavaText`, `InstantConverter` and `RequestBodyReader`.
- `Organization` uses the same Platform types plus the Auth types `Role`, `AuthProblems` and `SignedInUser`.
- `Ticket` uses the same Platform types plus the Organization types `Caller` and `CallerLookup`, and nothing from Auth: it resolves the signed-in user through `CallerLookup`.
- Nothing depends on `Ticket`.

A new cross-feature dependency is a deliberate decision that adds a line to the test and to this list, not an IDE default. Features write problem bodies through `ProblemException.WriteAsync`, never through `ProblemWriter`, which is not on the allowlist.

### Session-Cookie Authentication
Session cookies (same-origin SPA), not JWT or token auth, written by this project's own middleware. `POST /api/auth/login` takes JSON credentials, deletes the session the request's cookie names, if any, and creates a new one (session fixation protection). A session is a row of `user_session` keyed by the SHA-256 of the random cookie token, so the token itself is never stored; it slides on every accepted request and expires after 8 hours of inactivity, and `ExpiredSessionSweeper` deletes expired rows. The `SESSION` cookie is HttpOnly, Secure (unconditionally) and SameSite=Lax with no `Max-Age`. Every login failure (wrong password, unknown or disabled account, blank fields) answers the same 401 `auth/invalid-credentials`; a check against a missing account still spends the cost of a password check.

CSRF is a double submit: a readable `XSRF-TOKEN` cookie (SameSite=Lax) is issued on every response to a request that does not carry one, and its value must come back in the `X-XSRF-TOKEN` header on every method other than GET, HEAD, TRACE and OPTIONS, login and logout included, or the answer is 403 `auth/forbidden`. Login rotates the token and logout clears it. Roles are `USER` and `SUPPORT`, held on the `app_user` row; `EnabledUserMiddleware` reloads that row on every signed-in `/api` request (login, logout and the public `GET /api/meta` excepted), so a disabled or deleted account loses its live sessions at once with a 401 `auth/unauthenticated`.

The middleware order in `Program.cs` is part of the contract: forwarded headers, the problem pipeline, response headers, session, CSRF, enabled user, route matrix, then static files and the endpoints. Every refusal is logged once with its slug, path and principal, never a credential: by `ProblemPipeline` for a thrown or framework refusal, or by the middleware that answers itself, both through the shared format in `Platform.RefusalLog`.

### OpenAPI as Single Contract Source of Truth
The API contract is the OpenAPI document `Microsoft.AspNetCore.OpenApi` builds from the endpoints, shaped by the transformers in `Platform/OpenApi.cs`. `OpenApiExportTests` writes it to the committed `docs/api/openapi.json` (its own writer fixes the spelling and key order, 3.1.0), and the SPA's TypeScript types (`frontend/src/api/types.gen.ts`) are generated from that file with openapi-typescript (`pnpm -C frontend generate:api`). Never hand-maintain duplicate wire types. The document is served at `/openapi/v1.json` only when `ASPNETCORE_ENVIRONMENT=Development`. Until CI exists, drift is checked by hand: export, regenerate and run `git diff --exit-code docs/api/openapi.json frontend/src/api/types.gen.ts` ([test-infrastructure.md](../testing/test-infrastructure.md)).

### Liquibase Migration Conventions
The PostgreSQL schema is managed exclusively by Liquibase, run by the CLI through `scripts/migrate-db` (Liquibase 5.0.4 in a Docker image built from `docker/liquibase`), never by the application at startup. The changelog stays at `src/main/resources/db/changelog/db.changelog-master.yaml`, the only content left under `src/main` besides `db/seed`: the scripts and this standard refer to those paths. The master changelog includes one directory per year, `changes-<year>/` (`changes-2026/` today; a new year adds one line).

Every schema change is a separate file `db-YYYYMMDDHHmm-name.yaml`, where the timestamp is the UTC clock time at which the file is created (`date -u +%Y%m%d%H%M`) and `name` is a kebab-case description. The timestamp comes from the author's own clock, never from the numbering of the existing tree, so two feature branches cannot mint the same identifier. Each file holds exactly one changeSet whose `id` is the filename stem, raw SQL with a rollback, and apply order is the alphabetical filename order, which the timestamp prefix makes chronological.

Changesets carry Liquibase contexts. Schema changes use `context: schema`; development data (the seeded accounts) uses `context: dev`. `scripts/migrate-db` passes `--context-filter=schema` unless told otherwise, and `--context-filter=schema,dev` is how a local database gets the demo data, so development data never reaches any other environment. The contexts list must never be empty: with no context filter, Liquibase runs every changeset, the dev seed included, and the script refuses an empty one.

Once a changeSet has been applied to a deployed database it is never edited: corrections are new changesets.

An index on a table that already holds data is built `CONCURRENTLY`, in a changeSet with `runInTransaction: false` (a concurrent build cannot run inside a transaction), so the table stays writable while it builds; its rollback drops it `CONCURRENTLY` too.

A migration that adds a table with an `ON DELETE CASCADE` foreign key to a table that a maintenance script deletes and re-inserts also checks that script: a reset, seed or rollback written before the new table existed empties it with no error, because the delete cascades into rows (sessions, history) that the re-insert never brings back. This covers `scripts/reset-demo-data`, the seed changesets and the rollback of any changeset; the reset test's session check guards the case of `user_session`, which cascades from `app_user`.
