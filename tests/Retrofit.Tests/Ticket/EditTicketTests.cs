using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// Editing a ticket's title and description through `PATCH /api/tickets/{reference}` over the real server: who may edit in
/// which status, the validation shared with raising a ticket, a body that mixes content with other fields, the `If-Match`
/// rules and one audit entry per changed field.
[Collection("retrofit")]
public sealed class EditTicketTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _organization;
    private Guid _author;
    private Guid _support;
    private string _authorSession = null!;
    private string _supportSession = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        _organization = await _fixtures.Organization();
        _author = await _fixtures.Customer(_organization);
        _support = await _fixtures.Support(await _fixtures.Team());
        _authorSession = await _http.Login(_author);
        _supportSession = await _http.Login(_support);
    }

    [Fact]
    public async Task AuthorEditsANewTicketAndEveryChangedFieldIsAudited()
    {
        var ticket = await _fixtures.Ticket(_author).Title("Export fails").Description("CSV export breaks.")
            .UpdatedAgo(TimeSpan.FromMinutes(30)).Insert();

        var response = await Patch(
            _authorSession, ticket.Reference, "\"0\"",
            "{\"title\": \"  CSV export fails on large boards  \", \"description\": \"Boards over 500 tasks.\"}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal("Boards over 500 tasks.", response["description"].GetString());
        var row = await Row(ticket.Id);
        Assert.Equal(new TicketRow("CSV export fails on large boards", "Boards over 500 tasks.", 1, row.UpdatedAt), row);
        Assert.True(row.UpdatedAt > DateTime.UtcNow - TimeSpan.FromMinutes(1));
        SameItems(
            [
                new StoredAudit(_author, row.UpdatedAt, "TITLE", "Export fails", "CSV export fails on large boards"),
                new StoredAudit(_author, row.UpdatedAt, "DESCRIPTION", "CSV export breaks.", "Boards over 500 tasks."),
            ],
            await Audits(ticket.Id));
    }

    [Fact]
    public async Task AnotherCustomerOfTheOrganizationIsForbidden()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var colleague = await _http.Login(await _fixtures.Customer(_organization));

        var response = await Patch(colleague, ticket.Reference, "\"0\"", "{\"title\": \"Mine now\"}");

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(Problems + "ticket/forbidden", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task CustomerOfAnotherOrganizationGetsNotFound()
    {
        var ticket = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        var response = await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"title\": \"Mine now\"}");

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal(Problems + "ticket/not-found", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task AuthorCannotEditOnceSupportIsWorkingOnTheTicket()
    {
        var ticket = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Insert();

        var response = await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"title\": \"Clearer title\"}");

        Assert.Equal(HttpStatusCode.Conflict, response.Status);
        Assert.Equal(Problems + "ticket/not-editable", response.Type);
        Assert.Equal("Support is already working on ticket " + ticket.Reference + ". Add a comment instead.", response["detail"].GetString());
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task ContentIsValidatedAsWhenRaisingATicket()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"title\": \"   \"}"), "title", "field.required");
        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"title\": null}"), "title", "field.required");
        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", $"{{\"title\": \"{new string('t', 201)}\"}}"), "title", "field.too-long");
        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"title\": \"Nul \\u0000 here\"}"), "title", "field.invalid");
        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"description\": null}"), "description", "field.required");
        Validation(
            await Patch(_authorSession, ticket.Reference, "\"0\"", $"{{\"description\": \"{new string('d', 10_001)}\"}}"),
            "description", "field.too-long");
        Validation(await Patch(_authorSession, ticket.Reference, "\"0\"", "{\"description\": \"Nul \\u0000 here\"}"), "description", "field.invalid");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task ContentMixedWithOtherFieldsIsRefusedOnEachContentFieldBeforeTheTicketIsLookedUp()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var hidden = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        var mixed = await Patch(
            _supportSession, ticket.Reference, "\"0\"",
            "{\"title\": \"Clearer title\", \"description\": \"More detail\", \"priority\": \"HIGH\"}");
        var mixedOnHidden = await Patch(_authorSession, hidden.Reference, "\"0\"", "{\"description\": \"More detail\", \"teamId\": null}");

        SameItems(
            [("title", "field.not-combinable"), ("description", "field.not-combinable")],
            mixed.Errors.Select(error => (error.Field!, error.Code!)));
        Validation(mixed, "title", "field.not-combinable");
        Validation(mixedOnHidden, "description", "field.not-combinable");
        await AssertUnchanged(ticket.Id, 0);
        await AssertUnchanged(hidden.Id, 0);
    }

    [Fact]
    public async Task ContentThatIsNotAStringIsMalformed()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        foreach (var body in new[] { "{\"title\": 5}", "{\"description\": [\"text\"]}" })
        {
            var response = await Patch(_authorSession, ticket.Reference, "\"0\"", body);

            Assert.Equal(HttpStatusCode.BadRequest, response.Status);
            Assert.Equal(Problems + "malformed-request", response.Type);
        }

        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task LimitsCountCharactersAndTheDescriptionMayBeEmptied()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Patch(
            _authorSession, ticket.Reference, "\"0\"",
            $"{{\"title\": \"{string.Concat(Enumerable.Repeat("\U0001F600", 200))}\", \"description\": \"\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("", (await Row(ticket.Id)).Description);
    }

    [Fact]
    public async Task EditThatChangesNothingAnswersTheTicketWhateverTheTagAndStatus()
    {
        var started = await _fixtures.Ticket(_author).Title("Export fails").Status("IN_PROGRESS").Version(3)
            .UpdatedAgo(TimeSpan.FromMinutes(30)).Insert();
        var closed = await _fixtures.Ticket(_author).Title("Export fails").ClosedAfter(TimeSpan.FromMinutes(5)).Version(3).Insert();
        var before = await Row(started.Id);

        foreach (var ticket in new[] { started, closed })
        {
            foreach (var ifMatch in new string?[] { "\"2\"", "*", null })
            {
                var response = await Patch(
                    _authorSession, ticket.Reference, ifMatch,
                    "{\"title\": \" Export fails \", \"description\": \"Something does not work.\"}");

                Assert.Equal(HttpStatusCode.OK, response.Status);
                Assert.Equal("\"3\"", response.ETag);
            }

            await AssertUnchanged(ticket.Id, 3);
        }

        Assert.Equal(before, await Row(started.Id));
    }

    [Fact]
    public async Task RetryAfterASuccessfulEditAnswersTheTicketWithoutAnotherAudit()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var first = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"title\": \"Clearer title\"}");
        var retry = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"title\": \"Clearer title\"}");

        foreach (var response in new[] { first, retry })
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        }

        Assert.Equal(["TITLE"], (await Audits(ticket.Id)).Select(audit => audit.Field));
    }

    [Fact]
    public async Task MissingIfMatchIsRequiredAndAStaleOneAnswersTheCurrentTag()
    {
        var ticket = await _fixtures.Ticket(_author).Version(3).Insert();

        var missing = await Patch(_supportSession, ticket.Reference, null, "{\"title\": \"Clearer title\"}");
        var stale = await Patch(_supportSession, ticket.Reference, "\"2\"", "{\"title\": \"Clearer title\"}");

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.Status);
        Assert.Equal(Problems + "ticket/precondition-required", missing.Type);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.Status);
        Assert.Equal(Problems + "ticket/modified", stale.Type);
        Assert.Equal("\"3\"", stale.ETag);
        await AssertUnchanged(ticket.Id, 3);
    }

    [Fact]
    public async Task ParallelEditsOfOneVersionWriteOnceAndRefuseOnlyADifferentValue()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var csrf = await _http.PrimeCsrf();
        const int editors = 6;
        static string TitleOf(int i) => i % 2 == 0 ? "Export fails" : "Import fails";

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, editors).Select<int, Func<Task<Reply>>>(
                i => () => Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"title\": \"{TitleOf(i)}\"}}", csrf)));

        var stored = (await Row(ticket.Id)).Title;
        for (var i = 0; i < editors; i++)
        {
            var response = responses[i];
            Assert.Equal(TitleOf(i) == stored ? HttpStatusCode.OK : HttpStatusCode.PreconditionFailed, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        }

        Assert.Equal(1, (await Row(ticket.Id)).Version);
        Assert.Single(await Audits(ticket.Id));
    }

    [Fact]
    public async Task ClosedTicketIsAConflictForTheAuthorAndSupportAlike()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Version(2).Insert();

        foreach (var session in new[] { _authorSession, _supportSession })
        {
            var response = await Patch(session, ticket.Reference, "\"2\"", "{\"title\": \"Clearer title\"}");

            Assert.Equal(HttpStatusCode.Conflict, response.Status);
            Assert.Equal(Problems + "ticket/closed", response.Type);
        }

        await AssertUnchanged(ticket.Id, 2);
    }

    [Fact]
    public async Task SupportEditsATicketInProgressAndTheHistoryKeepsThePreviousText()
    {
        var ticket = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Description("It is broken.").Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"description\": \"Saving a board with 600 tasks times out.\"}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var details = await _http.Get(_authorSession, "/api/tickets/" + ticket.Reference);
        var last = details.List("history")[^1];
        Assert.Equal("DESCRIPTION", last.GetProperty("field").GetString());
        Assert.Equal("It is broken.", last.GetProperty("oldValue").GetString());
        Assert.Equal("Saving a board with 600 tasks times out.", last.GetProperty("newValue").GetString());
    }

    private Task<Reply> Patch(string session, string reference, string? ifMatch, string json, CsrfPair? csrf = null) =>
        _http.Send(HttpMethod.Patch, "/api/tickets/" + reference, session, json, ifMatch, csrf: csrf);

    private async Task AssertUnchanged(Guid ticketId, long version)
    {
        Assert.Equal(version, (await Row(ticketId)).Version);
        Assert.Empty(await Audits(ticketId));
    }

    private Task<TicketRow> Row(Guid ticketId) =>
        factory.DataSource.One(
            "SELECT title, description, version, updated_at FROM ticket WHERE id = @id",
            new { id = ticketId },
            row => new TicketRow(row.Text("title")!, row.Text("description")!, row.Long("version"), row.Time("updated_at")));

    private Task<List<StoredAudit>> Audits(Guid ticketId) =>
        factory.DataSource.Query(
            "SELECT actor_id, changed_at, field, old_value, new_value FROM ticket_audit_entry WHERE ticket_id = @ticketId",
            new { ticketId },
            row => new StoredAudit(row.Id("actor_id"), row.Time("changed_at"), row.Text("field")!, row.Text("old_value"), row.Text("new_value")));

    private sealed record TicketRow(string Title, string Description, long Version, DateTime UpdatedAt);

    private sealed record StoredAudit(Guid ActorId, DateTime ChangedAt, string Field, string? OldValue, string? NewValue);
}
