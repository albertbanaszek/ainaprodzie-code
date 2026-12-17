using Retrofit.Platform;

namespace Retrofit.Auth;

/// The auth refusal bodies, kept next to each other: `Unauthenticated` is answered from the route matrix, the
/// enabled-user check and later from the caller lookup, so one definition keeps their bodies identical. The refusals of
/// the filter chain never reach `ProblemPipeline`, so `Refuse` logs them through the same `RefusalLog`: a caller with no
/// session is routine (every anonymous page load probes the session), so a 401 is logged at info and a 403, a CSRF
/// failure included, at warn.
internal static class AuthProblems
{
    private const string LoggerCategory = "Retrofit.Auth.AuthProblems";

    /// No session, or the session's user has since been disabled or removed.
    public static ProblemException Unauthenticated() =>
        ProblemException.Unauthorized("auth/unauthenticated", "Unauthenticated",
            "Authentication is required to access this resource.");

    public static ProblemException Forbidden() =>
        ProblemException.Forbidden("auth/forbidden", "Forbidden",
            "You do not have permission to perform this action.");

    public static Task Refuse(HttpContext context, ProblemException problem)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);
        RefusalLog.Log(logger, problem.Status == StatusCodes.Status401Unauthorized ? LogLevel.Information : LogLevel.Warning,
            context, problem.Status, problem.Type);
        return problem.WriteAsync(context);
    }
}
