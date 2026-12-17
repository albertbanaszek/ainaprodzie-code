using Retrofit.Auth;

namespace Retrofit.Organization;

/// Support teams, gated to SUPPORT by the route matrix, not here.
internal static class TeamEndpoints
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var teams = routes.MapGroup("/api/teams");
        teams.MapGet("", ListTeams)
            .WithName("listTeams")
            .Produces<IReadOnlyList<Team>>(StatusCodes.Status200OK, "application/json");
    }

    private static async Task<IReadOnlyList<Team>> ListTeams(HttpContext context, TeamRepository teams)
    {
        var id = SignedInUser.Id(context.User) ?? throw AuthProblems.Unauthenticated();
        return await teams.FindAllWithMembership(id, context.RequestAborted);
    }
}
