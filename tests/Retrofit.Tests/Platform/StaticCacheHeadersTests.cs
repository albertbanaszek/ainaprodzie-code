using System.Net;

namespace Retrofit.Tests.Platform;

/// Cache headers on the served bundle: the shell and its deep links are never cached, content-hashed assets are cached
/// forever once they are actually served.
[Collection("retrofit")]
public sealed class StaticCacheHeadersTests(RetrofitFactory factory) : IDisposable
{
    private const string NoStore = "no-cache, no-store, max-age=0, must-revalidate";
    private const string Immutable = "public, max-age=31536000, immutable";

    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task TheShellAndItsDeepLinksAreNeverCached()
    {
        foreach (var path in new[] { "/", "/index.html", "/login" })
        {
            var response = await _http.GetAsync(path);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"status of {path} was {(int)response.StatusCode}");
            Assert.True(AuthClient.Header(response, "Cache-Control") == NoStore, $"Cache-Control of {path}");
        }
    }

    [Fact]
    public async Task HashedAssetsAreCachedForeverWhileTheApiStaysUncached()
    {
        var asset = await _http.GetAsync("/assets/index-deadbeef.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(Immutable, AuthClient.Header(asset, "Cache-Control"));

        var meta = await _http.GetAsync("/api/meta");
        Assert.Equal(HttpStatusCode.OK, meta.StatusCode);
        Assert.Equal(NoStore, AuthClient.Header(meta, "Cache-Control"));
    }

    [Fact]
    public async Task AMissingAssetIsNeverCached()
    {
        var missing = await _http.GetAsync("/assets/index-0ldhash.js");

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(NoStore, AuthClient.Header(missing, "Cache-Control"));
    }
}
