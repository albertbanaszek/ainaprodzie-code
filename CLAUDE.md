# Retrofit

## Project Documentation & Standards

Before writing or changing any code (even for quick, direct requests that don't go through a `/maister:*` workflow), ground yourself in the project's documentation:

1. Read @.maister/docs/INDEX.md to see what's documented. It is the map to the coding standards by domain and to the product context (`requirements.md`).
2. Then open and read the specific files it points to that are relevant to your task. The index alone is not enough.
3. Follow the standards as you work (they represent team decisions; if one conflicts with the task, ask the user) and use the product context to understand the domain.

### Standards Evolution

When you notice recurring patterns, fixes, or conventions during implementation that aren't yet captured in standards, suggest adding them. Examples:
- A bug fix reveals a pattern that should be standardized (e.g., "always validate X before Y")
- PR review feedback identifies a convention the team wants enforced
- The same type of fix is needed across multiple files
- A new library/pattern is adopted that should be documented

When this happens, briefly suggest the standard to the user. If approved, invoke `/maister:standards-update` with the identified pattern.

## Maister Workflows

This project uses the maister plugin for structured development workflows. When any `/maister:*` command is invoked, execute it via the Skill tool immediately; do not skip workflows for "straightforward" tasks. The user chose the workflow intentionally; complexity assessment is the workflow's job.

## Build and Run

- `docker compose up -d postgres`, then `scripts/migrate-db --context-filter=schema,dev update` (Liquibase in Docker, bash), then `dotnet run --project src/Retrofit`: PostgreSQL from compose, schema and dev seed applied by the CLI, app on :8080 (the SPA build needs Node 24 and pnpm on PATH)
- `dotnet run --project src/Retrofit -p:SkipFrontend=true` plus `pnpm -C frontend dev`: hot reload on :5173
- `dotnet test tests/Retrofit.Tests`: SPA build, backend tests (Testcontainers, Docker required), contract export; add `-p:SkipFrontend=true` to skip the SPA build
- `cd frontend && pnpm lint && pnpm format:check && pnpm typecheck && pnpm test`: frontend checks (Node 24 on PATH, pinned in `.nvmrc`)
- `dotnet test tests/Retrofit.Tests -p:SkipFrontend=true --filter OpenApiExportTests && pnpm -C frontend generate:api && git diff --exit-code docs/api/openapi.json frontend/src/api/types.gen.ts`: contract drift check

## Course Branches

`master` is the app without AI; `lesson-N` branches stack the training's AI features on top.

## Architecture Rule

One ASP.NET Core project (`src/Retrofit`), feature folders as namespaces (`Retrofit.Platform`, `Retrofit.Auth`, `Retrofit.Organization`, `Retrofit.Ticket`), every type `internal`, no multitenancy. Cross-feature dependencies follow an allowlist that `ArchitectureTests` enforces. New features are sibling folders of `Platform` and `Auth`, registered in `Program.cs`.
