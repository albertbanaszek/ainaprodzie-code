namespace Retrofit.Platform;

/// The headers every response carries: the security set Spring Security writes, and the cache policy of the Java
/// `StaticCacheHeadersFilter`. `/assets/**` is content-hashed, so a served file is cached for a year, but a refusal for an
/// old hash must not be pinned. Everything else is never cached. Pragma and Expires belong to `/api` and `/actuator`,
/// the responses Spring Security's own writer handles.
internal static class ResponseHeaders
{
    private const string NoStore = "no-cache, no-store, max-age=0, must-revalidate";
    private const string Immutable = "public, max-age=31536000, immutable";

    public static void Use(WebApplication app) => app.Use((context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            Apply(context);
            return Task.CompletedTask;
        });
        return next(context);
    });

    private static void Apply(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["X-XSS-Protection"] = "0";
        headers.XFrameOptions = "DENY";
        if (context.Request.IsHttps)
        {
            headers.StrictTransportSecurity = "max-age=31536000 ; includeSubDomains";
        }

        var path = context.Request.Path;
        if (path.StartsWithSegments("/assets", StringComparison.OrdinalIgnoreCase) && path.Value!.Length > "/assets".Length + 1)
        {
            var status = context.Response.StatusCode;
            var served = status is >= 200 and < 300 or StatusCodes.Status304NotModified;
            headers.CacheControl = served ? Immutable : NoStore;
            return;
        }

        var apiOrActuator = path.Value is { } value
            && (value.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("/actuator/", StringComparison.OrdinalIgnoreCase));
        if (!apiOrActuator)
        {
            headers.CacheControl = NoStore;
        }
        else if (!headers.ContainsKey("Cache-Control"))
        {
            headers.CacheControl = NoStore;
            headers.Pragma = "no-cache";
            headers.Expires = "0";
        }
    }
}
