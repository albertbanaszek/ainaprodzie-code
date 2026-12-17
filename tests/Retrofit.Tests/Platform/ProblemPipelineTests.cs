using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Retrofit.Platform;

namespace Retrofit.Tests.Platform;

/// The problem pipeline on its own: a host on `TestServer` that calls `ProblemPipeline.Use` and maps throwaway
/// endpoints, so no database is involved. The expected texts are the golden captures of the Java app.
public sealed class ProblemPipelineTests : IAsyncLifetime
{
    private const string ProblemType = "https://retrofit.app/problems/";

    private WebApplication _app = null!;
    private FakeLogCollector _logs = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync() => await StartAsync(Environments.Production);

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task APreconditionFailureCarriesTheETagAndItsOwnSlug()
    {
        var response = await _client.GetAsync("/refusals/precondition-failed");

        var body = await ReadProblem(response, HttpStatusCode.PreconditionFailed);
        Assert.Equal("\"7\"", response.Headers.ETag?.Tag);
        Assert.Equal(ProblemType + "thing/modified", body.GetProperty("type").GetString());
        Assert.Equal(0, body.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task APreconditionRequiredKeepsItsSlugWithEmptyErrors()
    {
        var response = await _client.GetAsync("/refusals/precondition-required");

        var body = await ReadProblem(response, HttpStatusCode.PreconditionRequired);
        Assert.Equal(ProblemType + "thing/precondition-required", body.GetProperty("type").GetString());
        Assert.Equal(0, body.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task AValidationRefusalListsEveryFieldError()
    {
        var response = await _client.GetAsync("/refusals/validation");

        var body = await ReadProblem(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ProblemType + "validation", body.GetProperty("type").GetString());
        Assert.Equal("Validation failed", body.GetProperty("title").GetString());
        Assert.Equal("One or more request fields are invalid.", body.GetProperty("detail").GetString());
        var errors = body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString() + ":" + e.GetProperty("code").GetString());
        Assert.Equal(["size:size.invalid", "title:title.blank"], errors);
    }

    [Fact]
    public async Task ANonUuidIdIsAMalformedRequest()
    {
        var response = await _client.GetAsync("/things/not-a-uuid");

        var body = await ReadProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(ProblemType + "malformed-request", body.GetProperty("type").GetString());
        Assert.Equal("Malformed request", body.GetProperty("title").GetString());
        Assert.Equal("The request parameter 'id' could not be read.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AWrongMethodAnswers405WithAllow()
    {
        var response = await _client.PutAsync("/only-get", new StringContent(""));

        var body = await ReadProblem(response, HttpStatusCode.MethodNotAllowed);
        Assert.Equal(["GET"], response.Content.Headers.Allow);
        Assert.Equal(ProblemType + "method-not-allowed", body.GetProperty("type").GetString());
        Assert.Equal("Method Not Allowed", body.GetProperty("title").GetString());
        Assert.Equal("Method 'PUT' is not supported.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AWrongContentTypeAnswers415()
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, "/echo") { Content = new StringContent("{}", Encoding.UTF8, "text/plain") };

        var response = await _client.SendAsync(request);

        var body = await ReadProblem(response, HttpStatusCode.UnsupportedMediaType);
        Assert.Equal(ProblemType + "unsupported-media-type", body.GetProperty("type").GetString());
        Assert.Equal("Unsupported Media Type", body.GetProperty("title").GetString());
        Assert.Equal("Content-Type 'text/plain' is not supported.", body.GetProperty("detail").GetString());
        Assert.Equal("application/json", response.Headers.GetValues("Accept-Patch").Single());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task MalformedJsonIsAMalformedRequest(string environment)
    {
        await DisposeAsync();
        await StartAsync(environment);

        var response = await _client.PostAsync("/echo", new StringContent("{not json", Encoding.UTF8, "application/json"));

        var body = await ReadProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(ProblemType + "malformed-request", body.GetProperty("type").GetString());
        Assert.Equal("The request body could not be read.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AnUnparsableQueryParameterNamesTheParameterOnly()
    {
        await DisposeAsync();
        await StartAsync(Environments.Development);

        var response = await _client.GetAsync("/paged?page=abc");

        var body = await ReadProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal("The request parameter 'page' could not be read.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AnUnknownPathAnswers404WithTheGoldenDetail()
    {
        var response = await _client.GetAsync("/api/nope");

        var body = await ReadProblem(response, HttpStatusCode.NotFound);
        Assert.Equal(ProblemType + "not-found", body.GetProperty("type").GetString());
        Assert.Equal("Not Found", body.GetProperty("title").GetString());
        Assert.Equal("No static resource api/nope.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AnUnhandledExceptionAnswers500WithoutItsTextAndIsLogged()
    {
        var response = await _client.GetAsync("/boom");

        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadProblem(response, HttpStatusCode.InternalServerError, raw);
        Assert.Equal(ProblemType + "internal", body.GetProperty("type").GetString());
        Assert.Equal("Internal server error", body.GetProperty("title").GetString());
        Assert.Equal("An unexpected error occurred.", body.GetProperty("detail").GetString());
        Assert.DoesNotContain("secret database detail", raw);
        Assert.Contains(_logs.GetSnapshot(), r => r.Level == LogLevel.Error
            && r.Message == "Unhandled exception" && r.Exception?.Message == "secret database detail");
        Assert.Contains(_logs.GetSnapshot(), r => r.Message.StartsWith("Request refused: GET /boom -> 500 " + ProblemType + "internal principal=none"));
    }

    [Fact]
    public async Task ARefusalIsLoggedOnceWithoutItsDetailAndANotFoundAtDebug()
    {
        await _client.GetAsync("/refusals/precondition-required?secret=1");
        await _client.GetAsync("/api/nope");

        var refusals = _logs.GetSnapshot().Where(r => r.Message.StartsWith("Request refused")).ToList();
        Assert.Collection(refusals,
            r =>
            {
                Assert.Equal(LogLevel.Warning, r.Level);
                Assert.Equal("Request refused: GET /refusals/precondition-required -> 428 " + ProblemType + "thing/precondition-required principal=none", r.Message);
            },
            r => Assert.Equal(LogLevel.Debug, r.Level));
    }

    private async Task StartAsync(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddFakeLogging();
        builder.Logging.AddFilter(null, LogLevel.Debug);
        builder.Services.ConfigureHttpJsonOptions(Json.Configure);
        var app = builder.Build();
        ProblemPipeline.Use(app);

        app.MapGet("/refusals/precondition-failed", () => { throw ProblemException.PreconditionFailed("thing/modified", "Modified", "The thing changed.", "\"7\""); });
        app.MapGet("/refusals/precondition-required", () => { throw ProblemException.PreconditionRequired("thing/precondition-required", "Precondition required", "Send If-Match."); });
        app.MapGet("/refusals/validation", () =>
        {
            throw ProblemException.Validation([new FieldError("size", "size.invalid", "Must be between 1 and 100."), new FieldError("title", "title.blank", "Required.")]);
        });
        app.MapGet("/things/{id}", (string id) =>
            Guid.TryParse(id, out _) ? Results.Ok() : throw ProblemException.MalformedRequest("The request parameter 'id' could not be read."));
        app.MapGet("/only-get", () => "ok");
        app.MapPost("/echo", (Echo body) => body);
        app.MapMethods("/echo", ["PATCH"], (Echo body) => body);
        app.MapGet("/paged", (int page) => page);
        app.MapGet("/boom", () => { throw new InvalidOperationException("secret database detail"); });

        await app.StartAsync();
        _app = app;
        _logs = app.Services.GetFakeLogCollector();
        _client = app.GetTestClient();
    }

    private static async Task<JsonElement> ReadProblem(HttpResponseMessage response, HttpStatusCode status, string? raw = null)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.ToString());
        raw ??= await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("traceId", raw);
        Assert.DoesNotContain("instance", raw);
        using var document = JsonDocument.Parse(raw);
        var body = document.RootElement.Clone();
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        Assert.Equal(["type", "title", "status", "detail", "errors"], body.EnumerateObject().Select(p => p.Name));
        return body;
    }

    private sealed record Echo(string? Title);
}
