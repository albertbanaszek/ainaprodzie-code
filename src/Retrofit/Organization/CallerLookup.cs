using System.Security.Claims;
using Dapper;
using Npgsql;
using Retrofit.Auth;

namespace Retrofit.Organization;

/// Resolves the signed-in user, once per operation, for organizations and tickets alike.
internal sealed class CallerLookup(NpgsqlDataSource dataSource)
{
    private sealed class Row
    {
        public string Role { get; set; } = "";

        public Guid? OrganizationId { get; set; }
    }

    /// The session principal's name identifier is the user id, never the email. A principal without one is refused as
    /// unauthenticated.
    public Task<Caller> Current(ClaimsPrincipal principal, CancellationToken ct = default) =>
        Current(Id(principal), ct);

    /// The signed-in user's id read off the principal without a database read, for a caller that hands it to a service
    /// which resolves the user itself.
    public static Guid Id(ClaimsPrincipal principal) => SignedInUser.Id(principal) ?? throw AuthProblems.Unauthenticated();

    /// The schema gives every user exactly one role, and a customer always has an organization. A user disabled or
    /// removed since the enabled-user check admitted the request, or an id with no user at all, is refused with the same
    /// 401 body that check answers. Unlike the check, it leaves the session alone, which the check then ends on the
    /// caller's next request.
    public async Task<Caller> Current(Guid userId, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            "SELECT roles[1] AS Role, organization_id AS OrganizationId FROM app_user WHERE id = @id AND enabled",
            new { id = userId }, cancellationToken: ct));
        if (row is null)
        {
            throw AuthProblems.Unauthenticated();
        }

        return Enum.Parse<Role>(row.Role) switch
        {
            Role.USER => new Caller.Customer(userId, row.OrganizationId!.Value),
            Role.SUPPORT => new Caller.Support(userId),
            var other => throw new InvalidOperationException($"Unknown role {other}."),
        };
    }
}
