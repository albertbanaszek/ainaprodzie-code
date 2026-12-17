using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Retrofit.Tests.Auth;

namespace Retrofit.Tests.Ticket;

/// `GET /api/tickets` over HTTP: each row is a binding edge case of the golden capture (`list-*`), answered as the Java
/// app answered it. The tickets live in an organization of their own, so every request names it and the totals do not
/// depend on what other suites left in the shared database.
[Collection("retrofit")]
public class TicketListBindingTests(RetrofitFactory factory) : IAsyncLifetime
{
    private TestLogin support = null!;
    private TestLogin customer = null!;
    private Guid organizationId;
    private HttpClient client = null!;
    private string supportSession = null!;

    public Task DisposeAsync()
    {
        client.Dispose();
        return Task.CompletedTask;
    }

    public async Task InitializeAsync()
    {
        client = factory.Host.CreateClient(AuthClient.NoCookieJar);
        support = await AuthClient.CreateUser(factory.DataSource, "SUPPORT");
        customer = await AuthClient.CreateUser(factory.DataSource);
        supportSession = await SignIn(support);
        var fixtures = new TicketFixtures(factory.DataSource);
        await using (var connection = await factory.DataSource.OpenConnectionAsync())
        {
            organizationId = await Dapper.SqlMapper.ExecuteScalarAsync<Guid>(
                connection, "SELECT organization_id FROM app_user WHERE id = @id", new { id = customer.Id });
        }

        await fixtures.Ticket(customer.Id).Status("NEW").CreatedAgo(TimeSpan.FromHours(10)).Insert();
        await fixtures.Ticket(customer.Id).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromHours(1)).Insert();
        await fixtures.Ticket(customer.Id).CreatedAgo(TimeSpan.FromHours(10)).ClosedAfter(TimeSpan.FromHours(2)).Insert();
    }

    [Theory]
    [InlineData("status=NEW,CLOSED", 2)]
    [InlineData("status=NEW&status=CLOSED", 2)]
    [InlineData("status=NEW,", 1)]
    [InlineData("status=+NEW+,+CLOSED", 2)]
    [InlineData("status=", 3)]
    [InlineData("status=&status=NEW", 1)]
    [InlineData("Status=new", 3)]
    public async Task StatusListsAreCommaSeparatedOrRepeatedAndBlankNarrowsNothing(string query, int total)
    {
        var (status, body) = await Get($"/api/tickets?organizationId={organizationId}&{query}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(total, body.GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("status=new", "status")]
    [InlineData("status=OPEN", "status")]
    [InlineData("status=NEW,CLOSED&status=RESOLVED", "status")]
    [InlineData("category=bug", "category")]
    [InlineData("sort=unknown", "sort")]
    [InlineData("attention=past_deadline", "attention")]
    [InlineData("teamId=not-a-uuid", "teamId")]
    [InlineData("page=abc", "page")]
    [InlineData("size=9999999999", "size")]
    [InlineData("page=1.5", "page")]
    [InlineData("createdFrom=2026-11-10", "createdFrom")]
    [InlineData("createdFrom=10000-01-01T00:00:00Z", "createdFrom")]
    [InlineData("slaBreached=maybe", "slaBreached")]
    public async Task AValueThatCannotBeReadIs400NamingTheParameter(string query, string parameter)
    {
        var (status, body) = await Get($"/api/tickets?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertProblem(body, "malformed-request", "Malformed request", $"The request parameter '{parameter}' could not be read.");
        Assert.Empty(body.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task TheFirstParameterThatCannotBeReadInDeclarationOrderIsTheOneNamed()
    {
        var (status, body) = await Get("/api/tickets?page=abc&status=new&sort=unknown");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("The request parameter 'status' could not be read.", body.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("slaBreached=TRUE", 1)]
    [InlineData("slaBreached=yes", 1)]
    [InlineData("slaBreached=1", 1)]
    [InlineData("slaBreached=on", 1)]
    [InlineData("slaBreached=false", 1)]
    [InlineData("slaBreached=0", 1)]
    [InlineData("slaBreached=", 2)]
    public async Task BooleansAreReadCaseInsensitivelyAndBlankNarrowsNothing(string query, int total)
    {
        // Of the open tickets one waited ten hours for a four hour SLA, the other one hour; the closed one was answered
        // by its closing after two.
        var (status, body) = await Get($"/api/tickets?organizationId={organizationId}&status=NEW,IN_PROGRESS&{query}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(total, body.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task APageOrSizeOutOfRangeIsOne422ListingEveryFieldError()
    {
        var (single, singleBody) = await Get("/api/tickets?size=0");
        var (all, allBody) = await Get("/api/tickets?size=101&page=-1&createdFrom=%2B10000-01-01T00:00:00Z&deadlineBefore=%2B10000-01-01T00:00:00Z"
            + "&createdTo=2026-01-01T00:00:00Z");

        Assert.Equal((HttpStatusCode)422, single);
        AssertProblem(singleBody, "validation", "Validation failed", "One or more request fields are invalid.");
        var only = Assert.Single(singleBody.GetProperty("errors").EnumerateArray());
        Assert.Equal(("size", "size.invalid", "Must be between 1 and 100."), Field(only));

        Assert.Equal((HttpStatusCode)422, all);
        Assert.Equal(
            [
                ("page", "page.invalid", "Must be 0 or more."),
                ("size", "size.invalid", "Must be between 1 and 100."),
                ("createdFrom", "createdFrom.invalid", "Must lie in the years 1 to 9999 (UTC)."),
                ("deadlineBefore", "deadlineBefore.invalid", "Must lie in the years 1 to 9999 (UTC)."),
            ],
            allBody.GetProperty("errors").EnumerateArray().Select(Field));
    }

    [Theory]
    [InlineData("createdFrom=2026-11-10T10:00:00%2B01:00", HttpStatusCode.OK)]
    [InlineData("createdFrom=2026-11-10T09:00:00Z&createdTo=2026-11-10T10:00:00.5Z", HttpStatusCode.OK)]
    [InlineData("createdFrom=", HttpStatusCode.OK)]
    [InlineData("createdFrom=2026-11-10", HttpStatusCode.BadRequest)]
    [InlineData("createdFrom=10000-01-01T00:00:00Z", HttpStatusCode.BadRequest)]
    [InlineData("createdFrom=%2B10000-01-01T00:00:00Z", (HttpStatusCode)422)]
    [InlineData("createdFrom=2026-11-10T10:00:00Z&createdTo=2026-11-10T09:00:00Z", (HttpStatusCode)422)]
    public async Task InstantsTakeAnOffsetAndRefuseADateAloneOrAYearBeyond9999(string query, HttpStatusCode expected)
    {
        var (status, _) = await Get($"/api/tickets?organizationId={organizationId}&{query}");

        Assert.Equal(expected, status);
    }

    [Fact]
    public async Task ABlankSortOrAttentionIsTheDefaultAndNoFilter()
    {
        var (status, body) = await Get($"/api/tickets?organizationId={organizationId}&attention=&sort=&page=&size=");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, body.GetProperty("total").GetInt32());
        Assert.Equal(3, body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AMalformedReferenceIsTheTicketNotFoundBodyAndAVisibleOneCarriesItsETag()
    {
        var (status, body) = await Get("/api/tickets/not-a-reference");
        var listed = await Get($"/api/tickets?organizationId={organizationId}&status=IN_PROGRESS");
        var reference = listed.Body.GetProperty("items")[0].GetProperty("reference").GetString()!;
        using var request = Authenticated(HttpMethod.Get, "/api/tickets/" + reference, supportSession);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, status);
        AssertProblem(body, "ticket/not-found", "Ticket not found", "There is no ticket not-a-reference you can see.");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"0\"", response.Headers.ETag!.Tag);
        Assert.Equal(reference, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement
            .GetProperty("summary").GetProperty("reference").GetString());
    }

    [Fact]
    public async Task TheCountsBelongToTheirRole()
    {
        var customerSession = await SignIn(customer);

        var (supportCounts, supportBody) = await Get("/api/tickets/counts");
        var (supportRefused, supportRefusal) = await Get("/api/tickets/customer-counts");
        var (customerCounts, customerBody) = await Get("/api/tickets/customer-counts", customerSession);
        var (customerRefused, customerRefusal) = await Get("/api/tickets/counts", customerSession);

        Assert.Equal(HttpStatusCode.OK, supportCounts);
        Assert.True(supportBody.GetProperty("all").GetInt64() >= 3);
        Assert.Equal(HttpStatusCode.OK, customerCounts);
        Assert.Equal(3, customerBody.GetProperty("all").GetInt64());
        Assert.Equal(3, customerBody.GetProperty("raisedByMe").GetInt64());
        Assert.Equal(HttpStatusCode.Forbidden, supportRefused);
        AssertProblem(supportRefusal, "ticket/forbidden", "Operation not allowed", "Your role does not allow this operation.");
        Assert.Equal(HttpStatusCode.Forbidden, customerRefused);
        AssertProblem(customerRefusal, "ticket/forbidden", "Operation not allowed", "Your role does not allow this operation.");
    }

    private async Task<string> SignIn(TestLogin user)
    {
        using var response = await AuthClient.Login(client, user.Email, user.Password);
        response.EnsureSuccessStatusCode();
        return AuthClient.CookieValue(response, "SESSION");
    }

    private static HttpRequestMessage Authenticated(HttpMethod method, string path, string session)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", "SESSION=" + session);
        return request;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> Get(string path, string? session = null)
    {
        using var request = Authenticated(HttpMethod.Get, path, session ?? supportSession);
        using var response = await client.SendAsync(request);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.Clone());
    }

    private static (string Field, string Code, string Message) Field(JsonElement error) =>
        (error.GetProperty("field").GetString()!, error.GetProperty("code").GetString()!, error.GetProperty("message").GetString()!);

    private static void AssertProblem(JsonElement body, string slug, string title, string detail)
    {
        Assert.Equal("https://retrofit.app/problems/" + slug, body.GetProperty("type").GetString());
        Assert.Equal(title, body.GetProperty("title").GetString());
        Assert.Equal(detail, body.GetProperty("detail").GetString());
    }
}
