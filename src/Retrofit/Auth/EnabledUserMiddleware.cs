namespace Retrofit.Auth;

/// Re-checks the signed-in user's row on every `/api` request, so disabling or deleting a user ends their live sessions
/// at once rather than at the idle timeout. A missing or disabled user loses the session and gets the same 401
/// `auth/unauthenticated` as a caller without one. Paths are matched on the decoded `Request.Path`, so an encoded
/// `/%61pi/...` cannot slip past. Login and logout are skipped (login replaces the session anyway, and logout must stay
/// an idempotent 204), and so is the public `GET /api/meta`.
internal sealed class EnabledUserMiddleware(
    RequestDelegate next,
    UserRepository users,
    SessionStore sessions,
    ILogger<EnabledUserMiddleware> logger)
{
    public async Task Invoke(HttpContext context)
    {
        if (!Applies(context.Request) || SignedInUser.Id(context.User) is not { } id)
        {
            await next(context);
            return;
        }

        bool enabled;
        try
        {
            enabled = await users.FindById(id, context.RequestAborted) is { Enabled: true };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Signed-in user could not be checked");
            await Platform.ProblemException.Internal().WriteAsync(context);
            return;
        }

        if (!enabled)
        {
            logger.LogInformation("Signed-in user {Id} is disabled or removed: session invalidated", id);
            if (context.Request.Cookies[SessionMiddleware.CookieName] is { Length: > 0 } token)
            {
                await sessions.Delete(token, context.RequestAborted);
            }

            await AuthProblems.Refuse(context, AuthProblems.Unauthenticated());
            return;
        }

        await next(context);
    }

    private static bool Applies(HttpRequest request)
    {
        var path = request.Path;
        if (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var post = HttpMethods.IsPost(request.Method);
        return !(post && (RouteMatrix.Is(path, "/api/auth/login") || RouteMatrix.Is(path, "/api/auth/logout")))
            && !(HttpMethods.IsGet(request.Method) && RouteMatrix.Is(path, "/api/meta"));
    }

}
