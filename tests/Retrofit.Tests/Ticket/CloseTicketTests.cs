using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `POST /api/tickets/{reference}/close` over the real server with real commits: who may close, the `If-Match` rules, the
/// stored state and audit entries, and a race between closes based on one version.
[Collection("retrofit")]
public sealed class CloseTicketTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _author;
    private Guid _colleague;
    private Guid _support;
    private string _authorSession = null!;
    private string _colleagueSession = null!;
    private string _supportSession = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        var organization = await _fixtures.Organization();
        _author = await _fixtures.Customer(organization);
        _colleague = await _fixtures.Customer(organization);
        _support = await _fixtures.Support(await _fixtures.Team());
        _authorSession = await _http.Login(_author);
        _colleagueSession = await _http.Login(_colleague);
        _supportSession = await _http.Login(_support);
    }

    [Fact]
    public async Task AuthorWithdrawsAnOpenTicket()
    {
        var ticket = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", null);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal(1, response["version"].GetInt64());
        var row = await Row(ticket.Id);
        Assert.Equal("CLOSED", row.Status);
        Assert.Equal(1, row.Version);
        Assert.NotNull(row.ClosedAt);
        Assert.Equal(row.UpdatedAt, row.ClosedAt);
        Assert.Null(row.Resolution);
        Assert.Equal([new StoredAudit(_author, row.ClosedAt, "STATUS", "IN_PROGRESS", "CLOSED")], await Audits(ticket.Id));
    }

    [Fact]
    public async Task AuthorConfirmsAResolvedTicket()
    {
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed in 2.3").Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", null);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("CLOSED", (await Row(ticket.Id)).Status);
        Assert.Equal("Fixed in 2.3", (await Row(ticket.Id)).Resolution);
    }

    [Fact]
    public async Task OtherCustomerOfTheOrganizationIsForbidden()
    {
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed in 2.3").Insert();

        var response = await Close(_colleagueSession, ticket.Reference, "\"0\"", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(Problems + "ticket/forbidden", response.Type);
        Assert.Equal("RESOLVED", (await Row(ticket.Id)).Status);
        Assert.Empty(await Audits(ticket.Id));
    }

    [Fact]
    public async Task SupportClosesAResolvedTicket()
    {
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Version(4).Insert();

        var response = await Close(_supportSession, ticket.Reference, "\"4\"", new { resolution = "Fixed in 2.3" });

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"5\"", response.ETag);
        var row = await Row(ticket.Id);
        Assert.Equal("CLOSED", row.Status);
        Assert.Equal("Fixed in 2.3", row.Resolution);
        SameItems(
            [
                new StoredAudit(_support, row.ClosedAt, "STATUS", "RESOLVED", "CLOSED"),
                new StoredAudit(_support, row.ClosedAt, "RESOLUTION", "Fixed", "Fixed in 2.3"),
            ],
            await Audits(ticket.Id));
    }

    [Fact]
    public async Task SupportClosesOnlyAResolvedTicket()
    {
        foreach (var status in new[] { "NEW", "IN_PROGRESS", "WAITING_FOR_CUSTOMER" })
        {
            var ticket = await _fixtures.Ticket(_author).Status(status).Insert();

            var response = await Close(_supportSession, ticket.Reference, "\"0\"", new { resolution = "Done" });

            Assert.Equal(HttpStatusCode.Conflict, response.Status);
            Assert.Equal(Problems + "ticket/not-resolved", response.Type);
            Assert.Equal(status, (await Row(ticket.Id)).Status);
            Assert.Empty(await Audits(ticket.Id));
        }
    }

    [Fact]
    public async Task TicketOfAnotherOrganizationIsNotFound()
    {
        var ticket = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", null);

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal(Problems + "ticket/not-found", response.Type);
        Assert.Equal("NEW", (await Row(ticket.Id)).Status);
    }

    [Fact]
    public async Task MissingIfMatchIsRequired()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Close(_authorSession, ticket.Reference, null, null);

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.Status);
        Assert.Equal(Problems + "ticket/precondition-required", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task StaleIfMatchAnswersWithTheCurrentTag()
    {
        var ticket = await _fixtures.Ticket(_author).Version(3).Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"2\"", null);

        Modified(response, "\"3\"");
        await AssertUnchanged(ticket.Id, 3);
    }

    [Fact]
    public async Task WildcardAndWeakTagsNeverMatch()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        Modified(await Close(_authorSession, ticket.Reference, "*", null), "\"0\"");
        Modified(await Close(_authorSession, ticket.Reference, "W/\"0\"", null), "\"0\"");
        Modified(await Close(_authorSession, ticket.Reference, "\"0\", \"1\"", null), "\"0\"");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task ClosingAClosedTicketAgainAnswersItWhateverTheTag()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Resolution("Fixed").Version(2).Insert();

        var responses = new[]
        {
            await Close(_supportSession, ticket.Reference, "\"2\"", null),
            await Close(_authorSession, ticket.Reference, "\"1\"", null),
            await Close(_authorSession, ticket.Reference, null, new { resolution = "Fixed" }),
            await Close(_authorSession, ticket.Reference, "*", new { resolution = " " }),
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"2\"", response.ETag);
        }

        Assert.Equal(2, (await Row(ticket.Id)).Version);
        Assert.Empty(await Audits(ticket.Id));
    }

    [Fact]
    public async Task AnotherResolutionForAClosedTicketIsAlreadyClosedOnlyWithItsCurrentTag()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Resolution("Fixed").Version(2).Insert();

        var stale = await Close(_authorSession, ticket.Reference, "\"1\"", new { resolution = "Fixed again" });
        var current = await Close(_authorSession, ticket.Reference, "\"2\"", new { resolution = "Fixed again" });

        Modified(stale, "\"2\"");
        Assert.Equal(HttpStatusCode.Conflict, current.Status);
        Assert.Equal(Problems + "ticket/already-closed", current.Type);
        var row = await Row(ticket.Id);
        Assert.Equal(2, row.Version);
        Assert.Equal("Fixed", row.Resolution);
        Assert.Empty(await Audits(ticket.Id));
    }

    [Fact]
    public async Task RetryAfterASuccessfulCloseAnswersTheClosedTicket()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var first = await Close(_authorSession, ticket.Reference, "\"0\"", null);
        var retry = await Close(_authorSession, ticket.Reference, "\"0\"", null);

        foreach (var response in new[] { first, retry })
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        }

        Assert.Equal(["STATUS"], (await Audits(ticket.Id)).Select(audit => audit.Field));
    }

    [Fact]
    public async Task OtherCustomerIsForbiddenFromAClosedTicketToo()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();

        var response = await Close(_colleagueSession, ticket.Reference, null, null);

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
    }

    [Fact]
    public async Task CloseAfterANewerCommentIsStale()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var commented = await _http.Send(
            HttpMethod.Post, $"/api/tickets/{ticket.Reference}/comments", _supportSession,
            TicketHttp.Json(new { body = "Have you tried turning it off and on?" }));
        Assert.Equal(HttpStatusCode.Created, commented.Status);

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", null);

        Modified(response, "\"1\"");
        Assert.Equal("IN_PROGRESS", (await Row(ticket.Id)).Status);
    }

    [Fact]
    public async Task DifferingResolutionIsAuditedFromTheStoredOne()
    {
        var ticket = await _fixtures.Ticket(_author).Resolution("Workaround given").Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", new { resolution = "Fixed for good" });

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("Fixed for good", (await Row(ticket.Id)).Resolution);
        SameItems(
            [("STATUS", "NEW", (string?)"CLOSED"), ("RESOLUTION", "Workaround given", "Fixed for good")],
            (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task EqualOrBlankResolutionKeepsTheStoredOneUnaudited()
    {
        var equal = await _fixtures.Ticket(_author).Resolution("Workaround given").Insert();
        var blank = await _fixtures.Ticket(_author).Resolution("Workaround given").Insert();

        Assert.Equal(HttpStatusCode.OK, (await Close(_authorSession, equal.Reference, "\"0\"", new { resolution = "Workaround given" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Close(_authorSession, blank.Reference, "\"0\"", new { resolution = "  \n " })).Status);

        foreach (var ticket in new[] { equal, blank })
        {
            Assert.Equal("Workaround given", (await Row(ticket.Id)).Resolution);
            Assert.Equal(["STATUS"], (await Audits(ticket.Id)).Select(audit => audit.Field));
        }
    }

    [Fact]
    public async Task ParallelClosesOnOneVersionWriteOnce()
    {
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Insert();
        var csrf = await _http.PrimeCsrf();

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, 6).Select<int, Func<Task<Reply>>>(
                i => () => Close(i % 2 == 0 ? _supportSession : _authorSession, ticket.Reference, "\"0\"", null, csrf)));

        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        });
        Assert.Equal(1, (await Row(ticket.Id)).Version);
        Assert.Single(await Audits(ticket.Id));
    }

    [Fact]
    public async Task CloseWithoutABody()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await _http.Send(HttpMethod.Post, $"/api/tickets/{ticket.Reference}/close", _authorSession, ifMatch: "\"0\"");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal("CLOSED", (await Row(ticket.Id)).Status);
    }

    [Fact]
    public async Task ResolutionOverTwoThousandCharactersIsTooLong()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", new { resolution = new string('r', 2_001) });

        Validation(response, "resolution", "field.too-long");
        await AssertUnchanged(ticket.Id, 0);
        Assert.Equal(
            HttpStatusCode.OK,
            (await Close(_authorSession, ticket.Reference, "\"0\"", new { resolution = new string('r', 2_000) })).Status);
    }

    [Fact]
    public async Task NulCharacterInResolutionIsInvalid()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Close(_authorSession, ticket.Reference, "\"0\"", new { resolution = "Nul \u0000 here" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        Validation(response, "resolution", "field.invalid");
        await AssertUnchanged(ticket.Id, 0);
    }

    private Task<Reply> Close(string session, string reference, string? ifMatch, object? body, CsrfPair? csrf = null) =>
        _http.Send(HttpMethod.Post, $"/api/tickets/{reference}/close", session, TicketHttp.Json(body ?? new { }), ifMatch, csrf: csrf);

    private async Task AssertUnchanged(Guid ticketId, long version)
    {
        var row = await Row(ticketId);
        Assert.NotEqual("CLOSED", row.Status);
        Assert.Equal(version, row.Version);
        Assert.Empty(await Audits(ticketId));
    }

    private Task<TicketRow> Row(Guid ticketId) =>
        factory.DataSource.One(
            "SELECT status, version, updated_at, closed_at, resolution FROM ticket WHERE id = @id",
            new { id = ticketId },
            row => new TicketRow(row.Text("status")!, row.Long("version"), row.Time("updated_at"), row.TimeOrNull("closed_at"), row.Text("resolution")));

    private Task<List<StoredAudit>> Audits(Guid ticketId) =>
        factory.DataSource.Query(
            "SELECT actor_id, changed_at, field, old_value, new_value FROM ticket_audit_entry WHERE ticket_id = @ticketId",
            new { ticketId },
            row => new StoredAudit(row.Id("actor_id"), row.Time("changed_at"), row.Text("field")!, row.Text("old_value"), row.Text("new_value")));

    private sealed record TicketRow(string Status, long Version, DateTime UpdatedAt, DateTime? ClosedAt, string? Resolution);

    private sealed record StoredAudit(Guid ActorId, DateTime? ChangedAt, string Field, string? OldValue, string? NewValue);
}
