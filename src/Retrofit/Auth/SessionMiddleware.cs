using System.Security.Claims;

namespace Retrofit.Auth;

/// Resolves the `SESSION` cookie into `HttpContext.User`, only where a rule can need the caller: `/api`, `/actuator` and
/// every non-GET request. Static and SPA GETs never touch the table, and an anonymous request never creates a session.
internal sealed class SessionMiddleware(RequestDelegate next, SessionStore store)
{
    public const string CookieName = "SESSION";

    public async Task Invoke(HttpContext context)
    {
        if (NeedsSession(context.Request) && context.Request.Cookies[CookieName] is { Length: > 0 } token
            && await store.Find(token, context.RequestAborted) is { } session)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, session.UserId.ToString()) };
            claims.AddRange(session.Roles.Select(role => new Claim(ClaimTypes.Role, role.ToString())));
            context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "session"));
        }

        await next(context);
    }

    /// The cookie of a fresh session: HttpOnly, Secure even on plain http (as the Java app sent it), Lax, no Max-Age.
    /// Written by hand because the golden attribute spelling is compared exactly.
    public static void WriteCookie(HttpContext context, string token) =>
        context.Response.Headers.Append("Set-Cookie", $"{CookieName}={token}; Path=/; Secure; HttpOnly; SameSite=Lax");

    /// Expires the cookie, as logout does: an empty value with `Max-Age=0` and an Expires in 1970.
    public static void ClearCookie(HttpContext context) =>
        context.Response.Headers.Append("Set-Cookie",
            $"{CookieName}=; Max-Age=0; Expires=Thu, 1 Jan 1970 00:00:00 GMT; Path=/; Secure; HttpOnly; SameSite=Lax");

    private static bool NeedsSession(HttpRequest request) =>
        !HttpMethods.IsGet(request.Method)
        || request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || request.Path.StartsWithSegments("/actuator", StringComparison.OrdinalIgnoreCase);
}
