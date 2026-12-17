namespace Retrofit.Auth;

/// The authorization rules of `SecurityConfig`, first match wins, with case-insensitive path segments. Anything that is
/// not permitted answers 401 to an anonymous caller and 403 to a signed-in one. Outside `/api` and `/actuator` only
/// a GET is permitted: SPA deep links are arbitrary extension-less paths, so the GET rule must stay broad.
internal sealed class RouteMatrix(RequestDelegate next)
{
    private enum Access
    {
        Permit,
        Authenticated,
        Support,
        Deny,
    }

    public async Task Invoke(HttpContext context)
    {
        var user = context.User;
        var signedIn = user.Identity?.IsAuthenticated == true;
        var allowed = Required(context.Request) switch
        {
            Access.Permit => true,
            Access.Authenticated => signedIn,
            Access.Support => signedIn && user.IsInRole(nameof(Role.SUPPORT)),
            _ => false,
        };

        if (allowed)
        {
            await next(context);
            return;
        }

        await AuthProblems.Refuse(context, signedIn ? AuthProblems.Forbidden() : AuthProblems.Unauthenticated());
    }

    private static Access Required(HttpRequest request)
    {
        var path = request.Path;
        var post = HttpMethods.IsPost(request.Method);
        var get = HttpMethods.IsGet(request.Method);
        if (post && (Is(path, "/api/auth/login") || Is(path, "/api/auth/logout")))
        {
            return Access.Permit;
        }

        if (get && Is(path, "/api/meta"))
        {
            return Access.Permit;
        }

        if (path.StartsWithSegments("/api/teams", StringComparison.OrdinalIgnoreCase))
        {
            return Access.Support;
        }

        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return Access.Authenticated;
        }

        if (path.StartsWithSegments("/actuator/health", StringComparison.OrdinalIgnoreCase))
        {
            return Access.Permit;
        }

        if (path.StartsWithSegments("/actuator", StringComparison.OrdinalIgnoreCase))
        {
            return Access.Authenticated;
        }

        return get ? Access.Permit : Access.Deny;
    }

    internal static bool Is(PathString path, string exact) =>
        path.StartsWithSegments(exact, StringComparison.OrdinalIgnoreCase, out var rest) && rest.Value is null or "" or "/";
}
