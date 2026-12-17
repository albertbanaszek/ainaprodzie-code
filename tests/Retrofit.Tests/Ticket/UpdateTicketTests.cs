using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `PATCH /api/tickets/{reference}` over the real server with real commits: merge-patch semantics, the team and assignee
/// rules, one audit entry per changed field, the `If-Match` rules and a race between edits of one version. Bodies are sent as
/// raw JSON, so absent and `null` fields are exactly what the test writes.
[Collection("retrofit")]
public sealed class UpdateTicketTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _author;
    private Guid _firstLine;
    private Guid _secondLine;
    private Guid _support;
    private Guid _colleague;
    private Guid _specialist;
    private string _customerSession = null!;
    private string _supportSession = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        var organization = await _fixtures.Organization();
        _author = await _fixtures.Customer(organization);
        _firstLine = await _fixtures.Team();
        _secondLine = await _fixtures.Team();
        _support = await _fixtures.Support(_firstLine);
        _colleague = await _fixtures.Support(_firstLine);
        _specialist = await _fixtures.Support(_secondLine);
        _customerSession = await _http.Login(_author);
        _supportSession = await _http.Login(_support);
    }

    [Fact]
    public async Task CustomerIsForbidden()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Patch(_customerSession, ticket.Reference, "\"0\"", "{\"priority\": \"HIGH\"}");

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(Problems + "ticket/forbidden", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task CustomerOfAnotherOrganizationGetsNotFound()
    {
        var ticket = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        var response = await Patch(_customerSession, ticket.Reference, "\"0\"", "{\"priority\": \"HIGH\"}");

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal(Problems + "ticket/not-found", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task EveryChangedFieldIsAuditedWithNamesAndTheVersionMovesOnce()
    {
        var ticket = await _fixtures.Ticket(_author).Category("BUG").Team(_firstLine).Assignee(_colleague)
            .UpdatedAgo(TimeSpan.FromMinutes(30)).Insert();

        var response = await Patch(
            _supportSession, ticket.Reference, "\"0\"",
            $"{{\"status\": \"IN_PROGRESS\", \"priority\": \"HIGH\", \"category\": \"QUESTION\", \"teamId\": \"{_secondLine}\", \"assigneeId\": \"{_specialist}\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal(1, response["version"].GetInt64());
        var row = await Row(ticket.Id);
        Assert.Equal(new TicketRow("IN_PROGRESS", "HIGH", "QUESTION", _secondLine, _specialist, 1, row.UpdatedAt), row);
        Assert.True(row.UpdatedAt > DateTime.UtcNow - TimeSpan.FromMinutes(1));
        SameItems(
            [
                new StoredAudit(_support, row.UpdatedAt, "STATUS", "NEW", "IN_PROGRESS"),
                new StoredAudit(_support, row.UpdatedAt, "PRIORITY", "NORMAL", "HIGH"),
                new StoredAudit(_support, row.UpdatedAt, "CATEGORY", "BUG", "QUESTION"),
                new StoredAudit(_support, row.UpdatedAt, "TEAM", await _fixtures.TeamName(_firstLine), await _fixtures.TeamName(_secondLine)),
                new StoredAudit(_support, row.UpdatedAt, "ASSIGNEE", await _fixtures.DisplayName(_colleague), await _fixtures.DisplayName(_specialist)),
            ],
            await Audits(ticket.Id));
    }

    [Fact]
    public async Task UnchangedFieldsWriteNothing()
    {
        var ticket = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Team(_firstLine).Assignee(_colleague).Version(2).Insert();

        var response = await Patch(
            _supportSession, ticket.Reference, "\"2\"",
            $"{{\"status\": \"IN_PROGRESS\", \"priority\": \"LOW\", \"teamId\": \"{_firstLine}\", \"assigneeId\": \"{_colleague}\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"3\"", response.ETag);
        Assert.Equal(3, (await Row(ticket.Id)).Version);
        Assert.Equal([("PRIORITY", "NORMAL", "LOW")], (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task EmptyAndNoOpPatchesKeepTheVersionAndUpdatedAt()
    {
        var ticket = await _fixtures.Ticket(_author).Category("BUG").Team(_firstLine).Assignee(_colleague).Version(5)
            .UpdatedAgo(TimeSpan.FromMinutes(30)).Insert();
        var before = await Row(ticket.Id);

        var empty = await Patch(_supportSession, ticket.Reference, "\"5\"", "{}");
        var noOp = await Patch(
            _supportSession, ticket.Reference, "\"5\"",
            $"{{\"status\": \"NEW\", \"priority\": \"NORMAL\", \"category\": \"BUG\", \"teamId\": \"{_firstLine}\", \"assigneeId\": \"{_colleague}\", \"unknownProperty\": [1, 2]}}");

        foreach (var response in new[] { empty, noOp })
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"5\"", response.ETag);
            Assert.Equal(5, response["version"].GetInt64());
        }

        Assert.Equal(before, await Row(ticket.Id));
        Assert.Empty(await Audits(ticket.Id));
    }

    [Fact]
    public async Task NoOpPatchSucceedsWhateverTheTag()
    {
        var ticket = await _fixtures.Ticket(_author).Version(5).Insert();

        foreach (var ifMatch in new string?[] { "\"4\"", "*", null })
        {
            var response = await Patch(_supportSession, ticket.Reference, ifMatch, "{\"priority\": \"NORMAL\"}");

            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"5\"", response.ETag);
        }

        await AssertUnchanged(ticket.Id, 5);
    }

    [Fact]
    public async Task RetryAfterASuccessfulEditAnswersTheTicketWithoutAnotherAudit()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var first = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"IN_PROGRESS\"}");
        var retry = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"IN_PROGRESS\"}");

        foreach (var response in new[] { first, retry })
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        }

        Assert.Equal(1, (await Row(ticket.Id)).Version);
        Assert.Equal(["STATUS"], (await Audits(ticket.Id)).Select(audit => audit.Field));
    }

    [Fact]
    public async Task EditFromTheSameStaleReadAskingForADifferentValueIsModified()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"IN_PROGRESS\"}");

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"WAITING_FOR_CUSTOMER\"}");

        Modified(response, "\"1\"");
        Assert.Equal("IN_PROGRESS", (await Row(ticket.Id)).Status);
        Assert.Single(await Audits(ticket.Id));
    }

    [Fact]
    public async Task NoOpPatchOnAClosedTicketAnswersIt()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Version(2).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"1\"", "{\"priority\": \"NORMAL\"}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"2\"", response.ETag);
        Assert.Equal("CLOSED", (await Row(ticket.Id)).Status);
        await AssertUnchanged(ticket.Id, 2);
    }

    [Fact]
    public async Task CustomerIsForbiddenEvenFromANoOp()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Patch(_customerSession, ticket.Reference, "\"0\"", "{}");

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task NullClearsCategoryAndTeamWithItsAssigneeWhileAbsentFieldsStay()
    {
        var ticket = await _fixtures.Ticket(_author).Priority("HIGH").Category("BUG").Team(_firstLine).Assignee(_colleague).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"category\": null, \"teamId\": null}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var row = await Row(ticket.Id);
        Assert.Equal(new TicketRow("NEW", "HIGH", null, null, null, 1, row.UpdatedAt), row);
        SameItems(
            [
                ("CATEGORY", "BUG", (string?)null),
                ("TEAM", await _fixtures.TeamName(_firstLine), null),
                ("ASSIGNEE", await _fixtures.DisplayName(_colleague), null),
            ],
            (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task NullAssigneeUnassignsAndKeepsTheTeam()
    {
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Assignee(_colleague).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"assigneeId\": null}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var row = await Row(ticket.Id);
        Assert.Equal(_firstLine, row.TeamId);
        Assert.Null(row.AssigneeId);
        Assert.Equal(
            [("ASSIGNEE", await _fixtures.DisplayName(_colleague), (string?)null)],
            (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task ReassigningToANamesakeOfTheAssigneeIsAuditedWithOneNameTwice()
    {
        var namesake = await _fixtures.Namesake(_colleague, _firstLine);
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Assignee(_colleague).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"assigneeId\": \"{namesake}\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(namesake, (await Row(ticket.Id)).AssigneeId);
        var name = await _fixtures.DisplayName(_colleague);
        Assert.Equal([("ASSIGNEE", name, name)], (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task ClosedStatusIsRefused()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"CLOSED\"}");

        Validation(response, "status", "status.closed");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task StatusMovesOnlyAlongTheLifecycle()
    {
        var started = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Insert();
        var resolved = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Insert();

        Validation(await Patch(_supportSession, started.Reference, "\"0\"", "{\"status\": \"NEW\"}"), "status", "status.not-allowed");
        Validation(await Patch(_supportSession, resolved.Reference, "\"0\"", "{\"status\": \"WAITING_FOR_CUSTOMER\"}"), "status", "status.not-allowed");
        await AssertUnchanged(started.Id, 0);
        await AssertUnchanged(resolved.Id, 0);
    }

    [Fact]
    public async Task ResolvingNeedsAResolution()
    {
        var ticket = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Insert();

        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"RESOLVED\"}"), "resolution", "field.required");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"RESOLVED\", \"resolution\": \" \"}"), "resolution", "field.required");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task ResolvingStoresAndAuditsTheResolution()
    {
        var ticket = await _fixtures.Ticket(_author).Status("WAITING_FOR_CUSTOMER").Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"RESOLVED\", \"resolution\": \"Fixed in 2.3\"}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("Fixed in 2.3", response["resolution"].GetString());
        var row = await Row(ticket.Id);
        Assert.Equal("RESOLVED", row.Status);
        Assert.Equal(1, row.Version);
        SameItems(
            [
                new StoredAudit(_support, row.UpdatedAt, "STATUS", "WAITING_FOR_CUSTOMER", "RESOLVED"),
                new StoredAudit(_support, row.UpdatedAt, "RESOLUTION", null, "Fixed in 2.3"),
            ],
            await Audits(ticket.Id));
    }

    [Fact]
    public async Task ReopenedTicketIsResolvedAgainWithItsStoredResolution()
    {
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Insert();

        var reopened = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": \"IN_PROGRESS\"}");
        var response = await Patch(_supportSession, ticket.Reference, "\"1\"", "{\"status\": \"RESOLVED\"}");

        Assert.Equal("Fixed", reopened["resolution"].GetString());
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("Fixed", response["resolution"].GetString());
        Assert.Equal(["STATUS", "STATUS"], (await Audits(ticket.Id)).Select(audit => audit.Field));
    }

    [Fact]
    public async Task ResolutionIsTakenOnlyByAResolvedTicket()
    {
        var open = await _fixtures.Ticket(_author).Status("IN_PROGRESS").Insert();
        var resolved = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Insert();

        Validation(await Patch(_supportSession, open.Reference, "\"0\"", "{\"resolution\": \"Fixed\"}"), "resolution", "resolution.not-resolved");
        Validation(await Patch(_supportSession, resolved.Reference, "\"0\"", "{\"resolution\": null}"), "resolution", "field.required");
        Validation(await Patch(_supportSession, resolved.Reference, "\"0\"", "{\"resolution\": \"Nul \\u0000 here\"}"), "resolution", "field.invalid");
        Validation(await Patch(_supportSession, resolved.Reference, "\"0\"", $"{{\"resolution\": \"{new string('r', 2_001)}\"}}"), "resolution", "field.too-long");
        await AssertUnchanged(open.Id, 0);
        await AssertUnchanged(resolved.Id, 0);
    }

    [Fact]
    public async Task NullStatusOrPriorityIsRequired()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"status\": null}"), "status", "field.required");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"priority\": null}"), "priority", "field.required");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"priority\": \"SOON\"}"), "priority", "priority.unknown");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task WrongJsonTypesAreMalformed()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        foreach (var body in new[]
        {
            "{\"teamId\": \"not-a-uuid\"}", "{\"assigneeId\": 7}", "{\"status\": 5}", "{\"priority\": {}}",
            "{\"category\": [\"BUG\"]}", "[]", "null",
        })
        {
            Malformed(await Patch(_supportSession, ticket.Reference, "\"0\"", body));
        }

        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task WrongJsonTypesAreMalformedBeforeTheTicketIsLookedUp()
    {
        var hidden = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        Malformed(await Patch(_customerSession, hidden.Reference, "\"0\"", "{\"teamId\": \"not-a-uuid\"}"));
        Malformed(await Patch(_supportSession, "RET-999999999", "\"0\"", "{\"teamId\": \"not-a-uuid\"}"));
    }

    [Fact]
    public async Task UnknownTeamAndAssigneeAreRefused()
    {
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Insert();

        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"teamId\": \"{Guid.NewGuid()}\"}}"), "teamId", "teamId.unknown");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"assigneeId\": \"{Guid.NewGuid()}\"}}"), "assigneeId", "assigneeId.unknown");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"assigneeId\": \"{_author}\"}}"), "assigneeId", "assigneeId.unknown");
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task AssigneeMustBeAnEnabledMemberOfTheResultingTeam()
    {
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Insert();
        var untriaged = await _fixtures.Ticket(_author).Insert();
        var disabled = await _fixtures.DisabledSupport(_firstLine);

        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"assigneeId\": \"{_specialist}\"}}"), "assigneeId", "assigneeId.not-in-team");
        Validation(await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"assigneeId\": \"{disabled}\"}}"), "assigneeId", "assigneeId.not-in-team");
        Validation(
            await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"teamId\": \"{_secondLine}\", \"assigneeId\": \"{_colleague}\"}}"),
            "assigneeId", "assigneeId.not-in-team");
        Validation(await Patch(_supportSession, untriaged.Reference, "\"0\"", $"{{\"assigneeId\": \"{_colleague}\"}}"), "assigneeId", "assigneeId.not-in-team");
        await AssertUnchanged(ticket.Id, 0);
        await AssertUnchanged(untriaged.Id, 0);

        var moved = await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"teamId\": \"{_secondLine}\", \"assigneeId\": \"{_specialist}\"}}");
        Assert.Equal(HttpStatusCode.OK, moved.Status);
        Assert.Equal(_specialist, (await Row(ticket.Id)).AssigneeId);
    }

    [Fact]
    public async Task TeamChangeWithoutAnAssigneeClearsTheAssignee()
    {
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Assignee(_colleague).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"teamId\": \"{_secondLine}\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var row = await Row(ticket.Id);
        Assert.Equal(_secondLine, row.TeamId);
        Assert.Null(row.AssigneeId);
        SameItems(
            [
                ("TEAM", await _fixtures.TeamName(_firstLine), (string?)await _fixtures.TeamName(_secondLine)),
                ("ASSIGNEE", await _fixtures.DisplayName(_colleague), null),
            ],
            (await Audits(ticket.Id)).Select(audit => (audit.Field, audit.OldValue, audit.NewValue)));
    }

    [Fact]
    public async Task DisabledStoredAssigneeStaysOnAnEditThatDoesNotNameAnAssignee()
    {
        var disabled = await _fixtures.DisabledSupport(_firstLine);
        var ticket = await _fixtures.Ticket(_author).Team(_firstLine).Assignee(disabled).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"0\"", "{\"priority\": \"CRITICAL\"}");
        var resent = await Patch(_supportSession, ticket.Reference, "\"1\"", $"{{\"assigneeId\": \"{disabled}\"}}");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(HttpStatusCode.OK, resent.Status);
        Assert.Equal("\"1\"", resent.ETag);
        var row = await Row(ticket.Id);
        Assert.Equal("CRITICAL", row.Priority);
        Assert.Equal(disabled, row.AssigneeId);
        Assert.Equal(["PRIORITY"], (await Audits(ticket.Id)).Select(audit => audit.Field));
    }

    [Fact]
    public async Task ClosedTicketIsAConflict()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Version(2).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"2\"", "{\"priority\": \"HIGH\"}");

        Assert.Equal(HttpStatusCode.Conflict, response.Status);
        Assert.Equal(Problems + "ticket/closed", response.Type);
        Assert.Equal(2, (await Row(ticket.Id)).Version);
        Assert.Empty(await Audits(ticket.Id));
    }

    [Fact]
    public async Task StatusChangeOnAClosedTicketIsAConflictRatherThanAnInvalidMove()
    {
        var ticket = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Version(2).Insert();

        foreach (var body in new[] { "{\"status\": \"IN_PROGRESS\"}", "{\"status\": \"RESOLVED\", \"resolution\": \"Done\"}" })
        {
            var response = await Patch(_supportSession, ticket.Reference, "\"2\"", body);

            Assert.Equal(HttpStatusCode.Conflict, response.Status);
            Assert.Equal(Problems + "ticket/closed", response.Type);
        }

        await AssertUnchanged(ticket.Id, 2);
    }

    [Fact]
    public async Task StaleStatusChangeAnswersModifiedRatherThanAnInvalidMove()
    {
        // Read at version 1 while NEW; someone has since resolved it.
        var ticket = await _fixtures.Ticket(_author).Status("RESOLVED").Resolution("Fixed").Version(2).Insert();

        Modified(await Patch(_supportSession, ticket.Reference, "\"1\"", "{\"status\": \"WAITING_FOR_CUSTOMER\"}"), "\"2\"");
        Modified(await Patch(_supportSession, ticket.Reference, "\"1\"", "{\"status\": \"NEW\"}"), "\"2\"");
        await AssertUnchanged(ticket.Id, 2);
    }

    [Fact]
    public async Task MissingIfMatchIsRequired()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        var response = await Patch(_supportSession, ticket.Reference, null, "{\"priority\": \"HIGH\"}");

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.Status);
        Assert.Equal(Problems + "ticket/precondition-required", response.Type);
        await AssertUnchanged(ticket.Id, 0);
    }

    [Fact]
    public async Task StaleIfMatchAnswersWithTheCurrentTag()
    {
        var ticket = await _fixtures.Ticket(_author).Version(3).Insert();

        var response = await Patch(_supportSession, ticket.Reference, "\"2\"", "{\"priority\": \"HIGH\"}");

        Modified(response, "\"3\"");
        await AssertUnchanged(ticket.Id, 3);
    }

    [Fact]
    public async Task ParallelPatchesOnOneVersionWriteOnceAndRefuseOnlyADifferentValue()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var csrf = await _http.PrimeCsrf();
        const int editors = 6;
        static string PriorityOf(int i) => i % 2 == 0 ? "HIGH" : "LOW";

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, editors).Select<int, Func<Task<Reply>>>(
                i => () => Patch(_supportSession, ticket.Reference, "\"0\"", $"{{\"priority\": \"{PriorityOf(i)}\"}}", csrf)));

        var stored = (await Row(ticket.Id)).Priority;
        for (var i = 0; i < editors; i++)
        {
            if (PriorityOf(i) == stored)
            {
                Assert.Equal(HttpStatusCode.OK, responses[i].Status);
                Assert.Equal("\"1\"", responses[i].ETag);
            }
            else
            {
                Modified(responses[i], "\"1\"");
            }
        }

        Assert.Equal(1, (await Row(ticket.Id)).Version);
        Assert.Single(await Audits(ticket.Id));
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
            "SELECT status, priority, category, team_id, assignee_id, version, updated_at FROM ticket WHERE id = @id",
            new { id = ticketId },
            row => new TicketRow(
                row.Text("status")!, row.Text("priority")!, row.Text("category"), row.IdOrNull("team_id"), row.IdOrNull("assignee_id"),
                row.Long("version"), row.Time("updated_at")));

    private Task<List<StoredAudit>> Audits(Guid ticketId) =>
        factory.DataSource.Query(
            "SELECT actor_id, changed_at, field, old_value, new_value FROM ticket_audit_entry WHERE ticket_id = @ticketId",
            new { ticketId },
            row => new StoredAudit(row.Id("actor_id"), row.Time("changed_at"), row.Text("field")!, row.Text("old_value"), row.Text("new_value")));

    private sealed record TicketRow(string Status, string Priority, string? Category, Guid? TeamId, Guid? AssigneeId, long Version, DateTime UpdatedAt);

    private sealed record StoredAudit(Guid ActorId, DateTime ChangedAt, string Field, string? OldValue, string? NewValue);
}
