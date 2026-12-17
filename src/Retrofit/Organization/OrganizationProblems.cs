using Retrofit.Platform;

namespace Retrofit.Organization;

internal static class OrganizationProblems
{
    /// The one body for an unknown id and for another organization's id, so neither reveals which it was.
    public static ProblemException NotFound() =>
        ProblemException.NotFound("organization/not-found", "Organization not found", "The organization was not found.");
}
