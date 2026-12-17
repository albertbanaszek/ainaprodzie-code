using Microsoft.AspNetCore.StaticFiles;

namespace Retrofit.Platform;

/// The bundled SPA: static files from the web root, and the fallbacks of `SpaFallbackController`. A browser route
/// (`/login`, `/tickets/123`) gets `index.html` so client-side routing takes over; `/api`, `/actuator`, `/assets` and
/// anything that looks like a file keep their real 404.
internal static class StaticSite
{
    private static readonly string[] ExcludedFirstSegments = ["api", "actuator", "assets"];

    public static void UseFiles(WebApplication app)
    {
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
        app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
    }

    public static void MapFallbacks(WebApplication app) => app.MapFallback(context =>
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.Headers.Allow = "GET, HEAD";
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return Task.CompletedTask;
        }

        if (!IsBrowserRoute(context.Request.Path.Value ?? "/")
            || app.Environment.WebRootFileProvider.GetFileInfo("index.html") is not { Exists: true } shell)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        context.Response.ContentType = "text/html";
        return context.Response.SendFileAsync(shell);
    });

    private static bool IsBrowserRoute(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return true;
        }

        return !ExcludedFirstSegments.Contains(segments[0], StringComparer.OrdinalIgnoreCase)
            && !segments[0].Contains('.')
            && !segments[^1].Contains('.');
    }
}
