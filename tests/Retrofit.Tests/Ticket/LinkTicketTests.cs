using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `PUT` and `DELETE /api/tickets/{reference}/links/{linkedReference}` over the real server with real commits: the stored
/// direction, the side-aware audit entries on both tickets, the version bumps, the writes that change nothing, the refusals
/// and the commands racing on one pair.
[Collection("retrofit")]
public sealed class LinkTicketTests(RetrofitFactory factory) : IAsyncLifetime, IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);
    private Guid _author;
    private Guid _support;
    private string _supportSession = null!;

    public void Dispose() => _http.Dispose();

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        _author = await _fixtures.Customer(await _fixtures.Organization());
        _support = await _fixtures.Support(await _fixtures.Team());
        _supportSession = await _http.Login(_support);
    }

    [Fact]
    public async Task SupportLinksTwoTicketsAsRelatedAndAuditsBothSides()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        var response = await Link(earlier.Reference, later.Reference, "RELATED");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal(1, response["version"].GetInt64());
        var link = Assert.Single(response.List("links"));
        Assert.Equal("RELATED", link.GetProperty("relation").GetString());
        Assert.Equal(later.Reference, link.GetProperty("reference").GetString());
        Assert.Equal([new StoredLink(later.Id, earlier.Id, "RELATED", _support)], await StoredLinks(earlier.Id, later.Id));
        var earlierRow = await Row(earlier.Id);
        var laterRow = await Row(later.Id);
        Assert.Equal(1, earlierRow.Version);
        Assert.Equal(1, laterRow.Version);
        Assert.Equal([new StoredAudit(_support, earlierRow.UpdatedAt, null, "RELATED " + later.Reference)], await Audits(earlier.Id));
        Assert.Equal([new StoredAudit(_support, laterRow.UpdatedAt, null, "RELATED " + earlier.Reference)], await Audits(later.Id));
        Assert.Equal(earlierRow.UpdatedAt, laterRow.UpdatedAt);
    }

    [Fact]
    public async Task PotentialDuplicateFromTheEarlierTicketIsStoredFromTheLaterOne()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        var response = await Link(earlier.Reference, later.Reference, "POTENTIAL_DUPLICATE");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var link = Assert.Single(response.List("links"));
        Assert.Equal("HAS_POTENTIAL_DUPLICATE", link.GetProperty("relation").GetString());
        Assert.Equal(later.Reference, link.GetProperty("reference").GetString());
        Assert.Equal([new StoredLink(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", _support)], await StoredLinks(earlier.Id, later.Id));
        Assert.Equal([(null, "HAS_POTENTIAL_DUPLICATE " + later.Reference)], Values(await Audits(earlier.Id)));
        Assert.Equal([(null, "POTENTIAL_DUPLICATE_OF " + earlier.Reference)], Values(await Audits(later.Id)));
    }

    [Fact]
    public async Task RelinkingWithTheSameTypeChangesNothing()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        var first = await Link(later.Reference, earlier.Reference, "POTENTIAL_DUPLICATE");

        var again = await Link(later.Reference, earlier.Reference, "POTENTIAL_DUPLICATE");
        var fromTheOtherSide = await Link(earlier.Reference, later.Reference, "POTENTIAL_DUPLICATE");

        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(first.ETag, again.ETag);
        Assert.Equal("\"1\"", again.ETag);
        Assert.Equal(HttpStatusCode.OK, fromTheOtherSide.Status);
        Assert.Equal("\"1\"", fromTheOtherSide.ETag);
        Assert.Equal(1, (await Row(earlier.Id)).Version);
        Assert.Equal(1, (await Row(later.Id)).Version);
        Assert.Single(await Audits(earlier.Id));
        Assert.Single(await Audits(later.Id));
        Assert.Single(await StoredLinks(earlier.Id, later.Id));
    }

    [Fact]
    public async Task SwitchingRelatedToPotentialDuplicateSwapsALinkStoredEarlierToLater()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        var creator = await _fixtures.Support(await _fixtures.Team());
        await _fixtures.Link(earlier.Id, later.Id, "RELATED", creator);

        var response = await Link(earlier.Reference, later.Reference, "POTENTIAL_DUPLICATE");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal([new StoredLink(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", creator)], await StoredLinks(earlier.Id, later.Id));
        var earlierRow = await Row(earlier.Id);
        Assert.Equal(1, earlierRow.Version);
        Assert.Equal(1, (await Row(later.Id)).Version);
        Assert.Equal(
            [new StoredAudit(_support, earlierRow.UpdatedAt, "RELATED " + later.Reference, "HAS_POTENTIAL_DUPLICATE " + later.Reference)],
            await Audits(earlier.Id));
        Assert.Equal(
            [new StoredAudit(_support, earlierRow.UpdatedAt, "RELATED " + earlier.Reference, "POTENTIAL_DUPLICATE_OF " + earlier.Reference)],
            await Audits(later.Id));
    }

    [Fact]
    public async Task SwitchingPotentialDuplicateToRelatedAuditsOldToNew()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        await _fixtures.Link(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", _support);

        var response = await Link(later.Reference, earlier.Reference, "RELATED");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var link = Assert.Single(response.List("links"));
        Assert.Equal("RELATED", link.GetProperty("relation").GetString());
        Assert.Equal(earlier.Reference, link.GetProperty("reference").GetString());
        Assert.Equal([new StoredLink(later.Id, earlier.Id, "RELATED", _support)], await StoredLinks(earlier.Id, later.Id));
        Assert.Equal([("POTENTIAL_DUPLICATE_OF " + earlier.Reference, "RELATED " + earlier.Reference)], Values(await Audits(later.Id)));
        Assert.Equal([("HAS_POTENTIAL_DUPLICATE " + later.Reference, "RELATED " + later.Reference)], Values(await Audits(earlier.Id)));
    }

    [Fact]
    public async Task UnlinkRemovesTheLinkFromEitherSideAndAuditsBothSides()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        await _fixtures.Link(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", _support);

        var response = await Unlink(earlier.Reference, later.Reference);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Empty(response.List("links"));
        Assert.Empty(await StoredLinks(earlier.Id, later.Id));
        var earlierRow = await Row(earlier.Id);
        var laterRow = await Row(later.Id);
        Assert.Equal(1, earlierRow.Version);
        Assert.Equal(1, laterRow.Version);
        Assert.Equal([new StoredAudit(_support, earlierRow.UpdatedAt, "HAS_POTENTIAL_DUPLICATE " + later.Reference, null)], await Audits(earlier.Id));
        Assert.Equal([new StoredAudit(_support, laterRow.UpdatedAt, "POTENTIAL_DUPLICATE_OF " + earlier.Reference, null)], await Audits(later.Id));
    }

    [Fact]
    public async Task UnlinkingALinkThatDoesNotExistChangesNothing()
    {
        var earlier = await _fixtures.Ticket(_author).Version(3).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        var response = await Unlink(earlier.Reference, later.Reference);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"3\"", response.ETag);
        Assert.Equal(3, (await Row(earlier.Id)).Version);
        Assert.Equal(0, (await Row(later.Id)).Version);
        Assert.Empty(await Audits(earlier.Id));
        Assert.Empty(await Audits(later.Id));
    }

    [Fact]
    public async Task ClosedTicketsMayBeLinkedAndUnlinkedAtEitherEnd()
    {
        var closed = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();
        var open = await _fixtures.Ticket(_author).Insert();

        var linked = await Link(closed.Reference, open.Reference, "RELATED");
        var unlinked = await Unlink(open.Reference, closed.Reference);

        Assert.Equal(HttpStatusCode.OK, linked.Status);
        Assert.Equal(HttpStatusCode.OK, unlinked.Status);
        Assert.Equal("\"2\"", unlinked.ETag);
        Assert.Empty(await StoredLinks(closed.Id, open.Id));
        Assert.Equal(2, (await Row(closed.Id)).Version);
        Assert.Equal(["RELATED " + open.Reference, null], (await Audits(closed.Id)).Select(audit => audit.NewValue));
        Assert.Equal(["RELATED " + closed.Reference, null], (await Audits(open.Id)).Select(audit => audit.NewValue));
    }

    [Fact]
    public async Task CustomerMayNotLinkOrUnlink()
    {
        var customerSession = await _http.Login(_author);
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        var linkedEarlier = await _fixtures.Ticket(_author).Insert();
        var linkedLater = await _fixtures.Ticket(_author).Insert();
        await _fixtures.Link(linkedLater.Id, linkedEarlier.Id, "RELATED", _support);

        Problem(await Link(customerSession, earlier.Reference, later.Reference, "{\"type\":\"RELATED\"}"), HttpStatusCode.Forbidden, "ticket/forbidden");
        Problem(await Unlink(customerSession, linkedEarlier.Reference, linkedLater.Reference), HttpStatusCode.Forbidden, "ticket/forbidden");

        Assert.Empty(await StoredLinks(earlier.Id, later.Id));
        Assert.Single(await StoredLinks(linkedEarlier.Id, linkedLater.Id));
        await AssertNothingWritten(earlier, later, linkedEarlier, linkedLater);
    }

    [Fact]
    public async Task CustomerAddressingAnotherOrganizationsTicketIsNotFound()
    {
        var customerSession = await _http.Login(_author);
        var own = await _fixtures.Ticket(_author).Insert();
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        NotFound(await Link(customerSession, foreign.Reference, own.Reference, "{\"type\":\"RELATED\"}"), foreign.Reference);
        NotFound(await Unlink(customerSession, foreign.Reference, own.Reference), foreign.Reference);
        await AssertNothingWritten(own, foreign);
    }

    [Fact]
    public async Task MissingTargetIsNotFoundNamingIt()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();

        NotFound(await Link(ticket.Reference, "RET-999999", "RELATED"), "RET-999999");
        NotFound(await Unlink(ticket.Reference, "RET-999999"), "RET-999999");
        NotFound(await Link(ticket.Reference, "abc", "RELATED"), "abc");
        NotFound(await Unlink(ticket.Reference, "abc"), "abc");
        NotFound(await Link("RET-999999", ticket.Reference, "RELATED"), "RET-999999");
        NotFound(await Unlink("RET-999999", ticket.Reference), "RET-999999");
        await AssertNothingWritten(ticket);
    }

    [Fact]
    public async Task LinkToItselfIsRefused()
    {
        var ticket = await _fixtures.Ticket(_author).Insert();
        var lowercase = ticket.Reference.ToLowerInvariant();

        ValidationExactly(await Link(ticket.Reference, ticket.Reference, "RELATED"), "linkedReference linkedReference.self");
        ValidationExactly(await Link(ticket.Reference, lowercase, "POTENTIAL_DUPLICATE"), "linkedReference linkedReference.self");
        ValidationExactly(await Unlink(ticket.Reference, ticket.Reference), "linkedReference linkedReference.self");
        ValidationExactly(await Unlink(lowercase, ticket.Reference), "linkedReference linkedReference.self");
        await AssertNothingWritten(ticket);
    }

    [Fact]
    public async Task TypeIsRequiredAndMustBeKnown()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        ValidationExactly(await Link(_supportSession, earlier.Reference, later.Reference, "{}"), "type field.required");
        ValidationExactly(await Link(earlier.Reference, later.Reference, " "), "type field.required");
        ValidationExactly(await Link(earlier.Reference, later.Reference, "DUPLICATE"), "type type.unknown");
        ValidationExactly(
            await Link(_supportSession, earlier.Reference, earlier.Reference, "{}"),
            "type field.required", "linkedReference linkedReference.self");
        Assert.Empty(await StoredLinks(earlier.Id, later.Id));
        await AssertNothingWritten(earlier, later);
    }

    [Fact]
    public async Task BodyThatCannotBeReadIsMalformed()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        Problem(await Link(_supportSession, earlier.Reference, later.Reference, "{\"type\":"), HttpStatusCode.BadRequest, "malformed-request");
        Problem(await Link(_supportSession, earlier.Reference, later.Reference, "{\"type\":{}}"), HttpStatusCode.BadRequest, "malformed-request");
        await AssertNothingWritten(earlier, later);
    }

    [Fact]
    public async Task CustomerSeesNeitherLinkNorEntryForAnotherOrganizationsTicket()
    {
        var own = await _fixtures.Ticket(_author).Insert();
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();
        Assert.Equal(HttpStatusCode.OK, (await Link(own.Reference, foreign.Reference, "RELATED")).Status);
        var customerSession = await _http.Login(_author);

        var customerView = await Details(customerSession, own.Reference);
        var supportView = await Details(_supportSession, own.Reference);
        var supportForeignView = await Details(_supportSession, foreign.Reference);

        Assert.Equal(HttpStatusCode.OK, customerView.Status);
        Assert.Empty(customerView.List("links"));
        Assert.Empty(LinkEntries(customerView));
        Assert.Equal([foreign.Reference], References(supportView));
        Assert.Equal([(null, "RELATED " + foreign.Reference)], LinkEntries(supportView));
        Assert.Equal([own.Reference], References(supportForeignView));
        Assert.Equal([(null, "RELATED " + own.Reference)], LinkEntries(supportForeignView));
    }

    [Fact]
    public async Task CustomerOfTheSameOrganizationSeesLinkEntriesOnBothTickets()
    {
        var organization = await _fixtures.Organization();
        var earlier = await _fixtures.Ticket(await _fixtures.Customer(organization)).Insert();
        var later = await _fixtures.Ticket(await _fixtures.Customer(organization)).Insert();
        var colleague = await _fixtures.Customer(organization);
        var customerSession = await _http.Login(colleague);
        await Link(later.Reference, earlier.Reference, "POTENTIAL_DUPLICATE");

        var earlierWhileLinked = await Details(customerSession, earlier.Reference);
        var laterWhileLinked = await Details(customerSession, later.Reference);
        await Unlink(later.Reference, earlier.Reference);
        var earlierAfterRemoval = await Details(customerSession, earlier.Reference);
        var laterAfterRemoval = await Details(customerSession, later.Reference);

        var earlierLink = Assert.Single(earlierWhileLinked.List("links"));
        Assert.Equal("HAS_POTENTIAL_DUPLICATE", earlierLink.GetProperty("relation").GetString());
        Assert.Equal(later.Reference, earlierLink.GetProperty("reference").GetString());
        var laterLink = Assert.Single(laterWhileLinked.List("links"));
        Assert.Equal("POTENTIAL_DUPLICATE_OF", laterLink.GetProperty("relation").GetString());
        Assert.Equal(earlier.Reference, laterLink.GetProperty("reference").GetString());
        Assert.Empty(earlierAfterRemoval.List("links"));
        Assert.Empty(laterAfterRemoval.List("links"));
        Assert.Equal(
            [(null, "HAS_POTENTIAL_DUPLICATE " + later.Reference), ("HAS_POTENTIAL_DUPLICATE " + later.Reference, null)],
            LinkEntries(earlierAfterRemoval));
        Assert.Equal(
            [(null, "POTENTIAL_DUPLICATE_OF " + earlier.Reference), ("POTENTIAL_DUPLICATE_OF " + earlier.Reference, null)],
            LinkEntries(laterAfterRemoval));
    }

    [Fact]
    public async Task SwitchingTheTypeOfALinkOnAClosedTicketIsAllowed()
    {
        var closed = await _fixtures.Ticket(_author).ClosedAfter(TimeSpan.FromMinutes(5)).Insert();
        var open = await _fixtures.Ticket(_author).Insert();
        await _fixtures.Link(open.Id, closed.Id, "RELATED", _support);

        var response = await Link(closed.Reference, open.Reference, "POTENTIAL_DUPLICATE");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("\"1\"", response.ETag);
        Assert.Equal([new StoredLink(open.Id, closed.Id, "POTENTIAL_DUPLICATE", _support)], await StoredLinks(closed.Id, open.Id));
        Assert.Equal(
            [("RELATED " + open.Reference, "HAS_POTENTIAL_DUPLICATE " + open.Reference)],
            Values(await Audits(closed.Id)));
        Assert.Equal(1, (await Row(open.Id)).Version);
    }

    [Fact]
    public async Task LinkingAndUnlinkingWithoutACsrfTokenIsForbidden()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();
        var linkedEarlier = await _fixtures.Ticket(_author).Insert();
        var linkedLater = await _fixtures.Ticket(_author).Insert();
        await _fixtures.Link(linkedLater.Id, linkedEarlier.Id, "RELATED", _support);

        var put = await _http.Send(
            HttpMethod.Put, $"/api/tickets/{earlier.Reference}/links/{later.Reference}", _supportSession, "{\"type\":\"RELATED\"}", withoutCsrf: true);
        var delete = await _http.Send(
            HttpMethod.Delete, $"/api/tickets/{linkedEarlier.Reference}/links/{linkedLater.Reference}", _supportSession, withoutCsrf: true);

        Problem(put, HttpStatusCode.Forbidden, "auth/forbidden");
        Problem(delete, HttpStatusCode.Forbidden, "auth/forbidden");
        Assert.Empty(await StoredLinks(earlier.Id, later.Id));
        Assert.Single(await StoredLinks(linkedEarlier.Id, linkedLater.Id));
        await AssertNothingWritten(earlier, later, linkedEarlier, linkedLater);
    }

    [Fact]
    public async Task ParallelIdenticalLinksFromBothSidesStoreOneLink()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, 8).Select<int, Func<Task<Reply>>>(i =>
            {
                var (addressed, linked) = i % 2 == 0 ? (earlier, later) : (later, earlier);
                return () => Link(addressed.Reference, linked.Reference, "POTENTIAL_DUPLICATE");
            }));

        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.Status);
            Assert.Equal("\"1\"", response.ETag);
        });
        Assert.Equal([new StoredLink(later.Id, earlier.Id, "POTENTIAL_DUPLICATE", _support)], await StoredLinks(earlier.Id, later.Id));
        Assert.Single(await Audits(earlier.Id));
        Assert.Single(await Audits(later.Id));
        Assert.Equal(1, (await Row(earlier.Id)).Version);
        Assert.Equal(1, (await Row(later.Id)).Version);
    }

    [Fact]
    public async Task ParallelLinkAndUnlinkNeverFail()
    {
        var earlier = await _fixtures.Ticket(_author).Insert();
        var later = await _fixtures.Ticket(_author).Insert();

        var responses = await TicketHttp.InParallel(
            Enumerable.Range(0, 12).Select<int, Func<Task<Reply>>>(i =>
            {
                var (addressed, linked) = i % 2 == 0 ? (earlier, later) : (later, earlier);
                var type = i % 4 < 2 ? "RELATED" : "POTENTIAL_DUPLICATE";
                return i % 3 == 0
                    ? () => Unlink(addressed.Reference, linked.Reference)
                    : () => Link(addressed.Reference, linked.Reference, type);
            }));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.Status));
        foreach (var ticket in new[] { earlier, later })
        {
            Assert.Equal((await Row(ticket.Id)).Version, (await Audits(ticket.Id)).Count);
        }

        var lastEntry = (await Audits(earlier.Id)).Last();
        Assert.Equal(lastEntry.NewValue is null ? 0 : 1, (await StoredLinks(earlier.Id, later.Id)).Count);
    }

    private Task<Reply> Link(string reference, string linkedReference, string type) =>
        Link(_supportSession, reference, linkedReference, TicketHttp.Json(new { type }));

    private Task<Reply> Link(string session, string reference, string linkedReference, string json) =>
        _http.Send(HttpMethod.Put, $"/api/tickets/{reference}/links/{linkedReference}", session, json);

    private Task<Reply> Unlink(string reference, string linkedReference) => Unlink(_supportSession, reference, linkedReference);

    private Task<Reply> Unlink(string session, string reference, string linkedReference) =>
        _http.Send(HttpMethod.Delete, $"/api/tickets/{reference}/links/{linkedReference}", session);

    private Task<Reply> Details(string session, string reference) => _http.Get(session, "/api/tickets/" + reference);

    private async Task AssertNothingWritten(params InsertedTicket[] tickets)
    {
        foreach (var ticket in tickets)
        {
            Assert.Equal(0, (await Row(ticket.Id)).Version);
            Assert.Empty(await Audits(ticket.Id));
        }
    }

    private static List<string?> References(Reply details) =>
        details.List("links").Select(link => link.GetProperty("reference").GetString()).ToList();

    private static List<(string? OldValue, string? NewValue)> LinkEntries(Reply details) =>
        details.List("history")
            .Where(entry => entry.GetProperty("field").GetString() == "LINK")
            .Select(entry => (entry.GetProperty("oldValue").GetString(), entry.GetProperty("newValue").GetString()))
            .ToList();

    private static List<(string? OldValue, string? NewValue)> Values(List<StoredAudit> audits) =>
        audits.Select(audit => (audit.OldValue, audit.NewValue)).ToList();

    private Task<List<StoredLink>> StoredLinks(Guid one, Guid another) =>
        factory.DataSource.Query(
            """
            SELECT ticket_id, linked_ticket_id, type, created_by FROM ticket_link
            WHERE (ticket_id = @one AND linked_ticket_id = @another)
               OR (ticket_id = @another AND linked_ticket_id = @one)
            """,
            new { one, another },
            row => new StoredLink(row.Id("ticket_id"), row.Id("linked_ticket_id"), row.Text("type")!, row.Id("created_by")));

    private Task<TicketRow> Row(Guid ticketId) =>
        factory.DataSource.One(
            "SELECT version, updated_at FROM ticket WHERE id = @id",
            new { id = ticketId },
            row => new TicketRow(row.Long("version"), row.Time("updated_at")));

    private Task<List<StoredAudit>> Audits(Guid ticketId) =>
        factory.DataSource.Query(
            """
            SELECT actor_id, changed_at, old_value, new_value FROM ticket_audit_entry
            WHERE ticket_id = @ticketId AND field = 'LINK'
            ORDER BY changed_at, id
            """,
            new { ticketId },
            row => new StoredAudit(row.Id("actor_id"), row.Time("changed_at"), row.Text("old_value"), row.Text("new_value")));

    private sealed record StoredLink(Guid TicketId, Guid LinkedTicketId, string Type, Guid CreatedBy);

    private sealed record TicketRow(long Version, DateTime UpdatedAt);

    private sealed record StoredAudit(Guid ActorId, DateTime ChangedAt, string? OldValue, string? NewValue);
}
