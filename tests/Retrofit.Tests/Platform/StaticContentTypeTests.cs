using System.Net;

namespace Retrofit.Tests.Platform;

/// Content types on the served bundle, decided by the static file middleware's MIME table.
[Collection("retrofit")]
public sealed class StaticContentTypeTests(RetrofitFactory factory) : IDisposable
{
    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task TheManifestIsServedAsAManifestAndTheShellAsHtml()
    {
        var manifest = await _http.GetAsync("/manifest.webmanifest");
        var shell = await _http.GetAsync("/index.html");

        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        Assert.Equal("text/html", shell.Content.Headers.ContentType?.MediaType);
    }
}
