using System.Text.RegularExpressions;
using Microsoft.Net.Http.Headers;

namespace Retrofit.Platform;

/// Turns every refusal the framework or an endpoint produces into the shared problem+json body, with the slugs, titles and
/// details of the Java `ProblemDetailAdvice`: a thrown `ProblemException`, an unreadable request (400), a bodiless
/// 404, 405 or 415 written by routing or the binder, and any unexpected exception (500 `internal`, nothing about the cause
/// in the body). Each refusal is logged once through `RefusalLog`: DEBUG for a 404 (any caller can mint one), WARN otherwise.
internal static partial class ProblemPipeline
{
    private const string LoggerCategory = "Retrofit.Platform.ProblemPipeline";

    private const string UnreadableBody = "The request body could not be read.";

    public static void Use(WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);

        // Not `UseExceptionHandler`: it strips ETag, Cache-Control, Pragma and Expires when the response starts, which
        // would drop the ETag of a 412, and it keeps no header a caller set before the failure.
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception error) when (!context.Response.HasStarted)
            {
                context.Response.Headers.ContentLength = null;
                await HandleExceptionAsync(context, logger, error);
            }
        });
        app.UseStatusCodePages(context => HandleStatusCodeAsync(context.HttpContext, logger));
    }

    private static Task HandleExceptionAsync(HttpContext context, ILogger logger, Exception error)
    {
        switch (error)
        {
            case ProblemException problem:
                return Refuse(context, logger, problem);
            case BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest } bad:
                // The message quotes the offending value, so it is never echoed and never logged.
                return Refuse(context, logger, ProblemException.MalformedRequest(MalformedDetail(bad)));
            case BadHttpRequestException bad:
                return RefuseStatus(context, logger, bad.StatusCode);
            default:
                logger.LogError(error, "Unhandled exception");
                return Refuse(context, logger, ProblemException.Internal());
        }
    }

    private static Task HandleStatusCodeAsync(HttpContext context, ILogger logger) =>
        RefuseStatus(context, logger, context.Response.StatusCode);

    /// A bodiless framework status: the slug, title and detail Spring derived for the same refusal.
    private static Task RefuseStatus(HttpContext context, ILogger logger, int status)
    {
        var response = context.Response;
        switch (status)
        {
            case StatusCodes.Status400BadRequest:
                return Refuse(context, logger, ProblemException.MalformedRequest(UnreadableBody));
            case StatusCodes.Status404NotFound:
                return Write(context, logger, status, "not-found", "Not Found",
                    $"No static resource {context.Request.Path.Value?.TrimStart('/')}.");
            case StatusCodes.Status405MethodNotAllowed:
                return Write(context, logger, status, "method-not-allowed", "Method Not Allowed",
                    $"Method '{context.Request.Method}' is not supported.");
            case StatusCodes.Status415UnsupportedMediaType:
                response.Headers.Accept = "application/json";
                if (HttpMethods.IsPatch(context.Request.Method))
                {
                    response.Headers["Accept-Patch"] = "application/json";
                }
                return Write(context, logger, status, "unsupported-media-type", "Unsupported Media Type",
                    $"Content-Type '{MediaTypeOf(context.Request.ContentType)}' is not supported.");
            default:
                var title = ReasonOf(status);
                return Write(context, logger, status, $"http-{status}", title, title);
        }
    }

    private static Task Refuse(HttpContext context, ILogger logger, ProblemException problem)
    {
        RefusalLog.Log(logger, problem.Status == StatusCodes.Status404NotFound ? LogLevel.Debug : LogLevel.Warning,
            context, problem.Status, problem.Type);
        return ProblemWriter.WriteAsync(context, problem);
    }

    private static Task Write(HttpContext context, ILogger logger, int status, string slug, string title, string detail)
    {
        RefusalLog.Log(logger, status == StatusCodes.Status404NotFound ? LogLevel.Debug : LogLevel.Warning,
            context, status, ProblemException.TypeOf(slug));
        return ProblemWriter.WriteAsync(context, status, slug, title, detail);
    }

    /// A parameter the binder could not convert is named, as Spring named it; the value never is.
    private static string MalformedDetail(BadHttpRequestException bad)
    {
        var match = BindingFailure().Match(bad.Message);
        return match.Success ? $"The request parameter '{match.Groups[1].Value}' could not be read." : UnreadableBody;
    }

    private static string MediaTypeOf(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed) && parsed.MediaType.HasValue
            ? parsed.MediaType.Value!
            : contentType ?? "";

    private static string ReasonOf(int status) =>
        Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } phrase
            ? phrase
            : $"HTTP {status}";

    // `Failed to bind parameter "int page" from "abc".`
    [GeneratedRegex("^Failed to bind parameter \"[^\"]*? (\\w+)\" from ")]
    private static partial Regex BindingFailure();
}
