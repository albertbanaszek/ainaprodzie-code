using System.Net;

namespace Retrofit.Tests.Platform;

[Collection("retrofit")]
public class HealthTests(RetrofitFactory factory)
{
    private const string ContentType = "application/vnd.spring-boot.actuator.v3+json";

    [Fact]
    public async Task HealthChecksTheDatabaseAndAnswersUp()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/actuator/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Equal("""{"groups":["liveness","readiness"],"status":"UP"}""", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/actuator/health/liveness")]
    [InlineData("/actuator/health/readiness")]
    public async Task ProbesAnswerUp(string path)
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Equal("""{"status":"UP"}""", await response.Content.ReadAsStringAsync());
    }
}
