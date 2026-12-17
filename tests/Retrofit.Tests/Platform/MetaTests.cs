using System.Net;

namespace Retrofit.Tests.Platform;

/// Service metadata, read by the SPA before any session exists.
[Collection("retrofit")]
public sealed class MetaTests(RetrofitFactory factory) : IDisposable
{
    private const string NoStore = "no-cache, no-store, max-age=0, must-revalidate";

    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task NamesTheServiceAndItsFilteredVersionToAnonymousCallers()
    {
        var response = await _http.GetAsync("/api/meta");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (Dictionary<string, object?>)AuthClient.Plain(await AuthClient.Body(response))!;
        Assert.Equal(["apiVersion", "service"], body.Keys.Order());
        Assert.Equal("retrofit", body["service"]);
        Assert.Equal("0.0.1-SNAPSHOT", body["apiVersion"]);
        Assert.Equal(NoStore, AuthClient.Header(response, "Cache-Control"));
    }
}
