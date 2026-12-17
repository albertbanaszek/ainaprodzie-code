using Retrofit.Platform;

namespace Retrofit.Organization;

/// Customer organizations: support sees all of them, a customer only their own.
internal static class OrganizationEndpoints
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var organizations = routes.MapGroup("/api/organizations");
        organizations.MapGet("", ListOrganizations)
            .WithName("listOrganizations")
            .Produces<IReadOnlyList<Organization>>(StatusCodes.Status200OK, "application/json");
        organizations.MapGet("/{id}", GetOrganization)
            .WithName("getOrganization")
            .Produces<Organization>(StatusCodes.Status200OK, "application/json");
    }

    private static async Task<IReadOnlyList<Organization>> ListOrganizations(
        HttpContext context, CallerLookup callers, OrganizationAccess access)
    {
        var caller = await callers.Current(context.User, context.RequestAborted);
        return await access.VisibleTo(caller, context.RequestAborted);
    }

    // The id stays a raw string: a malformed one is the 400 of every other bad parameter, not the 404 of a route constraint.
    private static async Task<Organization> GetOrganization(
        string id, HttpContext context, CallerLookup callers, OrganizationAccess access)
    {
        if (!Guid.TryParseExact(id, "D", out var organizationId))
        {
            throw ProblemException.MalformedRequest("The request parameter 'id' could not be read.");
        }

        var caller = await callers.Current(context.User, context.RequestAborted);
        return await access.Get(caller, organizationId, context.RequestAborted);
    }
}
