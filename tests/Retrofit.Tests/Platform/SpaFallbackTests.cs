using System.Net;
using Retrofit.Auth;

namespace Retrofit.Tests.Platform;

/// Browser routes are forwarded to `index.html` while `/api/**` and asset requests keep their real responses. The shell
/// is the test fixture in src/test/resources/static.
[Collection("retrofit")]
public sealed class SpaFallbackTests(RetrofitFactory factory) : IDisposable
{
    private const string SpaShellMarker = "data-testid=\"spa-shell\"";

    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task DeepLinksServeTheShell()
    {
        foreach (var deepLink in new[] { "/login", "/tickets/123" })
        {
            var response = await AuthClient.Get(_http, deepLink);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"status of {deepLink} was {(int)response.StatusCode}");
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains(SpaShellMarker, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task UnknownApiPathsAndMissingAssetsAre404NotTheShell()
    {
        // Signed in so /api/unknown reaches routing (404) rather than the 401 entry point.
        var user = await new TestUsers(factory.DataSource).Create(Role.USER);
        var session = await factory.LoginAs(user);

        var unknownApi = await AuthClient.Get(_http, "/api/unknown", session);
        Assert.Equal(HttpStatusCode.NotFound, unknownApi.StatusCode);
        Assert.True(AuthClient.IsProblemJson(unknownApi));
        var unknownBody = await unknownApi.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SpaShellMarker, unknownBody);
        Assert.Contains("\"type\":\"https://retrofit.app/problems/not-found\"", unknownBody);

        var missingAsset = await AuthClient.Get(_http, "/assets/whatever.js");
        Assert.Equal(HttpStatusCode.NotFound, missingAsset.StatusCode);
        Assert.DoesNotContain(SpaShellMarker, await missingAsset.Content.ReadAsStringAsync());
    }
}
