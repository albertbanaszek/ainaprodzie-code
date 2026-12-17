using System.Text.Json;

namespace Retrofit.Platform;

/// The one place a problem body is written: `{type, title, status, detail, errors[]}` as `application/problem+json`,
/// with `errors` always present and no `instance`.
internal static class ProblemWriter
{
    private const string ProblemJson = "application/problem+json";

    private sealed record Body(string Type, string Title, int Status, string Detail, IReadOnlyList<FieldError> Errors);

    /// `contentType` is the media type as written: a problem answered by the filter chain names its charset, as Spring's
    /// `writeProblem` did, and one answered by the exception handler does not.
    public static Task WriteAsync(HttpContext context, ProblemException problem, string contentType = ProblemJson)
    {
        if (problem.ETag is not null)
        {
            context.Response.Headers.ETag = problem.ETag;
        }
        return WriteAsync(context, problem.Status, problem.Slug, problem.Title, problem.Detail, problem.Errors, contentType);
    }

    public static Task WriteAsync(HttpContext context, int status, string slug, string title, string detail,
        IReadOnlyList<FieldError>? errors = null, string contentType = ProblemJson)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        var body = new Body(ProblemException.TypeOf(slug), title, status, detail, errors ?? []);
        return JsonSerializer.SerializeAsync(context.Response.Body, body, Json.Options, context.RequestAborted);
    }
}
