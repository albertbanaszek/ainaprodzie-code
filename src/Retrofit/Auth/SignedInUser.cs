using System.Security.Claims;

namespace Retrofit.Auth;

/// What the session middleware put on `HttpContext.User`, read back for the features that need the caller.
internal static class SignedInUser
{
    public static Guid? Id(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
