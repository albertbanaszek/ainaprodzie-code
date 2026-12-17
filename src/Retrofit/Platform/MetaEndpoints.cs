using System.Reflection;

namespace Retrofit.Platform;

/// Service metadata, public because the SPA reads it before any session exists.
internal static class MetaEndpoints
{
    private const string Service = "retrofit";

    public static void Map(IEndpointRouteBuilder routes)
    {
        var apiVersion = typeof(MetaEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var meta = routes.MapGroup("/api/meta");
        meta.MapGet("", () => new MetaResponse(Service, apiVersion))
            .WithName("meta")
            .Produces<MetaResponse>(StatusCodes.Status200OK, "application/json");
    }

    /// `Service` is always retrofit, so a client can tell this service from a captive portal answering the same path.
    internal sealed record MetaResponse(string Service, string ApiVersion);
}
