<!-- Maintained by maister — edit the source documents, not this file. -->
# Documentation Index

**IMPORTANT**: Read this file at the beginning of any development task to understand available documentation and standards.

## Quick Reference

### Product Context
What the application is for, what it must eventually do, and how it looks.

### Architecture Decisions
Why the code is shaped the way it is, where a reader would otherwise assume the opposite.

### Technical Standards
Coding standards, conventions, and best practices organized by domain: global, frontend, backend and testing.

---

## Product Context

### Requirements ([requirements.md](../../requirements.md))
The training application's requirements: a support-ticket system for a fictional SaaS product, with customers in organizations, support staff in teams, tickets with categories, priorities, statuses, SLAs and audit history, and the AI features added during the training (read-only chat, chat that performs operations, knowledge base, automated triage with human review). On `master` the codebase is the ticket app without AI: session login for USER and SUPPORT accounts, organizations and teams, tickets with comments, internal notes, links, SLAs and audit history, and an English/Polish SPA; the `lesson-N` branches add the AI features.

### Design System ([DESIGN.md](../../DESIGN.md))
The visual design: the "Paper and Ink" direction (the course's own world), the palette with what each colour means, the type scale, layout, elevation, shapes, every shared component with its states, accessible names and focus moves, and the named rules (Ink Acts, Red Means Trouble, Lamps Say Who Owes, Three Voices, Nothing Moves, One Row Height, Touch Floor, Hard Shadows Lift). Read the sections a UI change touches; the frontend standards say how the code holds it.

### Glossary ([GLOSSARY.md](../../GLOSSARY.md))
The domain vocabulary: one preferred term per concept (organization, customer, support staff, team, ticket, reference number, assignee, public comment and internal note, related ticket and potential duplicate, audit history, the waiting for customer, resolved and closed statuses, SLA, first response, waiting time, response deadline, SLA breach) with the synonyms to avoid. Use these terms in code, API, UI copy, tickets and commit messages.

---

## Architecture Decisions

Located in `docs/adr/`. Each record states one decision, its reason and the alternatives rejected. Read the ones that touch the area you change, and follow them; if a task conflicts with one, ask the user. A lesson branch adds its feature's decisions in a subdirectory with its own numbering (`docs/adr/chat/` from `lesson-0`).

- [0001](../../docs/adr/0001-ticket-visibility-in-one-read-service.md): ticket reads go through one read service (`TicketQueries`) that enforces visibility and computes the SLA, and every caller, the REST layer included, uses it.
- [0002](../../docs/adr/0002-ticket-writes-go-through-one-command-service.md): every ticket write goes through one command service (`TicketCommands`); a write that does one thing is its own command, and support staff edit the ticket's fields in one merge patch (`PATCH` with `TicketChanges`), because the ticket page saves them in one form.
- [0003](../../docs/adr/0003-conflicts-by-version-and-retries-by-shape.md): conflicts are detected by the ticket's version; retries are safe because operations are idempotent by shape, with an optional `Idempotency-Key` only for raising a ticket and adding a comment.
- [0004](../../docs/adr/0004-ticket-lifecycle.md): the allowed status transitions, who may close a ticket, the status changes caused by comments and when the author may edit a ticket.
- [0005](../../docs/adr/0005-hand-written-sql-and-a-ticket-record-for-writes.md): data access is hand-written SQL on Dapper over Npgsql without an ORM; ticket writes go through the transitions of the `Ticket` record and one conditional write, while who may act stays in `TicketCommands`.

---

## Standards: global

### Coding Style (`standards/global/coding-style.md`)
How code in every language is named, formatted and kept lean. Read in full before: naming from the glossary, formatting with oxfmt and the pre-commit hook, the backend's warning-free build, dead code, backward compatibility, shared logic, blank, strip and length checks through `JavaText`.

### Commenting (`standards/global/commenting.md`)
When and how code is commented. Read in full before: writing a comment, explaining a non-obvious why, change or history comments.

### Development Conventions (`standards/global/conventions.md`)
How changes, commits, configuration and dependencies are handled. Read in full before: updating docs and ADRs with a change, Conventional Commit titles, environment configuration (`ConnectionStrings__Default`, `ASPNETCORE_ENVIRONMENT`), secrets, adding a dependency.

### Error Handling (`standards/global/error-handling.md`)
How refusals and failures reach the caller. Read in full before: refusing a request as problem+json (`ProblemException`, `ProblemPipeline`), choosing a slug, a middleware that answers itself, user-facing error messages, degrading gracefully.

### Minimal Implementation (`standards/global/minimal-implementation.md`)
How much to build. Read in full before: adding stubs, abstractions or options without a current caller, cleaning up after exploration.

### Shell Scripts (`standards/global/shell-scripts.md`)
How repository shell scripts behave under Git Bash on Windows. Read in full before: a script that mounts a host path with `docker run -v`, `MSYS_NO_PATHCONV`, `pwd -W`.

### Validation (`standards/global/validation.md`)
How input is checked on the server and the client. Read in full before: field errors and their codes (`Platform.Validations`), malformed values, allowlists with exact case, business rules in `TicketCommands` and the `Ticket` record, storing text as written.

## Standards: frontend

### Accessibility (`standards/frontend/accessibility.md`)
How the SPA stays usable by keyboard and screen reader. Read in full before: semantic HTML, keyboard navigation and the focus ring, text and non-text contrast, labels and alt text, ARIA, heading structure, focus management.

### Components (`standards/frontend/components.md`)
How React components are split and shared. Read in full before: a new component, reusing a `components/ui` primitive, showing a ticket fact in a second place, props and their doc comments, component state.

### CSS (`standards/frontend/css.md`)
How the SPA is styled. Read in full before: Chakra styling, controls sharing a form row, layout that changes with state, checking phone and desktop widths, table layout for state-dependent cells.

### Design System Standards (`standards/frontend/design-system.md`)
How the code holds `DESIGN.md`. Read in full before: building UI, semantic tokens in `frontend/src/theme.ts`, colours, fonts, the button recipe, font sizes, shared primitives in `frontend/src/components/ui`.

### Responsive Design (`standards/frontend/responsive.md`)
How layouts adapt to width and pointer. Read in full before: responsive props and breakpoints, fixed geometry where state varies, phone-width testing, touch targets, typography, source order.

### SPA Architecture Standards (`standards/frontend/spa-architecture.md`)
How the Vite SPA is structured. Read in full before: i18n keys, plurals and `Trans` links, URL paths, generated API types, enum-keyed maps, TanStack Query and `useTicketWrites`, filters and paging in the URL, failed refetches, local state and drafts.

## Standards: backend

### API Design (`standards/backend/api.md`)
How HTTP endpoints and their OpenAPI contract are shaped. Read in full before: paths and commands, merge patches, versioning, status codes, response schemas in the transformers, nullable references, optional request fields and body reading, enum vocabularies in the contract.

### Backend Architecture Standards (`standards/backend/architecture.md`)
How the ASP.NET Core project is laid out. Read in full before: feature folders and `Program.cs`, cross-feature dependencies and the `ArchitectureTests` allowlist, sessions and CSRF, middleware order, the OpenAPI contract, Liquibase changesets and contexts, cascades a maintenance script hits.

### C# Language (`standards/backend/csharp.md`)
How C# is written in the backend. Read in full before: records, pattern matching and raw strings, primary constructors and `TimeProvider`, `///` documentation comments, nullable reference types, variants instead of nullable fields, type visibility.

### Models (`standards/backend/models.md`)
How tables and their rows are modelled. Read in full before: table and column names, timestamps, database constraints, indexes, role lists.

### Database Queries (`standards/backend/queries.md`)
How the backend reads and writes PostgreSQL with Dapper over Npgsql (ADR 0005). Read in full before: SQL parameters, N+1 risks, column lists, row mapping, `timestamptz` values, typed nulls, transactions and row locks, caching.

## Standards: testing

### Test Infrastructure Standards (`standards/testing/test-infrastructure.md`)
How the test toolchain runs and what every change must pass. Read in full before: the `RetrofitFactory` Testcontainers fixture, demo-data suites, hosts with other configuration, SPA API path constants, the contract export and drift check, Node and pnpm, skipping the SPA build.

### Test Writing (`standards/testing/test-writing.md`)
How tests are written. Read in full before: what to test through, test names, `[Fact]` and `[Theory]`, fakes and the clock, test depth, jsdom state assertions, fixtures that bypass the schema.

---

## How to Use This Documentation

1. **Start Here**: Always read this INDEX.md first to understand what documentation exists
2. **Product Context**: Read `requirements.md` for what the application is for
3. **Standards**: This index only points to the standards: open and follow the specific standard files relevant to your task; don't rely on the index alone
