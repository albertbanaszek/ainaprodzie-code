namespace Retrofit.Platform;

/// Typed application errors carrying their own problem+json body, so the exception handler needs no per-feature
/// knowledge. The type URI is always `https://retrofit.app/problems/<slug>`; the slug is the stable contract the
/// SPA switches on.
internal sealed class ProblemException : Exception
{
    public const string TypeBase = "https://retrofit.app/problems/";

    private ProblemException(int status, string slug, string title, string detail, IReadOnlyList<FieldError> errors, string? eTag = null)
        : base(detail)
    {
        Status = status;
        Slug = slug;
        Title = title;
        Detail = detail;
        Errors = errors;
        ETag = eTag;
    }

    public int Status { get; }

    public string Slug { get; }

    public string Title { get; }

    public string Detail { get; }

    public IReadOnlyList<FieldError> Errors { get; }

    /// The current entity tag, already quoted, on a 412.
    public string? ETag { get; }

    public string Type => TypeOf(Slug);

    /// Writes this problem as the response body, for code outside the exception handler (a filter that answers itself),
    /// with the charset the Java filter chain named in the content type.
    public Task WriteAsync(HttpContext context) =>
        ProblemWriter.WriteAsync(context, this, "application/problem+json;charset=UTF-8");

    public static string TypeOf(string slug) => TypeBase + slug;

    /// The request needs a session the caller does not have, or no longer has.
    public static ProblemException Unauthorized(string slug, string title, string detail) =>
        new(StatusCodes.Status401Unauthorized, slug, title, detail, []);

    /// The resource does not exist, or exists but the caller may not learn that it does.
    public static ProblemException NotFound(string slug, string title, string detail) =>
        new(StatusCodes.Status404NotFound, slug, title, detail, []);

    /// The caller is known and the resource visible, but this operation is not theirs to perform.
    public static ProblemException Forbidden(string slug, string title, string detail) =>
        new(StatusCodes.Status403Forbidden, slug, title, detail, []);

    /// The request is valid but the resource's current state rules it out.
    public static ProblemException Conflict(string slug, string title, string detail) =>
        new(StatusCodes.Status409Conflict, slug, title, detail, []);

    /// The caller's `If-Match` names a stale version; `eTag` is the current entity tag, already quoted.
    public static ProblemException PreconditionFailed(string slug, string title, string detail, string eTag) =>
        new(StatusCodes.Status412PreconditionFailed, slug, title, detail, [], eTag);

    /// A conditional operation arrived without the `If-Match` it requires.
    public static ProblemException PreconditionRequired(string slug, string title, string detail) =>
        new(StatusCodes.Status428PreconditionRequired, slug, title, detail, []);

    /// A 422 that is not about individual fields, so it carries its own slug instead of `validation`.
    public static ProblemException Unprocessable(string slug, string title, string detail) =>
        new(StatusCodes.Status422UnprocessableEntity, slug, title, detail, []);

    public static ProblemException Validation(IReadOnlyList<FieldError> errors) =>
        new(StatusCodes.Status422UnprocessableEntity, "validation", "Validation failed",
            "One or more request fields are invalid.", errors);

    /// The 400 for a body or parameter the binder cannot read. The detail names the parameter at most, never the value.
    public static ProblemException MalformedRequest(string detail) =>
        new(StatusCodes.Status400BadRequest, "malformed-request", "Malformed request", detail, []);

    /// The 500 answered for every unexpected failure: nothing about the cause reaches the caller.
    public static ProblemException Internal() =>
        new(StatusCodes.Status500InternalServerError, "internal", "Internal server error",
            "An unexpected error occurred.", []);
}
