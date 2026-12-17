using System.Globalization;
using System.Net;
using static Retrofit.Tests.Ticket.TicketAsserts;

namespace Retrofit.Tests.Ticket;

/// `GET /api/tickets`, `GET /api/tickets/counts` and `GET /api/tickets/{reference}` over the real server: the session decides
/// the caller, query parameters become the filter, and refusals are problem+json. What each caller may see is covered by
/// `TicketQueriesTests`; here it only has to reach the wire.
[Collection("retrofit")]
public sealed class TicketApiTests(RetrofitFactory factory) : IDisposable
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketHttp _http = new(factory);

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task ListingTicketsNeedsASession()
    {
        var response = await _http.Get(null, "/api/tickets");

        Assert.Equal(HttpStatusCode.Unauthorized, response.Status);
    }

    [Fact]
    public async Task CustomerListsTheirOrganizationsTicketsWithSlaFacts()
    {
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var ticket = await _fixtures.Ticket(customer).Title("Export does not work").CreatedAgo(TimeSpan.FromHours(5)).Insert();
        await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();
        var session = await _http.Login(customer);

        var response = await _http.Get(session, "/api/tickets?size=50");

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(1, response["total"].GetInt64());
        var item = response.List("items")[0];
        Assert.Equal(ticket.Reference, item.GetProperty("reference").GetString());
        Assert.Equal("Export does not work", item.GetProperty("title").GetString());
        Assert.Equal("NEW", item.GetProperty("status").GetString());
        Assert.True(Reply.IsNull(item, "team"));
        Assert.True(Reply.IsNull(item, "category"));
        var sla = item.GetProperty("sla");
        Assert.True(sla.GetProperty("breached").GetBoolean());
        Assert.True(sla.TryGetProperty("responseDeadline", out _));
        Assert.True(sla.TryGetProperty("waitingSeconds", out _));
    }

    [Fact]
    public async Task QueryParametersNarrowTheList()
    {
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var support = await _fixtures.Support(await _fixtures.Team());
        var overdue = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        var waiting = await _fixtures.Ticket(customer).Status("WAITING_FOR_CUSTOMER").CreatedAgo(TimeSpan.FromHours(2))
            .AnsweredAfter(TimeSpan.FromMinutes(30)).Insert();
        var session = await _http.Login(support);
        var baseUri = "/api/tickets?organizationId=" + organization;

        Assert.Equal([overdue.Reference], References(await _http.Get(session, baseUri + "&slaBreached=true")));
        Assert.Equal([waiting.Reference], References(await _http.Get(session, baseUri + "&status=WAITING_FOR_CUSTOMER&status=RESOLVED")));
        Assert.Equal([overdue.Reference], References(await _http.Get(session, baseUri + "&attention=PAST_DEADLINE")));
    }

    [Fact]
    public async Task AnUnansweredCustomerCommentReachesTheWireAndItsFilter()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var support = await _fixtures.Support(await _fixtures.Team());
        var ticket = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromHours(3))
            .AnsweredAfter(TimeSpan.FromHours(1)).Insert();
        var commentedAt = ticket.CreatedAt + TimeSpan.FromHours(2);
        await _fixtures.Comment(ticket.Id, support, false, "Which browser?", ticket.CreatedAt + TimeSpan.FromHours(1));
        await _fixtures.Comment(ticket.Id, customer, false, "Firefox.", commentedAt);
        var quiet = await _fixtures.Ticket(customer).Insert();
        var session = await _http.Login(support);
        var baseUri = "/api/tickets?organizationId=" + organization;

        var all = (await _http.Get(session, baseUri)).List("items");
        var filtered = await _http.Get(session, baseUri + "&attention=UNANSWERED_CUSTOMER_COMMENT");
        var unknown = await _http.Get(session, baseUri + "&attention=SOON");

        var answered = Assert.Single(all, item => item.GetProperty("reference").GetString() == ticket.Reference);
        Assert.Equal(commentedAt, DateTimeOffset.Parse(answered.GetProperty("unansweredCustomerCommentAt").GetString()!, CultureInfo.InvariantCulture));
        var unanswered = Assert.Single(all, item => item.GetProperty("reference").GetString() == quiet.Reference);
        Assert.True(Reply.IsNull(unanswered, "unansweredCustomerCommentAt"));
        Assert.Equal([ticket.Reference], References(filtered));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);
    }

    [Fact]
    public async Task AuthorCreationAndDeadlineParametersNarrowTheList()
    {
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var colleague = await _fixtures.Customer(organization);
        var raisedToday = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        var raisedLastWeek = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromDays(7)).Insert();
        var colleagues = await _fixtures.Ticket(colleague).CreatedAgo(TimeSpan.FromHours(3)).Insert();
        var session = await _http.Login(customer);
        var dayAgo = Seconds(DateTimeOffset.UtcNow - TimeSpan.FromDays(1));
        var inTwoHours = Seconds(DateTimeOffset.UtcNow + TimeSpan.FromHours(2));

        SameItems([raisedToday.Reference, raisedLastWeek.Reference], References(await _http.Get(session, "/api/tickets?authorId=" + customer)));
        SameItems([raisedToday.Reference, colleagues.Reference], References(await _http.Get(session, "/api/tickets?createdFrom=" + dayAgo)));
        Assert.Equal([raisedLastWeek.Reference], References(await _http.Get(session, "/api/tickets?createdTo=" + dayAgo)));
        SameItems([raisedLastWeek.Reference, colleagues.Reference], References(await _http.Get(session, "/api/tickets?deadlineBefore=" + inTwoHours)));
    }

    [Fact]
    public async Task BlankParametersNarrowNothing()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var waiting = await _fixtures.Ticket(customer).Status("WAITING_FOR_CUSTOMER").Insert();
        var fresh = await _fixtures.Ticket(customer).Insert();
        var session = await _http.Login(await _fixtures.Support(await _fixtures.Team()));
        var baseUri = "/api/tickets?organizationId=" + organization;

        var blankAmongValues = await _http.Get(session, baseUri + "&status=WAITING_FOR_CUSTOMER&status=");
        var onlyBlank = await _http.Get(session, baseUri + "&status=&priority=&category=");

        Assert.Equal([waiting.Reference], References(blankAmongValues));
        SameItems([waiting.Reference, fresh.Reference], References(onlyBlank));
    }

    [Fact]
    public async Task SupportStaffReadTheDeskCountsAndACustomerIsRefused()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());

        var support = await _http.Get(await _http.Login(await _fixtures.Support(await _fixtures.Team())), "/api/tickets/counts");
        var refused = await _http.Get(await _http.Login(customer), "/api/tickets/counts");

        Assert.Equal(HttpStatusCode.OK, support.Status);
        SameItems(
            ["all", "assignedToMe", "myTeam", "pastDeadline", "dueWithinHour", "unassigned", "unansweredCustomerComment"],
            support.Body.EnumerateObject().Select(property => property.Name));
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(Problems + "ticket/forbidden", refused.Type);
    }

    [Fact]
    public async Task CustomersReadTheirOrganizationsCountsAndSupportStaffAreRefused()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        await _fixtures.Ticket(customer).Status("WAITING_FOR_CUSTOMER").Insert();
        await _fixtures.Ticket(await _fixtures.Customer(organization)).Insert();
        await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Status("WAITING_FOR_CUSTOMER").Insert();

        var counts = await _http.Get(await _http.Login(customer), "/api/tickets/customer-counts");
        var refused = await _http.Get(await _http.Login(await _fixtures.Support(await _fixtures.Team())), "/api/tickets/customer-counts");

        Assert.Equal(HttpStatusCode.OK, counts.Status);
        var entries = counts.Body.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetInt64());
        Assert.Equal(new Dictionary<string, long> { ["all"] = 2, ["waitingForCustomer"] = 1, ["raisedByMe"] = 1 }, entries);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(Problems + "ticket/forbidden", refused.Type);
    }

    [Fact]
    public async Task DetailsOfATicketTheCallerMayNotSeeAreNotFound()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();
        var own = await _fixtures.Ticket(customer).Description("Steps to reproduce.").Insert();
        var session = await _http.Login(customer);

        var ownResponse = await _http.Get(session, "/api/tickets/" + own.Reference);
        var foreignResponse = await _http.Get(session, "/api/tickets/" + foreign.Reference);

        Assert.Equal(HttpStatusCode.OK, ownResponse.Status);
        Assert.Equal("Steps to reproduce.", ownResponse["description"].GetString());
        foreach (var key in new[] { "summary", "comments", "history", "links" })
        {
            Assert.True(ownResponse.Body.TryGetProperty(key, out _), key);
        }

        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.Status);
        Assert.Equal(Problems + "ticket/not-found", foreignResponse.Type);
    }

    [Fact]
    public async Task DetailsAnswerTheVersionAsETag()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        await factory.DataSource.Execute("UPDATE ticket SET version = 5 WHERE id = @id", new { id = ticket.Id });
        var session = await _http.Login(customer);

        var response = await _http.Get(session, "/api/tickets/" + ticket.Reference);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(5, response["version"].GetInt64());
        Assert.Equal("\"5\"", response.ETag);
    }

    [Fact]
    public async Task EveryCommentOfTheDetailsCarriesItsId()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        await _fixtures.Comment(ticket.Id, customer, false, "First.", ticket.CreatedAt + TimeSpan.FromMinutes(1));
        await _fixtures.Comment(ticket.Id, customer, false, "Second.", ticket.CreatedAt + TimeSpan.FromMinutes(2));
        var ids = await factory.DataSource.Query(
            "SELECT CAST(id AS text) AS id FROM ticket_comment WHERE ticket_id = @id ORDER BY created_at",
            new { id = ticket.Id },
            row => row.Text("id"));
        var session = await _http.Login(customer);

        var response = await _http.Get(session, "/api/tickets/" + ticket.Reference);

        Assert.Equal(ids, response.List("comments").Select(comment => comment.GetProperty("id").GetString()).ToList());
    }

    [Fact]
    public async Task AnOutOfRangePageIsAValidationProblemAndAnUnknownStatusIsMalformed()
    {
        var session = await _http.Login(await _fixtures.Support(await _fixtures.Team()));

        var tooLarge = await _http.Get(session, "/api/tickets?size=500&page=-1");
        var unknownStatus = await _http.Get(session, "/api/tickets?status=OPEN");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLarge.Status);
        Assert.Equal(Problems + "validation", tooLarge.Type);
        SameItems(["page.invalid", "size.invalid"], ErrorCodes(tooLarge));
        Assert.Equal(HttpStatusCode.BadRequest, unknownStatus.Status);
        Assert.Equal(Problems + "malformed-request", unknownStatus.Type);
    }

    [Fact]
    public async Task ACreationRangeThatEndsBeforeItStartsIsAValidationProblem()
    {
        var session = await _http.Login(await _fixtures.Support(await _fixtures.Team()));

        var inverted = await _http.Get(session, "/api/tickets?createdFrom=2026-10-14T12:00:00Z&createdTo=2026-10-14T11:59:59Z");
        var empty = await _http.Get(session, "/api/tickets?createdFrom=2026-10-14T12:00:00Z&createdTo=2026-10-14T12:00:00Z");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, inverted.Status);
        Assert.Equal(Problems + "validation", inverted.Type);
        Assert.Equal(["createdTo.invalid"], ErrorCodes(inverted));
        Assert.Equal(HttpStatusCode.OK, empty.Status);
        Assert.Equal(0, empty["total"].GetInt64());
    }

    [Fact]
    public async Task AnInstantBeyondTheYear9999IsAValidationProblemNamingTheParameter()
    {
        var session = await _http.Login(await _fixtures.Support(await _fixtures.Team()));

        // A `+` must reach the server as a `+`, not as a space.
        var response = await _http.Get(
            session,
            "/api/tickets?createdFrom=" + Uri.EscapeDataString("+10000-01-01T00:00:00Z")
            + "&deadlineBefore=" + Uri.EscapeDataString("+1000000000-01-01T00:00:00Z"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        Assert.Equal(Problems + "validation", response.Type);
        SameItems(["createdFrom.invalid", "deadlineBefore.invalid"], ErrorCodes(response));
    }

    [Fact]
    public async Task PageAndFilterProblemsAreReportedTogether()
    {
        var session = await _http.Login(await _fixtures.Support(await _fixtures.Team()));

        var response = await _http.Get(
            session, "/api/tickets?size=500&createdFrom=2026-10-14T12:00:00Z&createdTo=2026-10-14T11:00:00Z");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        SameItems(["size.invalid", "createdTo.invalid"], ErrorCodes(response));
    }

    private static List<string?> ErrorCodes(Reply response) => response.Errors.Select(error => error.Code).ToList();

    private static List<string?> References(Reply response) =>
        response.List("items").Select(item => item.GetProperty("reference").GetString()).ToList();

    /// An instant as `Instant.toString` writes it for whole seconds.
    private static string Seconds(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
