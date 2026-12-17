# Retrofit

A support-ticket web application for a fictional SaaS project management product, built as the base for a training on adding AI features to an existing app. What it must eventually do is described in [requirements.md](requirements.md).

`master` is the ticket app without AI: one ASP.NET Core project serving a React SPA and a JSON API, with session login for `USER` (customer) and `SUPPORT` accounts, an English/Polish UI, customer organizations and support teams, and tickets with comments, internal notes, links, SLAs and audit history. The `lesson-N` branches add the training's AI features on top of it, one module at a time.

## Prerequisites

- .NET 10 SDK
- Docker (compose runs PostgreSQL, `scripts/migrate-db` runs the Liquibase CLI in a container, and the tests use Testcontainers)
- Git Bash or another bash, for `scripts/migrate-db` and `scripts/reset-demo-data`
- Node 24 on PATH for frontend work and for any build that includes the SPA (pinned in `.nvmrc`), with pnpm 12.4.2 (`packageManager` in `frontend/package.json`; `corepack enable` provides it). Use a version manager that reads `.nvmrc` (`nvm use`, `fnm use`) or a system package such as Fedora's `nodejs24`. The .NET build downloads no Node of its own; a build with `-p:SkipFrontend=true` needs neither Node nor pnpm.

## Run

```
docker compose up -d postgres
scripts/migrate-db --context-filter=schema,dev update
dotnet run --project src/Retrofit
```

The first command starts the `postgres:18` container, published on `localhost:5432`. The second applies the Liquibase changelog with the dev seed (see [Database migrations](#database-migrations)). The third builds the SPA into `src/Retrofit/wwwroot`, starts the app in the `Development` environment (`Properties/launchSettings.json`) and serves everything at http://localhost:8080. The app does not run migrations or start PostgreSQL itself, and stopping it leaves the container running.

### Configuration

| Variable | Used by | Meaning |
|---|---|---|
| `ConnectionStrings__Default` | the app | Npgsql connection string, for example `Host=localhost;Port=5432;Database=retrofit;Username=retrofit;Password=retrofit`. Required: without it the app refuses to start with a message naming the variable. `appsettings.Development.json` carries the compose value, so a `Development` run needs nothing set. |
| `ASPNETCORE_ENVIRONMENT` | the app | `Development` serves the OpenAPI document at `/openapi/v1.json` and reads `appsettings.Development.json`. Leave it unset on a real instance. |
| `DB_URL`, `DB_USERNAME`, `DB_PASSWORD` | `scripts/migrate-db` | The same database as a JDBC URL for the Liquibase CLI. Defaults are the compose values; `localhost` is rewritten to `host.docker.internal` for the container. |

`.env.example` lists them. Two variables name one database because the app speaks Npgsql and Liquibase speaks JDBC.

### Database migrations

The schema is managed only by Liquibase, run by `scripts/migrate-db` (the CLI 5.0.4 in a Docker image built from `docker/liquibase` on first use), never by the app:

```
scripts/migrate-db update                                        # schema only: what a real instance gets
scripts/migrate-db --context-filter=schema,dev update            # schema and the dev demo data
scripts/migrate-db status --verbose                              # pending changesets
```

The script takes any Liquibase command (`validate`, `rollback-count --count=1`, `update-sql`) and passes the context filter, `schema` unless you give another, to it. The changelog stays at `src/main/resources/db/changelog` and the demo data at `src/main/resources/db/seed`, the only content left under `src/main`: `scripts/migrate-db`, `scripts/reset-demo-data` and the standards refer to those paths, and the changesets already applied to a database are recorded under them.

### Frontend hot reload

Run the backend without the frontend build, and Vite next to it:

```
dotnet run --project src/Retrofit -p:SkipFrontend=true
pnpm -C frontend dev
```

Open http://localhost:5173/login. Vite proxies `/api` and `/actuator` to :8080, including the CSRF cookie.

To run a second stack beside one that already holds :8080 and :5173 (another worktree, say), give it other ports and point Vite at its backend:

```
dotnet run --project src/Retrofit -p:SkipFrontend=true --urls http://localhost:8081
RETROFIT_API_URL=http://localhost:8081 pnpm -C frontend dev --port 5174
```

### Demo data

Seeded by Liquibase changesets with `context: dev`, so they exist only in a database migrated with `--context-filter=schema,dev`, never in tests or any other environment. The demo data lives in `src/main/resources/db/seed/demo-data.sql`: three organizations (Acme Corp, Globex and Initech, with first-response SLAs of 4, 8 and 24 hours), the support teams Identity, Projects and Billing, and fifty tickets, RET-1001 to RET-1050, with conversations, internal notes, links and audit history. Among them are similar problems with different resolutions, vague descriptions, SLA breaches, fictional personal data and prompt injection attempts. Later dev-only changesets complete it as features arrive, with the seed alignment files next to it (`demo-data-created-audit.sql`, `demo-data-link-audit.sql`).

Every account's password is `password`:

| Email | Role | Organization or team |
|---|---|---|
| `user@example.com` | USER | Acme Corp |
| `adam.novak@acme.example` | USER | Acme Corp |
| `alice.moreau@acme.example` | USER | Acme Corp |
| `greta.lind@globex.example` | USER | Globex |
| `gil.ortega@globex.example` | USER | Globex |
| `ian.chu@initech.example` | USER | Initech |
| `irene.walsh@initech.example` | USER | Initech |
| `support@example.com` | SUPPORT | Projects |
| `ivy.ingram@example.com` | SUPPORT | Identity |
| `ben.barker@example.com` | SUPPORT | Billing |

Ticket timestamps are relative to the moment the seed ran, so an unanswered ticket that was within its SLA then is breached a few hours later. To return the demo data to its initial state, run the reset script against the compose PostgreSQL, with the app running or not:

```
scripts/reset-demo-data
```

In one transaction it removes the demo data and everything added to it (tickets, comments, links, audit history, idempotency keys), restarts the ticket numbers at 1001 and seeds again, so the tickets are RET-1001 to RET-1050 and the next one is RET-1051, with fresh timestamps. The seeded accounts return to their seeded state, `user@example.com` and `support@example.com` included. Accounts you added to a demo team or organization stay, in the same team or organization. Sessions stay valid (they live in the `user_session` table) and Liquibase's changelog is untouched. The script stops and says why, changing nothing, on a database that `scripts/migrate-db` has not yet seeded and on one with tickets outside the demo organizations. To recreate the whole database instead, recreate it and migrate it again:

```
docker compose down -v
docker compose up -d postgres
scripts/migrate-db --context-filter=schema,dev update
```

### Safari and the Secure cookie

The session cookie is always `Secure`. Chrome and Firefox accept it on `http://localhost`; Safari may not, so use Chrome or Firefox for local development. Off localhost the app must be served over HTTPS.

## Tests

```
dotnet test tests/Retrofit.Tests                                  # SPA build, backend tests, contract export
dotnet test tests/Retrofit.Tests -p:SkipFrontend=true             # backend only
cd frontend && pnpm lint && pnpm format:check && pnpm typecheck && pnpm test    # Node 24 on PATH
```

`pnpm install` in `frontend/` installs a lefthook pre-commit hook that formats staged frontend files with oxfmt and lints them with oxlint. `pnpm format` reformats the whole frontend.

Backend tests run against a real PostgreSQL in Testcontainers, so Docker must be running. Each run starts one `postgres:18` container and applies the changelog (context `schema`, never the dev seed) with the same Liquibase image as `scripts/migrate-db`, so the first run builds that image.

## API contract

The backend's OpenAPI document is the single source of the wire types. `OpenApiExportTests` writes it to `docs/api/openapi.json` on every run of the test project, and the SPA types in `frontend/src/api/types.gen.ts` are generated from it:

```
pnpm -C frontend generate:api
```

Run this check before committing an API change:

```
dotnet test tests/Retrofit.Tests -p:SkipFrontend=true --filter OpenApiExportTests
pnpm -C frontend generate:api && git diff --exit-code docs/api/openapi.json frontend/src/api/types.gen.ts
```

The export depends on no other test, so the filtered run writes the same file as a full one.

## First build on a fresh checkout

The frontend build needs `src/api/types.gen.ts`, which comes from `docs/api/openapi.json`, which the backend tests write. Both generated files are committed, so a normal checkout builds directly. If they are missing, bootstrap in this order:

1. `dotnet test tests/Retrofit.Tests -p:SkipFrontend=true --filter OpenApiExportTests` (writes `docs/api/openapi.json`)
2. `cd frontend && pnpm install && pnpm generate:api` (Node 24 on PATH)
3. `dotnet build src/Retrofit`

## Docker image

```
dotnet publish src/Retrofit -c Release -o publish
docker build -t retrofit:dev .
```

The `Dockerfile` copies `publish/` onto `mcr.microsoft.com/dotnet/aspnet:10.0`, runs as the non-root `app` user and listens on :8080, so publish first. The publish includes the SPA build, so it needs Node 24 and pnpm, or `-p:SkipFrontend=true` for an image without the SPA. The image takes its database settings from `ConnectionStrings__Default` (see `.env.example`). Outside the `Development` environment it has no default: an instance started without it fails at startup, with a message naming the variable, rather than trying a local database. The image does not migrate: run `scripts/migrate-db update` against the database first, with `DB_URL`, `DB_USERNAME` and `DB_PASSWORD` pointing at it.

### Health probes

`/actuator/health` is public, and so are the probe groups for an orchestrator or load balancer:

- `/actuator/health/liveness`: the process is alive (restart it if not);
- `/actuator/health/readiness`: it can take traffic.

### Creating a user

There is no sign-up and no admin screen yet, and the seeded accounts exist only in a database migrated with the `dev` context. Outside it, create a user with SQL. Generate a bcrypt hash of the password first, for example with `htpasswd` (Apache utilities):

```
htpasswd -bnBC 12 "" 'the-password' | tr -d ':\n'
```

Then insert the row, prefixing the hash with `{bcrypt}` so the password check knows the algorithm (`{noop}` stores the password as plain text):

```sql
INSERT INTO app_user (id, email, display_name, password_hash, roles, team_id, language, created_at, updated_at)
VALUES (gen_random_uuid(), 'jane@example.com', 'Jane Doe', '{bcrypt}$2y$12$...', '{SUPPORT}',
        (SELECT id FROM team WHERE name = 'Identity'), 'en', now(), now());
```

`roles` is `{USER}` for a customer, who also needs an `organization_id`, or `{SUPPORT}` for support staff, who also need a `team_id`, never both; `language` is `en` or `pl`. Without the `dev` context there are no organizations or teams either, so insert the one the user belongs to first. Emails are unique case-insensitively. To revoke access, set `enabled = false`: the user's live sessions end on their next request.

## Layout

```
src/Retrofit/
  Program.cs     composition root: services, middleware order, each feature's Map call
  Platform/      problem+json errors, validation helpers, JSON and OpenAPI setup, SPA serving, GET /api/meta, health
  Auth/          session login, CSRF, users, language preference
  Ticket/        ticket reads and writes (services and /api/tickets): visibility, SLA, search, commands, audit
  Organization/  organization and team reads (GET /api/organizations, GET /api/teams)
  wwwroot/       the built SPA (generated, gitignored)
src/main/resources/
  db/changelog/  Liquibase master and changes-<year>/ changesets
  db/seed/       dev demo data, applied by a changeset
tests/Retrofit.Tests/  xUnit tests: Testcontainers-backed suites, ArchitectureTests, the contract export
docker/liquibase/      image for the Liquibase CLI that scripts/migrate-db runs
scripts/               migrate-db, reset-demo-data
frontend/        React 19 + Vite + Chakra UI v3 SPA
  src/api/       fetch client, problem errors, generated types
  src/i18n/      en and pl translations
  src/components/ui/  shared UI primitives
  src/features/  auth, meta, home, organization, tickets
docs/api/openapi.json  committed API contract
```

One ASP.NET Core project with a folder and namespace per feature (`Retrofit.Platform`, `Retrofit.Auth`, `Retrofit.Organization`, `Retrofit.Ticket`) and one shared database schema. New features are sibling folders of `Platform` and `Auth`.

## Standards

Coding standards and conventions live in `.maister/docs/standards/`, indexed by [.maister/docs/INDEX.md](.maister/docs/INDEX.md). Read the index before changing code.
