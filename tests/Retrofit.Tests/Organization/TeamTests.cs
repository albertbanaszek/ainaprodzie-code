using System.Net;
using Dapper;
using Retrofit.Auth;

namespace Retrofit.Tests.Organization;

/// `GET /api/teams`: support only, marking the caller's own team and listing its enabled support staff.
[Collection("retrofit")]
public sealed class TeamTests(RetrofitFactory factory) : IDisposable
{
    private const string Problems = "https://retrofit.app/problems/";

    private readonly TestUsers _users = new(factory.DataSource);
    private readonly TestOrganizations _organizations = new(factory.DataSource);
    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task CustomerIsForbidden()
    {
        var customer = await _users.Create(Role.USER);
        var session = await factory.LoginAs(customer);

        var response = await AuthClient.Get(_http, "/api/teams", session);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(Problems + "auth/forbidden", (await AuthClient.Body(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task CustomerIsForbiddenOnTeamSubPathsToo()
    {
        var customer = await _users.Create(Role.USER);
        var session = await factory.LoginAs(customer);

        var response = await AuthClient.Get(_http, "/api/teams/" + Guid.NewGuid(), session);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(Problems + "auth/forbidden", (await AuthClient.Body(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task SupportSeesEveryTeamSortedByNameIgnoringCaseWithOnlyTheirOwnMarked()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var teamA = await _organizations.CreateTeam($"alpha-{token}-");
        var teamB = await _organizations.CreateTeam($"Bravo-{token}-");
        var support = await _users.Create(Role.SUPPORT);
        await _organizations.MoveSupport(support.Id, teamA);
        var session = await factory.LoginAs(support);

        var response = await List(session);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var teams = Teams(await AuthClient.Body(response));
        var ids = teams.Select(team => (string?)team["id"]).ToList();
        Assert.Contains(teamA.ToString(), ids);
        Assert.Contains(teamB.ToString(), ids);
        Assert.True(ids.IndexOf(teamA.ToString()) < ids.IndexOf(teamB.ToString()));
        Assert.Equal(await Expected(teamA, true, [Member(support.Id, "Test User")]), teams[ids.IndexOf(teamA.ToString())]);
        Assert.Equal(await Expected(teamB, false, []), teams[ids.IndexOf(teamB.ToString())]);
    }

    [Fact]
    public async Task EachTeamListsItsSupportStaffSortedByNameIgnoringCase()
    {
        var team = await _organizations.CreateTeam("Members-");
        var otherTeam = await _organizations.CreateTeam("Others-");
        var zed = await SupportIn(team, "zed Member");
        var anna = await SupportIn(team, "Anna Member");
        var bob = await SupportIn(team, "bob Member");
        var other = await SupportIn(otherTeam, "Other Member");
        var session = await factory.LoginAs(anna);

        var teams = Teams(await AuthClient.Body(await List(session)));

        Assert.Equal(
            [Member(anna.Id, "Anna Member"), Member(bob.Id, "bob Member"), Member(zed.Id, "zed Member")],
            Members(teams, team));
        Assert.Equal([Member(other.Id, "Other Member")], Members(teams, otherTeam));
    }

    [Fact]
    public async Task DisabledSupportMemberIsNotListed()
    {
        var team = await _organizations.CreateTeam("Disabled-");
        var active = await SupportIn(team, "Active Member");
        var disabled = await SupportIn(team, "Disabled Member");
        await _users.Disable(disabled.Id);
        var session = await factory.LoginAs(active);

        var teams = Teams(await AuthClient.Body(await List(session)));

        Assert.Equal([Member(active.Id, "Active Member")], Members(teams, team));
    }

    [Fact]
    public async Task TeamWithoutMembersAnswersAnEmptyList()
    {
        var team = await _organizations.CreateTeam("Empty-");
        var support = await _users.Create(Role.SUPPORT);
        var session = await factory.LoginAs(support);

        var teams = Teams(await AuthClient.Body(await List(session)));

        Assert.Empty(Members(teams, team));
    }

    [Fact]
    public async Task AnonymousIsUnauthenticated()
    {
        var anonymous = await _http.GetAsync("/api/teams");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(Problems + "auth/unauthenticated", (await AuthClient.Body(anonymous)).GetProperty("type").GetString());
    }

    private Task<HttpResponseMessage> List(string session) => AuthClient.Get(_http, "/api/teams", session);

    private async Task<TestUser> SupportIn(Guid teamId, string displayName)
    {
        var support = await _users.Create(Role.SUPPORT);
        await _organizations.MoveSupport(support.Id, teamId);
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE app_user SET display_name = @displayName, updated_at = now() WHERE id = @id",
            new { displayName, id = support.Id });
        return support;
    }

    private static List<Dictionary<string, object?>> Teams(System.Text.Json.JsonElement body) =>
        ((List<object?>)AuthClient.Plain(body)!).Cast<Dictionary<string, object?>>().ToList();

    private static List<object?> Members(List<Dictionary<string, object?>> teams, Guid teamId) =>
        (List<object?>)teams.First(team => (string?)team["id"] == teamId.ToString())["members"]!;

    private static Dictionary<string, object?> Member(Guid id, string name) =>
        new() { ["id"] = id.ToString(), ["name"] = name };

    private async Task<Dictionary<string, object?>> Expected(Guid id, bool member, List<object?> members)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        var row = await connection.QuerySingleAsync<(string Name, string Description)>(
            "SELECT name, description FROM team WHERE id = @id", new { id });
        return new Dictionary<string, object?>
        {
            ["id"] = id.ToString(),
            ["name"] = row.Name,
            ["description"] = row.Description,
            ["member"] = member,
            ["members"] = members,
        };
    }
}
