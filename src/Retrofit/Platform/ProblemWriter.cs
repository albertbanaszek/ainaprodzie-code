using System.Text.Json;

namespace Retrofit.Platform;

/// The one place a problem body is written: `{type, title, status, detail, errors[]}` as `application/problem+json`,
/// with `errors` always present and no `instance`.
internal static class ProblemWriter
{
    private sealed record Body(string Type, string Title, int Status, string Detail, IReadOnlyList<FieldError> Errors);

    public static Task WriteAsync(HttpContext context, ProblemException problem)
    {
        if (problem.ETag is not null)
        {
            context.Response.Headers.ETag = problem.ETag;
        }
        return WriteAsync(context, problem.Status, problem.Slug, problem.Title, problem.Detail, problem.Errors);
    }

    public static Task WriteAsync(HttpContext context, int status, string slug, string title, string detail,
        IReadOnlyList<FieldError>? errors = null)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        var body = new Body(ProblemException.TypeOf(slug), title, status, detail, errors ?? []);
        return JsonSerializer.SerializeAsync(context.Response.Body, body, Json.Options, context.RequestAborted);
    }
}
