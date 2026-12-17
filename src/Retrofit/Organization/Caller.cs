namespace Retrofit.Organization;

/// The signed-in user and the organizations they may see, read fresh from `app_user` for each operation. Shared with
/// `Ticket`, which resolves its callers through `CallerLookup`.
internal abstract record Caller(Guid Id)
{
    /// Sees their own organization only.
    internal sealed record Customer(Guid Id, Guid OrganizationId) : Caller(Id);

    /// Sees every organization.
    internal sealed record Support(Guid Id) : Caller(Id);
}
