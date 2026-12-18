## Database Queries

### Named Parameters, Never Concatenation
Every value is bound as a named parameter on Dapper (`@id`) over an `NpgsqlDataSource`; SQL text never contains a value, even one the server produced. Data access is hand-written SQL without an ORM (ADR 0005), written as raw string literals. A repository opens a connection per operation.

### Avoid N+1
A list loads what its rows need with a join or one query per relation for all rows, never a query per row. A set of values binds as one array parameter to `ANY` (`t.status = ANY (@statuses)` with a `string[]`).

### Select Only Needed Columns
Request only the columns you need rather than SELECT *.

### Map Rows to Classes, Not Positional Records
Dapper maps a row to a class with settable properties (`string[]` for `text[]`), or the code reads the `DbDataReader` column by column through `GetOrdinal` (`TicketQueries`). A positional record fails at runtime on those column types, so it compiles and passes anything that skips the read, then 500s on the first real call.

### Reading and Writing timestamptz Columns
Npgsql returns a `timestamptz` as a `DateTime` of `Kind` `Utc`, and refuses to write a `DateTime` of `Kind` `Local` or `Unspecified`, or a `DateTimeOffset` with a non-zero offset, to a `timestamptz` parameter. Code therefore holds every instant as a `DateTimeOffset` with offset zero, and the Dapper type handler in `Platform/Database.cs` converts at the boundary (`DateTime.SpecifyKind(value, DateTimeKind.Utc)` on read, `UtcDateTime` on write). Where code reads with a data reader, it applies the same `SpecifyKind`. Convert a caller-supplied instant with `ToUniversalTime()` before it is bound: a filter parsed from a request parameter carries the offset the caller wrote.

```csharp
// A filter bound from a request parameter, converted before it is bound
query.Add("t.created_at >= @createdFrom", "createdFrom", filter.CreatedFrom.Value.ToUniversalTime());
```

### Typed Nulls Stay in the SQL
A nullable parameter that PostgreSQL cannot type from its context (`INSERT ... SELECT`, an `IS NULL` test) is cast in the statement: `CAST(@callerOrganizationId AS uuid) IS NULL`. Without the cast PostgreSQL cannot infer the parameter's type and the statement fails.

### Transactions
A command that writes more than one row, or reads before it writes, runs in one `NpgsqlTransaction` at `IsolationLevel.ReadCommitted`. An operation that reads in several statements (`TicketQueries`) runs them on one connection in one read-only READ COMMITTED transaction; at that level each statement still takes its own snapshot. Row locks keep their order in the SQL (`FOR UPDATE OF t`, `ORDER BY id FOR UPDATE`), so two commands cannot lock the same rows in opposite orders.

### No Query Cache
Queries are not cached. Read data that changes per request (the session user, settings a user can edit) per call, and read it once per operation.
