using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Retrofit.Platform;
using Retrofit.Ticket;

namespace Retrofit.Tests.Platform;

public class JsonTests
{
    private enum Priority { NORMAL, HIGH }

    private enum Language { en, pl }

    private sealed record Sample(string? Category, Priority Priority, Language Language, DateTimeOffset At);

    // golden-responses/README.md: instant-fraction-0, -3, -6 (evidence ticket-instants.http.txt)
    [Theory]
    [InlineData("2026-12-01T10:00:00Z", "2026-12-01T10:00:00Z")]
    [InlineData("2026-12-01T10:00:00.120Z", "2026-12-01T10:00:00.120Z")]
    [InlineData("2026-12-01T10:30:00.123456Z", "2026-12-01T10:30:00.123456Z")]
    [InlineData("2026-12-01T11:00:00.5+01:00", "2026-12-01T10:00:00.500Z")]
    public void InstantsAreUtcWithZAndTheCapturedFractionDigits(string input, string written)
    {
        Assert.True(InstantConverter.TryParse(input, out var instant, out var outOfRange));
        Assert.False(outOfRange);
        Assert.Equal($"\"{written}\"", JsonSerializer.Serialize(instant, Json.Options));
    }

    [Theory]
    [InlineData("2026-11-10")]
    [InlineData("10000-01-01T00:00:00Z")]
    public void InstantsReadOnlyWhatSpringAccepted(string input) =>
        Assert.False(InstantConverter.TryParse(input, out _, out _));

    [Fact]
    public void ASignedYearBeyond9999IsReportedOutOfRange()
    {
        Assert.True(InstantConverter.TryParse("+10000-01-01T00:00:00Z", out _, out var outOfRange));
        Assert.True(outOfRange);
    }

    [Fact]
    public void NullsAreWrittenAndNamesAreCamelCase()
    {
        var json = JsonSerializer.Serialize(
            new Sample(null, Priority.HIGH, Language.pl, DateTimeOffset.UnixEpoch), Json.Options);
        Assert.Equal(
            """{"category":null,"priority":"HIGH","language":"pl","at":"1970-01-01T00:00:00Z"}""", json);
    }

    [Fact]
    public void EnumsUseTheJavaNames()
    {
        Assert.Equal("\"NORMAL\"", JsonSerializer.Serialize(Priority.NORMAL, Json.Options));
        Assert.Equal("\"en\"", JsonSerializer.Serialize(Language.en, Json.Options));
        Assert.Equal(Language.pl, JsonSerializer.Deserialize<Language>("\"pl\"", Json.Options));
    }

    [Fact]
    public void NonAsciiAndHtmlCharactersAreNotEscaped()
    {
        Assert.Equal("\"Zażółć <b>&amp;</b> 😀\"", JsonSerializer.Serialize("Zażółć <b>&amp;</b> 😀", Json.Options));
    }

    // golden-responses/request-hash.txt: the array Jackson hashed, [operation, reference, title, description, category]
    [Fact]
    public void TheRequestHashMatchesTheJavaVector()
    {
        var request = new CreateTicketRequest(
            "Zażółć <b>&amp;</b> gęślą", "Golden capture of the request hash.", null);
        var canonical = JsonSerializer.Serialize(
            new object?[] { "create-ticket", null, request.Title, request.Description, request.Category }, Json.Options);
        Assert.Equal("""["create-ticket",null,"Zażółć <b>&amp;</b> gęślą","Golden capture of the request hash.",null]""", canonical);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        Assert.Equal("2722ffea2caff03151ad5dc3f2d43fccc4eafd1b3fbc1eff64720626c8aa9555", hash);
        Assert.Equal(hash,
            new IdempotencyKeys(Json.Options).RequestHash("create-ticket", null, request.Title, request.Description, request.Category));
    }
}
