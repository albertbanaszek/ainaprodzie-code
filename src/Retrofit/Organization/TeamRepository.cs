using Dapper;
using Npgsql;

namespace Retrofit.Organization;

internal sealed class TeamRepository(NpgsqlDataSource dataSource)
{
    private sealed class TeamRow
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = "";

        public string Description { get; set; } = "";

        public bool Member { get; set; }
    }

    private sealed class MemberRow
    {
        public Guid TeamId { get; set; }

        public Guid Id { get; set; }

        public string Name { get; set; } = "";
    }

    public async Task<IReadOnlyList<Team>> FindAllWithMembership(Guid userId, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var membersByTeam = await FindMembersByTeam(connection, ct);
        var rows = await connection.QueryAsync<TeamRow>(new CommandDefinition(
            """
            SELECT t.id AS Id, t.name AS Name, t.description AS Description,
                   EXISTS (SELECT 1 FROM app_user u WHERE u.id = @userId AND u.team_id = t.id) AS Member
            FROM team t
            ORDER BY lower(t.name)
            """,
            new { userId }, cancellationToken: ct));
        return rows
            .Select(row => new Team(row.Id, row.Name, row.Description, row.Member,
                membersByTeam.GetValueOrDefault(row.Id) ?? []))
            .ToList();
    }

    /// One query for every team, so the listing costs two queries however many teams there are.
    private static async Task<Dictionary<Guid, List<TeamMember>>> FindMembersByTeam(NpgsqlConnection connection, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<MemberRow>(new CommandDefinition(
            """
            SELECT team_id AS TeamId, id AS Id, display_name AS Name
            FROM app_user
            WHERE enabled AND team_id IS NOT NULL AND 'SUPPORT' = ANY (roles)
            ORDER BY lower(display_name), id
            """,
            cancellationToken: ct));
        return rows
            .GroupBy(row => row.TeamId)
            .ToDictionary(group => group.Key, group => group.Select(row => new TeamMember(row.Id, row.Name)).ToList());
    }
}
