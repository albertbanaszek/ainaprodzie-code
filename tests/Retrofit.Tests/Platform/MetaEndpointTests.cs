using System.Net;
using System.Text.Json;

namespace Retrofit.Tests.Platform;

[Collection("retrofit")]
public class MetaEndpointTests(RetrofitFactory factory)
{
    [Fact]
    public async Task MetaNamesTheServiceAndTheSnapshotVersion()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/meta");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("""{"service":"retrofit","apiVersion":"0.0.1-SNAPSHOT"}""", body.RootElement.GetRawText());
    }
}
