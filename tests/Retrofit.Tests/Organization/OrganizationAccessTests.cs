using System.Net;
using System.Text.Json;
using Retrofit.Auth;

namespace Retrofit.Tests.Organization;

/// `GET /api/organizations` and `GET /api/organizations/{id}`: who sees which organization.
[Collection("retrofit")]
public sealed class OrganizationAccessTests : IAsyncLifetime, IDisposable
{
    private const string Problems = "https://retrofit.app/problems/";

    private readonly RetrofitFactory _factory;
    private readonly TestUsers _users;
    private readonly TestOrganizations _organizations;
    private readonly HttpClient _http;
    private Guid _organizationA;
    private Guid _organizationB;

    public OrganizationAccessTests(RetrofitFactory factory)
    {
        _factory = factory;
        _users = new TestUsers(factory.DataSource);
        _organizations = new TestOrganizations(factory.DataSource);
        _http = factory.Http();
    }

    public async Task InitializeAsync()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        _organizationA = await _organizations.CreateOrganization($"alpha-{token}-", 60);
        _organizationB = await _organizations.CreateOrganization($"Bravo-{token}-", 240);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task CustomerListsOnlyTheirOwnOrganization()
    {
        var session = await CustomerIn(_organizationA);

        var response = await _http.SendAsync(AuthClient.Request(HttpMethod.Get, "/api/organizations", $"SESSION={session}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new List<object?> { await Expected(_organizationA, 60) }, AuthClient.Plain(await AuthClient.Body(response)));
    }

    [Fact]
    public async Task CustomerReadsTheirOwnOrganizationById()
    {
        var session = await CustomerIn(_organizationA);

        var response = await Get(session, _organizationA.ToString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(await Expected(_organizationA, 60), AuthClient.Plain(await AuthClient.Body(response)));
    }

    [Fact]
    public async Task CustomerReadingAnotherOrganizationGetsTheSameNotFoundAsAnUnknownId()
    {
        var session = await CustomerIn(_organizationA);

        var foreign = await Get(session, _organizationB.ToString());
        var unknown = await Get(session, Guid.NewGuid().ToString());

        var foreignBody = await AssertNotFound(foreign);
        var unknownBody = await AssertNotFound(unknown);
        Assert.Equal(WithoutInstance(foreignBody), WithoutInstance(unknownBody));
    }

    [Fact]
    public async Task SupportSeesEveryOrganizationSortedByNameIgnoringCase()
    {
        var support = await _users.Create(Role.SUPPORT);
        var session = await _factory.LoginAs(support);

        var listed = await _http.SendAsync(AuthClient.Request(HttpMethod.Get, "/api/organizations", $"SESSION={session}"));

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var ids = (await AuthClient.Body(listed)).EnumerateArray().Select(organization => organization.GetProperty("id").GetString()).ToList();
        Assert.Contains(_organizationA.ToString(), ids);
        Assert.Contains(_organizationB.ToString(), ids);
        Assert.True(ids.IndexOf(_organizationA.ToString()) < ids.IndexOf(_organizationB.ToString()));
        var byId = await Get(session, _organizationB.ToString());
        Assert.Equal(HttpStatusCode.OK, byId.StatusCode);
        Assert.Equal(await Expected(_organizationB, 240), AuthClient.Plain(await AuthClient.Body(byId)));
        await AssertNotFound(await Get(session, Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task AnonymousListIsUnauthenticatedAndNonUuidIdIsMalformed()
    {
        var anonymous = await _http.GetAsync("/api/organizations");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(Problems + "auth/unauthenticated", (await AuthClient.Body(anonymous)).GetProperty("type").GetString());

        var session = await CustomerIn(_organizationA);
        var malformed = await Get(session, "not-a-uuid");
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(Problems + "malformed-request", (await AuthClient.Body(malformed)).GetProperty("type").GetString());
    }

    private async Task<string> CustomerIn(Guid organizationId)
    {
        var customer = await _users.Create(Role.USER);
        await _organizations.MoveCustomer(customer.Id, organizationId);
        return await _factory.LoginAs(customer);
    }

    private Task<HttpResponseMessage> Get(string session, string id) =>
        _http.SendAsync(AuthClient.Request(HttpMethod.Get, "/api/organizations/" + id, $"SESSION={session}"));

    private async Task<Dictionary<string, object?>> Expected(Guid id, int slaMinutes)
    {
        var name = await _factory.Scalar<string>("SELECT name FROM organization WHERE id = @id", new { id });
        return new Dictionary<string, object?> { ["id"] = id.ToString(), ["name"] = name, ["firstResponseSlaMinutes"] = (long)slaMinutes };
    }

    private static async Task<Dictionary<string, object?>> AssertNotFound(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await AuthClient.Body(response);
        Assert.Equal(Problems + "organization/not-found", body.GetProperty("type").GetString());
        return (Dictionary<string, object?>)AuthClient.Plain(body)!;
    }

    private static Dictionary<string, object?> WithoutInstance(Dictionary<string, object?> body) =>
        body.Where(entry => entry.Key != "instance").ToDictionary();
}
