# Data access is hand-written SQL, and ticket writes go through the ticket's own transitions

The app reads and writes PostgreSQL through Dapper on Npgsql with SQL in raw string literals, without an ORM. Most of what the database does here is SQL that an ORM would not express: the SLA (response deadline, waiting time, breach) is computed in the query, the ticket list filters and sorts by it, visibility is a condition on every read (ADR 0001), and every change of ticket fields is one conditional `UPDATE ... WHERE version = @expected` (ADR 0003). Plain SQL keeps each of these readable in one place, and nothing runs that the code does not show: no lazy loading, no flush at commit, no session state.

Ticket writes keep that SQL out of the business flow. `Ticket` is a record of what a write decides on, and each command turns it into the ticket it asks for through a transition (`Closed`, `Commented`, `WithContent`, `WithFacts`). `ChangesTo` names what a transition changes, and that list is both the audit history and the test of a command that changes nothing. `TicketRepository.Update` stores the result with the version check, and `TicketCommands` holds one copy of the conditional write and its conflict handling for the commands that take `If-Match`; a comment holds the row lock, so its write cannot miss. Who may make a change, and in which status they may make it, stays in `TicketCommands` (and the moves in `TicketStatusRules`), not in `Ticket`. A transition takes only what its outcome depends on, such as whether a comment comes from support staff, which decides where the status moves.

## Considered Options

- **JPA (Hibernate).** Rejected because the reads are projections computed in SQL, which would become native queries or the Criteria API, and the writes would trade one visible `UPDATE` for dirty checking, a flush at commit and an `OptimisticLockException` raised outside the command.
- **Spring Data JDBC.** Would fit the ticket write, but the reads would still be native `@Query` strings, so it adds a second way to reach the database and saves little.
- **jOOQ.** The best fit for the dynamic reads (typed conditions, `MULTISET`), but its code generator needs a live PostgreSQL at compile time, because the Liquibase changelogs are raw PostgreSQL SQL, and participants would learn a DSL as well as SQL.
- **Jakarta Data with a Hibernate `StatelessSession`.** Checks queries at compile time and has none of JPA's session state, but its Spring integration is little tried, and the SLA queries would still be native.

## Consequences

- `Ticket` does not know who the caller is, and it never refuses. The checks of who may act, and in which status, depend on the caller and run in an order ADR 0003 fixes around `If-Match` and the `Idempotency-Key`, so they belong to the command.

## Amendment 2026-12-17: Dapper on Npgsql replaces `JdbcClient`

The backend moved from Spring Boot to ASP.NET Core. The decision stands: hand-written SQL, no ORM, the SQL copied unchanged, named parameters (`@expected`) and the same conditional `UPDATE`. Only the library changed, `JdbcClient` giving way to Dapper over an `NpgsqlDataSource`. Each repository opens a connection per operation, and a command runs its statements in one `NpgsqlTransaction` at `ReadCommitted`, where `@Transactional` did so before.

The rejected alternatives above carry over under their .NET counterparts: Entity Framework Core would trade the visible `UPDATE` for change tracking and a concurrency exception raised outside the command, and a query builder or a data-access framework would add a second way to reach the database.
