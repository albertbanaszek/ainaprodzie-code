namespace Retrofit.Organization;

/// Support sees every organization; a customer sees only their own, and never queries another one's id.
internal sealed class OrganizationAccess(OrganizationRepository organizations)
{
    public async Task<IReadOnlyList<Organization>> VisibleTo(Caller caller, CancellationToken ct = default)
    {
        switch (caller)
        {
            case Caller.Support:
                return await organizations.FindAll(ct);
            case Caller.Customer customer:
                var own = await organizations.FindById(customer.OrganizationId, ct);
                return own is null ? [] : [own];
            default:
                throw new InvalidOperationException($"Unknown caller {caller}.");
        }
    }

    public async Task<Organization> Get(Caller caller, Guid id, CancellationToken ct = default)
    {
        var organization = caller switch
        {
            Caller.Support => await organizations.FindById(id, ct),
            Caller.Customer customer => customer.OrganizationId == id ? await organizations.FindById(id, ct) : null,
            _ => throw new InvalidOperationException($"Unknown caller {caller}."),
        };
        return organization ?? throw OrganizationProblems.NotFound();
    }
}
