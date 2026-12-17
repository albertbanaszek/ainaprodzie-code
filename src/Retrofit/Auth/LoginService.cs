using Retrofit.Platform;

namespace Retrofit.Auth;

/// Programmatic session login: authenticate, replace the session against fixation, set the cookie, and rotate the CSRF
/// token. Every authentication failure answers the same 401, so a caller cannot tell a wrong password from an unknown
/// or disabled user.
internal sealed class LoginService(UserRepository users, SessionStore sessions, ILogger<LoginService> logger)
{
    public async Task<UserRecord> Login(string email, string password, HttpContext context)
    {
        var ct = context.RequestAborted;
        UserRecord? user;
        try
        {
            user = await users.FindByEmail(email, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Authentication could not be checked");
            throw ProblemException.Internal();
        }

        // A disabled user is the same failure as an unknown one: no enumeration.
        if (user is not { Enabled: true })
        {
            PasswordVerifier.SpendTheCostOfACheck(password);
            throw InvalidCredentials();
        }

        if (!PasswordVerifier.Verify(password, user.PasswordHash))
        {
            throw InvalidCredentials();
        }

        // A new session row rather than a renamed one, so the pre-login token is dead the moment this response is sent.
        if (context.Request.Cookies[SessionMiddleware.CookieName] is { Length: > 0 } preLogin)
        {
            await sessions.Delete(preLogin, ct);
        }

        var token = await sessions.Create(user.Id, user.Roles.ToHashSet(), ct);
        CsrfMiddleware.Rotate(context);
        SessionMiddleware.WriteCookie(context, token);
        return user;
    }

    /// Idempotent: a request without a live session is already logged out. The CSRF cookie is cleared either way; the next
    /// request (the login screen's session probe) is issued a new one.
    public async Task Logout(HttpContext context)
    {
        var live = context.User.Identity?.IsAuthenticated == true
            && context.Request.Cookies[SessionMiddleware.CookieName] is { Length: > 0 };
        if (live)
        {
            await sessions.Delete(context.Request.Cookies[SessionMiddleware.CookieName]!, context.RequestAborted);
        }

        CsrfMiddleware.Clear(context);
        if (live)
        {
            SessionMiddleware.ClearCookie(context);
        }
    }

    private static ProblemException InvalidCredentials() =>
        ProblemException.Unauthorized("auth/invalid-credentials", "Invalid credentials", "Invalid email or password.");
}
