using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `POST /api/tickets/{reference}/comments` over the real server with real commits: the version, `updated_at` and
/// `first_response_at` rules, who may comment where, and the `Idempotency-Key` replay and reuse rules.
[Collection("retrofit")]
public sealed class TicketCommentTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _customer;
    private Guid _support;
    private string _customerSession = null!;
    private string _supportSession = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        var organization = await _fixtures.Organization();
        _customer = await _fixtures.Customer(organization);
        _support = await _fixtures.Support(await _fixtures.Team());
        _customerSession = await _http.Login(_customer);
        _supportSession = await _http.Login(_support);
    }

    [Fact]
    public async Task CustomerCommentBumpsTheVersionAndUpdatedAt()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        var response = await Comment(_customerSession, ticket.Reference, new { body = "  Still broken\n" });

        Assert.Equal(HttpStatusCode.Created, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Null(response.Location);
        Assert.Equal(1, response["version"].GetInt64());
        var comments = await Comments(ticket.Id);
        var stored = Assert.Single(comments);
        Assert.Equal("  Still broken\n", stored.Body);
        Assert.False(stored.Internal);
        Assert.Equal(_customer, stored.AuthorId);
        var row = await Row(ticket.Id);
        Assert.Equal(1, row.Version);
        Assert.Equal(comments[0].CreatedAt, row.UpdatedAt);
        Assert.Null(row.FirstResponseAt);
        Assert.Equal(0, await AuditRows(ticket.Id));
    }

    [Fact]
    public async Task FirstSupportPublicReplySetsFirstResponseOnce()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        Assert.Equal(HttpStatusCode.Created, (await Comment(_supportSession, ticket.Reference, new { body = "Looking", @internal = true })).Status);
        Assert.Null((await Row(ticket.Id)).FirstResponseAt);
        await Comment(_supportSession, ticket.Reference, new { body = "First reply" });
        var firstReply = (await Comments(ticket.Id)).Last().CreatedAt;
        var second = await Comment(_supportSession, ticket.Reference, new { body = "Second reply", @internal = false });

        Assert.Equal(HttpStatusCode.Created, second.Status);
        Assert.Equal("\"3\"", second.ETag);
        var row = await Row(ticket.Id);
        Assert.Equal(firstReply, row.FirstResponseAt);
        Assert.Equal((await Comments(ticket.Id)).Last().CreatedAt, row.UpdatedAt);
        Assert.Equal(3, row.Version);
    }

    [Fact]
    public async Task FirstSupportPublicReplyTakesUpANewTicket()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        await Comment(_supportSession, ticket.Reference, new { body = "Looking", @internal = true });
        Assert.Equal("NEW", await Status(ticket.Id));
        await Comment(_supportSession, ticket.Reference, new { body = "First reply" });

        Assert.Equal("IN_PROGRESS", await Status(ticket.Id));
        Assert.Equal(
            [new StatusAudit(_support, (await Comments(ticket.Id)).Last().CreatedAt, "NEW", "IN_PROGRESS")],
            await StatusAudits(ticket.Id));
    }

    [Fact]
    public async Task CustomerCommentHandsAWaitingOrResolvedTicketBackToSupport()
    {
        foreach (var waiting in new[] { "WAITING_FOR_CUSTOMER", "RESOLVED" })
        {
            var ticket = await _fixtures.Ticket(_customer).Status(waiting).Insert();

            var response = await Comment(_customerSession, ticket.Reference, new { body = "Here you go" });

            Assert.Equal(HttpStatusCode.Created, response.Status);
            Assert.Equal(1, (await Row(ticket.Id)).Version);
            Assert.Equal("IN_PROGRESS", await Status(ticket.Id));
            Assert.Equal(
                [new StatusAudit(_customer, (await Comments(ticket.Id)).Last().CreatedAt, waiting, "IN_PROGRESS")],
                await StatusAudits(ticket.Id));
        }
    }

    [Fact]
    public async Task OtherCommentsKeepTheStatus()
    {
        foreach (var status in new[] { "NEW", "IN_PROGRESS" })
        {
            var ticket = await _fixtures.Ticket(_customer).Status(status).Insert();
            await Comment(_customerSession, ticket.Reference, new { body = "Any news?" });
            Assert.Equal(status, await Status(ticket.Id));
            Assert.Equal(0, await AuditRows(ticket.Id));
        }

        foreach (var status in new[] { "IN_PROGRESS", "WAITING_FOR_CUSTOMER", "RESOLVED" })
        {
            var ticket = await _fixtures.Ticket(_customer).Status(status).Insert();
            await Comment(_supportSession, ticket.Reference, new { body = "Still on it" });
            Assert.Equal(status, await Status(ticket.Id));
            Assert.Equal(0, await AuditRows(ticket.Id));
        }
    }

    [Fact]
    public async Task CustomerMayNotAddAnInternalNote()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        var response = await Comment(_customerSession, ticket.Reference, new { body = "Secret", @internal = true });

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal(Problems + "ticket/forbidden", response.Type);
        Assert.Empty(await Comments(ticket.Id));
        Assert.Equal(0, (await Row(ticket.Id)).Version);
    }

    [Fact]
    public async Task TicketOfAnotherOrganizationIsNotFound()
    {
        var stranger = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(stranger).Insert();

        var response = await Comment(_customerSession, ticket.Reference, new { body = "Hello" });

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal(Problems + "ticket/not-found", response.Type);
        Assert.Empty(await Comments(ticket.Id));
    }

    [Fact]
    public async Task CustomerNoteOnAnotherOrganizationsTicketIsNotFoundRatherThanForbidden()
    {
        var ticket = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        var response = await Comment(_customerSession, ticket.Reference, new { body = "Secret", @internal = true });

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal(Problems + "ticket/not-found", response.Type);
        Assert.Empty(await Comments(ticket.Id));
    }

    [Fact]
    public async Task CustomerMayNotCommentOnAClosedTicket()
    {
        var ticket = await _fixtures.Ticket(_customer).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();

        var response = await Comment(_customerSession, ticket.Reference, new { body = "Reopen please" });

        Assert.Equal(HttpStatusCode.Conflict, response.Status);
        Assert.Equal(Problems + "ticket/closed", response.Type);
        Assert.Empty(await Comments(ticket.Id));
        Assert.Equal(0, (await Row(ticket.Id)).Version);
    }

    [Fact]
    public async Task SupportMayCommentAndAddNotesOnAClosedTicket()
    {
        var ticket = await _fixtures.Ticket(_customer).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();

        var publicReply = await Comment(_supportSession, ticket.Reference, new { body = "For the record" });
        var note = await Comment(_supportSession, ticket.Reference, new { body = "Root cause", @internal = true });

        Assert.Equal(HttpStatusCode.Created, publicReply.Status);
        Assert.Equal(HttpStatusCode.Created, note.Status);
        Assert.Equal("\"2\"", note.ETag);
        Assert.Equal([false, true], (await Comments(ticket.Id)).Select(comment => comment.Internal));
    }

    /// A ticket closed without a first response keeps the waiting time and SLA it closed with (ADR 0004).
    [Fact]
    public async Task SupportReplyOnAClosedTicketIsNoFirstResponse()
    {
        var ticket = await _fixtures.Ticket(_customer).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();

        var response = await Comment(_supportSession, ticket.Reference, new { body = "For the record" });

        Assert.Equal(HttpStatusCode.Created, response.Status);
        Assert.Null((await Row(ticket.Id)).FirstResponseAt);
    }

    [Fact]
    public async Task ParallelSupportFirstRepliesKeepTheEarliestAndLoseNoBump()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();
        var colleague = await _http.Login(await _fixtures.Support(await _fixtures.Team()));
        var csrf = await _http.PrimeCsrf();
        const int replies = 6;

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, replies).Select<int, Func<Task<Reply>>>(
                i => () => Comment(i % 2 == 0 ? _supportSession : colleague, ticket.Reference, new { body = "Reply " + i }, null, csrf)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.Status));
        var comments = await Comments(ticket.Id);
        Assert.Equal(replies, comments.Count);
        var row = await Row(ticket.Id);
        Assert.Equal(replies, row.Version);
        Assert.Equal(comments.Min(comment => comment.CreatedAt), row.FirstResponseAt);
        Assert.Equal(comments.Max(comment => comment.CreatedAt), row.UpdatedAt);
    }

    [Fact]
    public async Task SameKeyAndRequestReplaysWithTheCurrentTicket()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();
        var key = Guid.NewGuid().ToString();
        await Comment(_customerSession, ticket.Reference, new { body = "Once" }, key);
        await Comment(_supportSession, ticket.Reference, new { body = "Answer" });

        var replay = await Comment(_customerSession, ticket.Reference.ToLowerInvariant(), new { body = "Once", @internal = false }, key);

        Assert.Equal(HttpStatusCode.Created, replay.Status);
        Assert.Equal("\"2\"", replay.ETag);
        Assert.Equal(["Once", "Answer"], (await Comments(ticket.Id)).Select(comment => comment.Body));
        Assert.Equal(2, (await Row(ticket.Id)).Version);
        Assert.Equal(201, await StoredStatus(_customer, key));
    }

    [Fact]
    public async Task ParallelDuplicatesWithOneKeyAddOneComment()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();
        var key = Guid.NewGuid().ToString();
        var csrf = await _http.PrimeCsrf();

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, 6).Select<int, Func<Task<Reply>>>(
                _ => () => Comment(_customerSession, ticket.Reference, new { body = "Only once" }, key, csrf)));

        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.Created, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        });
        Assert.Equal("Only once", Assert.Single(await Comments(ticket.Id)).Body);
        Assert.Equal(1, (await Row(ticket.Id)).Version);
        Assert.Equal(201, await StoredStatus(_customer, key));
    }

    [Fact]
    public async Task MalformedIdempotencyKeyIsRefused()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        Validation(await Comment(_customerSession, ticket.Reference, new { body = "Keyed" }, "two words"), "Idempotency-Key", "idempotencyKey.invalid");
        Assert.Empty(await Comments(ticket.Id));
        Assert.Equal(0, (await Row(ticket.Id)).Version);
    }

    [Fact]
    public async Task SameKeyOnAnotherTicketIsRefused()
    {
        var first = await _fixtures.Ticket(_customer).Insert();
        var second = await _fixtures.Ticket(_customer).Insert();
        var key = Guid.NewGuid().ToString();
        await Comment(_customerSession, first.Reference, new { body = "Same words" }, key);

        var response = await Comment(_customerSession, second.Reference, new { body = "Same words" }, key);

        KeyReused(response);
        Assert.Empty(await Comments(second.Id));
        Assert.Equal(0, (await Row(second.Id)).Version);
    }

    [Fact]
    public async Task KeyUsedBeforeForCreateIsRefused()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();
        var key = Guid.NewGuid().ToString();
        var created = await _http.Send(HttpMethod.Post, "/api/tickets", _customerSession, TicketHttp.Json(new { title = "Keyed" }), idempotencyKey: key);
        Assert.Equal(HttpStatusCode.Created, created.Status);

        var response = await Comment(_customerSession, ticket.Reference, new { body = "Keyed" }, key);

        KeyReused(response);
        Assert.Empty(await Comments(ticket.Id));
    }

    [Fact]
    public async Task CommentReplayedAfterTheTicketClosedSucceeds()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();
        var key = Guid.NewGuid().ToString();
        await Comment(_customerSession, ticket.Reference, new { body = "Before closing" }, key);
        await factory.DataSource.Execute(
            "UPDATE ticket SET status = 'CLOSED', closed_at = now(), version = version + 1 WHERE id = @id", new { id = ticket.Id });

        var replay = await Comment(_customerSession, ticket.Reference, new { body = "Before closing" }, key);

        Assert.Equal(HttpStatusCode.Created, replay.Status);
        Assert.Equal("\"2\"", replay.ETag);
        Assert.Single(await Comments(ticket.Id));
    }

    [Fact]
    public async Task RetryAfterAConflictIsEvaluatedAfresh()
    {
        var ticket = await _fixtures.Ticket(_customer).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();
        var key = Guid.NewGuid().ToString();

        var refused = await Comment(_customerSession, ticket.Reference, new { body = "Hello?" }, key);

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal(0, await KeyRows(_customer, key));
        await factory.DataSource.Execute("UPDATE ticket SET status = 'IN_PROGRESS', closed_at = NULL WHERE id = @id", new { id = ticket.Id });
        var retried = await Comment(_customerSession, ticket.Reference, new { body = "Hello?" }, key);
        Assert.Equal(HttpStatusCode.Created, retried.Status);
        Assert.Equal(201, await StoredStatus(_customer, key));
        Assert.Single(await Comments(ticket.Id));
    }

    [Fact]
    public async Task BodyIsRequired()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        Validation(await Comment(_customerSession, ticket.Reference, new { body = " \n " }), "body", "field.required");
        Validation(await Comment(_customerSession, ticket.Reference, new { @internal = false }), "body", "field.required");
        Assert.Empty(await Comments(ticket.Id));
    }

    [Fact]
    public async Task BodyOverTenThousandCharactersIsTooLong()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        Validation(await Comment(_customerSession, ticket.Reference, new { body = new string('b', 10_001) }), "body", "field.too-long");
        Assert.Equal(HttpStatusCode.Created, (await Comment(_customerSession, ticket.Reference, new { body = new string('b', 10_000) })).Status);
    }

    [Fact]
    public async Task NulCharacterInBodyIsInvalid()
    {
        var ticket = await _fixtures.Ticket(_customer).Insert();

        Validation(await Comment(_customerSession, ticket.Reference, new { body = "Nul \u0000 here" }), "body", "field.invalid");
        Assert.Empty(await Comments(ticket.Id));
    }

    private Task<Reply> Comment(string session, string reference, object body, string? key = null, CsrfPair? csrf = null) =>
        _http.Send(HttpMethod.Post, $"/api/tickets/{reference}/comments", session, TicketHttp.Json(body), idempotencyKey: key, csrf: csrf);

    private Task<List<StoredComment>> Comments(Guid ticketId) =>
        factory.DataSource.Query(
            "SELECT author_id, internal, body, created_at FROM ticket_comment WHERE ticket_id = @ticketId ORDER BY created_at, id",
            new { ticketId },
            row => new StoredComment(row.Id("author_id"), row.Flag("internal"), row.Text("body")!, row.Time("created_at")));

    private Task<TicketRow> Row(Guid ticketId) =>
        factory.DataSource.One(
            "SELECT version, updated_at, first_response_at FROM ticket WHERE id = @id",
            new { id = ticketId },
            row => new TicketRow(row.Long("version"), row.Time("updated_at"), row.TimeOrNull("first_response_at")));

    private Task<string> Status(Guid ticketId) => factory.Scalar<string>("SELECT status FROM ticket WHERE id = @id", new { id = ticketId });

    private Task<List<StatusAudit>> StatusAudits(Guid ticketId) =>
        factory.DataSource.Query(
            "SELECT actor_id, changed_at, old_value, new_value FROM ticket_audit_entry WHERE ticket_id = @ticketId AND field = 'STATUS'",
            new { ticketId },
            row => new StatusAudit(row.Id("actor_id"), row.Time("changed_at"), row.Text("old_value")!, row.Text("new_value")!));

    private Task<long> AuditRows(Guid ticketId) =>
        factory.DataSource.Count("SELECT count(*) FROM ticket_audit_entry WHERE ticket_id = @ticketId", new { ticketId });

    private Task<long> KeyRows(Guid userId, string key) =>
        factory.DataSource.Count("SELECT count(*) FROM idempotency_key WHERE user_id = @userId AND key = @key", new { userId, key });

    private Task<int> StoredStatus(Guid userId, string key) =>
        factory.Scalar<int>("SELECT response_status FROM idempotency_key WHERE user_id = @userId AND key = @key", new { userId, key });

    private sealed record StoredComment(Guid AuthorId, bool Internal, string Body, DateTime CreatedAt);

    private sealed record TicketRow(long Version, DateTime UpdatedAt, DateTime? FirstResponseAt);

    private sealed record StatusAudit(Guid ActorId, DateTime ChangedAt, string OldValue, string NewValue);
}
