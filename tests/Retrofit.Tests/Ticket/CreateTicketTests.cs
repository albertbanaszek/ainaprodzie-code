using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `POST /api/tickets` over the real server with real commits: defaults, the CREATED entry, refusals and the `Idempotency-Key`
/// replay, reuse and race rules.
[Collection("retrofit")]
public sealed class CreateTicketTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _customer;
    private string _session = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        _customer = await _fixtures.Customer(await _fixtures.Organization());
        _session = await _http.Login(_customer);
    }

    [Fact]
    public async Task CustomerCreatesATicketWithDefaultsAndACreatedEntry()
    {
        var response = await Create(_session, new { title = "  Export fails  ", category = "BUG" });

        Assert.Equal(HttpStatusCode.Created, response.Status);
        var reference = Reference(response);
        Assert.Equal("/api/tickets/" + reference, response.Location);
        Assert.Equal("\"0\"", response.ETag);
        Assert.Equal(0, response["version"].GetInt64());
        Assert.Equal("", response["description"].GetString());
        var stored = await factory.DataSource.One(
            """
            SELECT title, description, status, priority, category, team_id, assignee_id, version, author_id,
                   created_at, updated_at, first_response_at, closed_at
            FROM ticket WHERE number = @number
            """,
            new { number = Number(reference) },
            row => (
                Title: row.Text("title"), Description: row.Text("description"), Status: row.Text("status"),
                Priority: row.Text("priority"), Category: row.Text("category"), TeamId: row.IdOrNull("team_id"),
                AssigneeId: row.IdOrNull("assignee_id"), Version: row.Long("version"), AuthorId: row.Id("author_id"),
                CreatedAt: row.Time("created_at"), UpdatedAt: row.Time("updated_at"),
                FirstResponseAt: row.TimeOrNull("first_response_at"), ClosedAt: row.TimeOrNull("closed_at")));
        Assert.Equal("Export fails", stored.Title);
        Assert.Equal("", stored.Description);
        Assert.Equal("NEW", stored.Status);
        Assert.Equal("NORMAL", stored.Priority);
        Assert.Equal("BUG", stored.Category);
        Assert.Null(stored.TeamId);
        Assert.Null(stored.AssigneeId);
        Assert.Equal(0, stored.Version);
        Assert.Equal(_customer, stored.AuthorId);
        Assert.Equal(stored.CreatedAt, stored.UpdatedAt);
        Assert.Null(stored.FirstResponseAt);
        Assert.Null(stored.ClosedAt);
        var audit = await factory.DataSource.Query(
            """
            SELECT a.field, a.old_value, a.new_value, a.actor_id, a.changed_at
            FROM ticket_audit_entry a JOIN ticket t ON t.id = a.ticket_id
            WHERE t.number = @number
            """,
            new { number = Number(reference) },
            row => new AuditRow(row.Text("field")!, row.Text("old_value"), row.Text("new_value"), row.Id("actor_id"), row.Time("changed_at")));
        Assert.Equal([new AuditRow("CREATED", null, "Export fails", _customer, stored.CreatedAt)], audit);
    }

    [Fact]
    public async Task DescriptionIsStoredAsSent()
    {
        var response = await Create(_session, new { title = "Slow", description = "  Line one\nLine two  " });

        Assert.Equal(HttpStatusCode.Created, response.Status);
        Assert.Equal("  Line one\nLine two  ", response["description"].GetString());
    }

    [Fact]
    public async Task SupportMayNotCreateTickets()
    {
        var support = await _http.Login(await _fixtures.Support(await _fixtures.Team()));

        var response = await Create(support, new { title = "From support" });

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(Problems + "ticket/forbidden", response.Type);
    }

    [Fact]
    public async Task BlankTitleIsRequired()
    {
        var response = await Create(_session, new { title = "   " });

        Validation(response, "title", "field.required");
        Assert.Equal(0, await TicketsOf(_customer));
    }

    [Fact]
    public async Task MissingTitleIsRequired() =>
        Validation(await Create(_session, new { description = "No title" }), "title", "field.required");

    [Fact]
    public async Task TitleOverTwoHundredCharactersIsTooLong()
    {
        Assert.Equal(HttpStatusCode.Created, (await Create(_session, new { title = new string('t', 200) })).Status);
        Validation(await Create(_session, new { title = new string('t', 201) }), "title", "field.too-long");
    }

    [Fact]
    public async Task DescriptionOverTenThousandCharactersIsTooLong()
    {
        var response = await Create(_session, new { title = "Long", description = new string('d', 10_001) });

        Validation(response, "description", "field.too-long");
    }

    [Fact]
    public async Task NulCharacterInTitleOrDescriptionIsInvalid()
    {
        Validation(await Create(_session, new { title = "Nul \u0000 here" }), "title", "field.invalid");
        Validation(await Create(_session, new { title = "Fine", description = "Nul \u0000 here" }), "description", "field.invalid");
        Assert.Equal(0, await TicketsOf(_customer));
    }

    [Fact]
    public async Task UnknownCategoryIsRejected()
    {
        var response = await Create(_session, new { title = "Odd", category = "PRAISE" });

        Validation(response, "category", "category.unknown");
    }

    [Fact]
    public async Task TitleThatIsNotAStringIsMalformed()
    {
        var response = await Create(_session, new { title = new { } });

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal(Problems + "malformed-request", response.Type);
    }

    [Fact]
    public async Task IdempotencyKeyMustBeOneTo255VisibleAsciiCharacters()
    {
        foreach (var key in new[] { "", new string('k', 256), "two words" })
        {
            var response = await Create(_session, new { title = "Keyed" }, key);

            Validation(response, "Idempotency-Key", "idempotencyKey.invalid");
        }

        Assert.Equal(HttpStatusCode.Created, (await Create(_session, new { title = "Keyed" }, new string('~', 255))).Status);
    }

    [Fact]
    public async Task SameKeyAndRequestReplaysWithTheCurrentVersion()
    {
        var key = Guid.NewGuid().ToString();
        var first = await Create(_session, new { title = "Replayed", description = "Once" }, key);
        await factory.DataSource.Execute("UPDATE ticket SET version = version + 1 WHERE number = @number", new { number = Number(Reference(first)) });

        var replay = await Create(_session, new { description = "Once", title = " Replayed " }, key);

        Assert.Equal(HttpStatusCode.Created, replay.Status);
        Assert.Equal(first.Location, replay.Location);
        Assert.Equal("\"1\"", replay.ETag);
        Assert.Equal(1, replay["version"].GetInt64());
        Assert.Equal(1, await TicketsOf(_customer));
        Assert.Equal(1, await factory.Scalar<long>("SELECT version FROM ticket WHERE number = @number", new { number = Number(Reference(first)) }));
        Assert.Equal(201, await StoredStatus(_customer, key));
    }

    [Fact]
    public async Task KeyReusedWithADifferentRequestIsRefused()
    {
        var key = Guid.NewGuid().ToString();
        await Create(_session, new { title = "First" }, key);

        var response = await Create(_session, new { title = "Second" }, key);

        KeyReused(response);
        Assert.Equal(1, await TicketsOf(_customer));
    }

    [Fact]
    public async Task RequestHashKeepsFieldBoundaries()
    {
        var key = Guid.NewGuid().ToString();
        await Create(_session, new { title = "a", description = "b c" }, key);

        var response = await Create(_session, new { title = "a b", description = "c" }, key);

        KeyReused(response);
    }

    [Fact]
    public async Task KeysAreScopedPerUser()
    {
        var key = Guid.NewGuid().ToString();
        var colleague = await _fixtures.Customer(await _fixtures.Organization());

        var mine = await Create(_session, new { title = "Shared key" }, key);
        var theirs = await Create(await _http.Login(colleague), new { title = "Shared key" }, key);

        Assert.Equal(HttpStatusCode.Created, mine.Status);
        Assert.Equal(HttpStatusCode.Created, theirs.Status);
        Assert.NotEqual(mine.Location, theirs.Location);
    }

    [Fact]
    public async Task RetryAfterARefusalIsEvaluatedAfresh()
    {
        var key = Guid.NewGuid().ToString();

        var refused = await Create(_session, new { title = "" }, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.Equal(0, await KeyRows(_customer, key));
        var retried = await Create(_session, new { title = "Fixed" }, key);
        Assert.Equal(HttpStatusCode.Created, retried.Status);
        Assert.Equal(201, await StoredStatus(_customer, key));
    }

    [Fact]
    public async Task ParallelDuplicatesCreateOneTicket()
    {
        var key = Guid.NewGuid().ToString();
        var csrf = await _http.PrimeCsrf();

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, 6).Select<int, Func<Task<Reply>>>(_ => () => Create(_session, new { title = "Raced" }, key, csrf)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.Status));
        Assert.Single(responses.Select(response => response.Location).Distinct());
        Assert.Equal(1, await TicketsOf(_customer));
        Assert.Equal(1, await KeyRows(_customer, key));
    }

    private Task<Reply> Create(string session, object body, string? key = null, CsrfPair? csrf = null) =>
        _http.Send(HttpMethod.Post, "/api/tickets", session, TicketHttp.Json(body), idempotencyKey: key, csrf: csrf);

    private static string Reference(Reply response) => response["summary"].GetProperty("reference").GetString()!;

    private static long Number(string reference) => long.Parse(reference["RET-".Length..]);

    private Task<long> TicketsOf(Guid authorId) =>
        factory.DataSource.Count("SELECT count(*) FROM ticket WHERE author_id = @authorId", new { authorId });

    private Task<long> KeyRows(Guid userId, string key) =>
        factory.DataSource.Count("SELECT count(*) FROM idempotency_key WHERE user_id = @userId AND key = @key", new { userId, key });

    private Task<int> StoredStatus(Guid userId, string key) =>
        factory.Scalar<int>("SELECT response_status FROM idempotency_key WHERE user_id = @userId AND key = @key", new { userId, key });

    private sealed record AuditRow(string Field, string? OldValue, string? NewValue, Guid ActorId, DateTime ChangedAt);
}
