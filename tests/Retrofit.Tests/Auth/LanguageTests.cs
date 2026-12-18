using System.Net;
using System.Text.Json;
using Retrofit.Auth;

namespace Retrofit.Tests.Auth;

/// `PUT /api/auth/language` over the real server: storage, the session view of it, and validation.
[Collection("retrofit")]
public sealed class LanguageTests(RetrofitFactory factory) : IDisposable
{
    private const string Problems = "https://retrofit.app/problems/";

    private readonly TestUsers _users = new(factory.DataSource);
    private readonly HttpClient _http = factory.Http();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task StoredLanguageShowsInTheSessionWithoutANewLogin()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        var response = await PutLanguage(session, """{"language":"pl"}""");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var body = await AuthClient.Body(await AuthClient.Get(_http, "/api/auth/session", session));
        Assert.Equal("pl", body.GetProperty("language").GetString());
        Assert.Equal("pl", await StoredLanguage(user.Id));
    }

    [Fact]
    public async Task UpdatingTheLanguageAdvancesUpdatedAt()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);
        // The test row is stamped by the database clock, the update by the host's; the container's clock can run ahead.
        await factory.Scalar<int>("UPDATE app_user SET updated_at = now() - interval '1 day' WHERE id = @id RETURNING 1", new { id = user.Id });
        var before = await UpdatedAt(user.Id);

        await PutLanguage(session, """{"language":"pl"}""");

        Assert.True(await UpdatedAt(user.Id) > before);
    }

    [Fact]
    public async Task UnknownLanguageIsAValidationProblem()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        var response = await PutLanguage(session, """{"language":"de"}""");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True(AuthClient.IsProblemJson(response));
        var body = await AuthClient.Body(response);
        Assert.Equal(Problems + "validation", body.GetProperty("type").GetString());
        var error = body.GetProperty("errors")[0];
        Assert.Equal("language", error.GetProperty("field").GetString());
        Assert.Equal("language.unknown", error.GetProperty("code").GetString());
        Assert.Equal("en", await StoredLanguage(user.Id));
    }

    [Fact]
    public async Task BlankOrNullLanguageIsRequired()
    {
        var user = await _users.Create(Role.USER);
        var session = await factory.LoginAs(user);

        foreach (var json in new[] { """{"language":""}""", """{"language":null}""" })
        {
            var response = await PutLanguage(session, json);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var error = (await AuthClient.Body(response)).GetProperty("errors")[0];
            Assert.Equal("language", error.GetProperty("field").GetString());
            Assert.Equal("field.required", error.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task LanguageBodyOfAnotherMediaTypeIsUnsupportedMediaType()
    {
        var session = await factory.LoginAs(await _users.Create(Role.USER));
        var csrf = await AuthClient.PrimeCsrf(_http);
        var request = AuthClient.Request(HttpMethod.Put, "/api/auth/language", $"{csrf.Cookie}; SESSION={session}", csrf.Header);
        request.Content = new StringContent("""{"language":"pl"}""", System.Text.Encoding.UTF8, "text/plain");

        var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(Problems + "unsupported-media-type", (await AuthClient.Body(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task AnonymousLanguageChangeIsUnauthorized()
    {
        var response = await PutLanguage(null, """{"language":"pl"}""");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<HttpResponseMessage> PutLanguage(string? session, string json)
    {
        var csrf = await AuthClient.PrimeCsrf(_http);
        var cookies = session is null ? csrf.Cookie : $"{csrf.Cookie}; SESSION={session}";
        return await _http.SendAsync(AuthClient.Request(HttpMethod.Put, "/api/auth/language", cookies, csrf.Header, json));
    }

    private Task<string> StoredLanguage(Guid id) =>
        factory.Scalar<string>("SELECT language FROM app_user WHERE id = @id", new { id });

    private Task<DateTime> UpdatedAt(Guid id) =>
        factory.Scalar<DateTime>("SELECT updated_at FROM app_user WHERE id = @id", new { id });
}
