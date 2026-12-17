using Dapper;
using Npgsql;

namespace Retrofit.Organization;

internal sealed class OrganizationRepository(NpgsqlDataSource dataSource)
{
    private const string SelectOrganization =
        """
        SELECT id AS Id, name AS Name, first_response_sla_minutes AS FirstResponseSlaMinutes
        FROM organization
        """;

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = "";

        public int FirstResponseSlaMinutes { get; set; }

        public Organization ToRecord() => new(Id, Name, FirstResponseSlaMinutes);
    }

    public async Task<IReadOnlyList<Organization>> FindAll(CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            SelectOrganization + " ORDER BY lower(name)", cancellationToken: ct));
        return rows.Select(row => row.ToRecord()).ToList();
    }

    public async Task<Organization?> FindById(Guid id, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            SelectOrganization + " WHERE id = @id", new { id }, cancellationToken: ct));
        return row?.ToRecord();
    }
}
