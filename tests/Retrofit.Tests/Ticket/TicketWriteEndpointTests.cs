using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Retrofit.Tests.Auth;

namespace Retrofit.Tests.Ticket;

/// The ticket writes over HTTP: the edges the controller owned (the PATCH media type, the refusal that depends on the body
/// alone, the missing `If-Match`, the headers of a created ticket) answered as the Java app answered them.
[Collection("retrofit")]
public class TicketWriteEndpointTests(RetrofitFactory factory) : IAsyncLifetime
{
    private const string Xsrf = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private HttpClient client = null!;
    private TestLogin support = null!;
    private TestLogin customer = null!;

    public Task DisposeAsync()
    {
        client.Dispose();
        return Task.CompletedTask;
    }

    public async Task InitializeAsync()
    {
        client = factory.Host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        support = await AuthClient.CreateUser(factory.DataSource, "SUPPORT");
        customer = await AuthClient.CreateUser(factory.DataSource);
    }

    [Fact]
    public async Task APatchWithTextPlainIsUnsupportedMediaType()
    {
        var session = await SignIn(support);

        using var response = await Send(HttpMethod.Patch, "/api/tickets/RET-1", session, "{\"priority\":\"HIGH\"}", "text/plain", "\"0\"");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("application/json", response.Headers.GetValues("Accept-Patch").Single());
        Assert.Equal("application/json", response.Headers.GetValues("Accept").Single());
        var body = await Json(response);
        Assert.Equal("https://retrofit.app/problems/unsupported-media-type", body.GetProperty("type").GetString());
        Assert.Equal("Content-Type 'text/plain' is not supported.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TheCombinedFieldErrorComesBeforeTheLookup()
    {
        var session = await SignIn(support);

        using var response = await Send(HttpMethod.Patch, "/api/tickets/RET-999999999", session,
            "{\"title\":\"New\",\"description\":\"Text\",\"priority\":\"HIGH\"}", "application/json", "\"0\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("https://retrofit.app/problems/validation", body.GetProperty("type").GetString());
        var errors = body.GetProperty("errors").EnumerateArray()
            .Select(error => (error.GetProperty("field").GetString(), error.GetProperty("code").GetString()))
            .ToList();
        Assert.Equal([("title", "field.not-combinable"), ("description", "field.not-combinable")], errors);
    }

    [Fact]
    public async Task APatchWithoutIfMatchIsPreconditionRequired()
    {
        var session = await SignIn(support);
        var created = await Create(await SignIn(customer));

        using var response = await Send(HttpMethod.Patch, "/api/tickets/" + created, session, "{\"priority\":\"HIGH\"}", "application/json", null);

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("https://retrofit.app/problems/ticket/precondition-required", body.GetProperty("type").GetString());
    }

    [Fact]
    public async Task CreateAnswersLocationAndETag()
    {
        var session = await SignIn(customer);

        using var response = await Send(HttpMethod.Post, "/api/tickets", session, "{\"title\":\"Cannot log in\",\"description\":\"Since Monday.\"}",
            "application/json", null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Json(response);
        var reference = body.GetProperty("summary").GetProperty("reference").GetString();
        Assert.Equal("/api/tickets/" + reference, response.Headers.Location!.OriginalString);
        Assert.Equal("\"0\"", response.Headers.ETag!.Tag);
        Assert.Equal(0, body.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task APostWithTextPlainIsUnsupportedMediaTypeNotMethodNotAllowed()
    {
        var session = await SignIn(customer);

        using var response = await Send(HttpMethod.Post, "/api/tickets", session, "{\"title\":\"x\"}", "text/plain", null);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    private async Task<string> Create(string session)
    {
        using var response = await Send(HttpMethod.Post, "/api/tickets", session, "{\"title\":\"A ticket\"}", "application/json", null);
        response.EnsureSuccessStatusCode();
        return (await Json(response)).GetProperty("summary").GetProperty("reference").GetString()!;
    }

    private async Task<string> SignIn(TestLogin user)
    {
        using var response = await AuthClient.Login(client, user.Email, user.Password);
        response.EnsureSuccessStatusCode();
        return AuthClient.CookieValue(response, "SESSION");
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string body, string contentType, string? ifMatch)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"SESSION={session}; XSRF-TOKEN={Xsrf}");
        request.Headers.Add("X-XSRF-TOKEN", Xsrf);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        request.Content = new StringContent(body, Encoding.UTF8);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
