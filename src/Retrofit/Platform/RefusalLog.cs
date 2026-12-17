using System.Security.Claims;

namespace Retrofit.Platform;

/// The one log line for a refused request, shared by every writer of a problem so they cannot drift apart: the
/// slug, the path and the principal only, never the request body, the problem detail or the query string. An
/// anonymous caller is logged as `none`. Each caller picks the level.
internal static class RefusalLog
{
    public static void Log(ILogger logger, LogLevel level, HttpContext context, int status, string type)
    {
        // The encoded path: a decoded one could carry line breaks into the log.
        logger.Log(level, "Request refused: {method} {path} -> {status} {type} principal={principal}",
            context.Request.Method, context.Request.Path.ToUriComponent(), status, type, PrincipalName(context.User));
    }

    private static string PrincipalName(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "none" : "none";
}
