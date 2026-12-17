using Retrofit.Auth;
using Retrofit.Organization;
using Retrofit.Platform;

namespace Retrofit.Tests.Organization;

/// `CallerLookup.Current(Guid)`: who the signed-in user is, read fresh from `app_user`.
[Collection("retrofit")]
public class CallerLookupTests(RetrofitFactory factory)
{
    private readonly CallerLookup _callers = new(factory.DataSource);
    private readonly TestUsers _users = new(factory.DataSource);
    private readonly TestOrganizations _organizations = new(factory.DataSource);

    [Fact]
    public async Task CustomerIsResolvedWithTheirOrganization()
    {
        var organization = await _organizations.CreateOrganization("Caller-", 60);
        var customer = await _users.Create(Role.USER);
        await _organizations.MoveCustomer(customer.Id, organization);

        Assert.Equal(new Caller.Customer(customer.Id, organization), await _callers.Current(customer.Id));
    }

    [Fact]
    public async Task SupportUserIsResolvedAsSupport()
    {
        var support = await _users.Create(Role.SUPPORT);

        Assert.Equal(new Caller.Support(support.Id), await _callers.Current(support.Id));
    }

    [Fact]
    public async Task DisabledUserIsRefused()
    {
        var disabled = await _users.Create(Role.USER);
        await _users.Disable(disabled.Id);

        await AssertRefusedAsUnauthenticated(() => _callers.Current(disabled.Id));
    }

    [Fact]
    public async Task UnknownUserIsRefused()
    {
        await AssertRefusedAsUnauthenticated(() => _callers.Current(Guid.NewGuid()));
    }

    /// The same 401 that the enabled-user check answers for a session whose user is gone.
    private static async Task AssertRefusedAsUnauthenticated(Func<Task> lookup)
    {
        var refusal = await Assert.ThrowsAsync<ProblemException>(lookup);
        var expected = AuthProblems.Unauthenticated();
        Assert.Equal(401, refusal.Status);
        Assert.Equal("https://retrofit.app/problems/auth/unauthenticated", refusal.Type);
        Assert.Equal((expected.Status, expected.Type, expected.Title, expected.Detail),
            (refusal.Status, refusal.Type, refusal.Title, refusal.Detail));
    }
}
