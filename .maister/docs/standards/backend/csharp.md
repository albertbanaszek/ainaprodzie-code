## C# Language

### Modern C#
Write with the language the toolchain offers (C# 14 on .NET 10): records for data carriers, switch expressions and pattern matching (`is`, property and positional patterns) instead of `if`/`else` chains and casts, raw string literals (`"""`) for SQL and other multi-line strings, collection expressions (`[]`), primary constructors for a service that only receives its dependencies (`SessionStore(NpgsqlDataSource dataSource, TimeProvider clock)`), and `var` where the right-hand side makes the type evident. Time comes from an injected `TimeProvider`, never `DateTime.UtcNow`, so a test can set the clock.

```csharp
internal sealed class SessionStore(NpgsqlDataSource dataSource, TimeProvider clock)
{
    public async Task<string> Create(Guid userId, IReadOnlySet<Role> roles, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO user_session (token_hash, user_id, roles, created_at, last_accessed_at, expires_at)
            VALUES (@hash, @userId, @roles, @now, @now, @expiresAt)
            """, ...));
```

### Documentation Comments
Documentation comments are `///` lines of plain text, with no `<summary>` wrapper: backticks for code, an empty `///` line between paragraphs. A link to a member is `<see cref="Member"/>`, the only XML tag used. Comment sparingly, as [commenting.md](../global/commenting.md) says.

### Nullable Reference Types
`Retrofit.csproj` enables `<Nullable>` and `<TreatWarningsAsErrors>`, so a nullable warning fails the build; the test project enables `<Nullable>` too. A reference is non-null unless its type is annotated `?`: `string? category`, `Guid? TeamId` as a record component, `Task<UserRecord?>` as a return type.

A value that is absent only for some kinds of object is modelled as a closed set of variants, not as a nullable field that callers must check against a flag: a `Caller` is a `Caller.Customer(Guid Id, Guid OrganizationId)` or a `Caller.Support(Guid Id)`, and the merge-patch `TicketChanges.Field<T>` is `Absent`, `Cleared` or `Present(T Value)`, rather than a nullable component that cannot tell an absent field from `null`.

### Internal by Default
Every type is `internal` (`ArchitectureTests.EveryTypeIsInternal` enforces it); the test project sees them through `InternalsVisibleTo`. A type a test needs to be public, because xUnit v2 requires public test classes and fixtures, is a deliberate exception that stays in the test project (`RetrofitFactory`).
