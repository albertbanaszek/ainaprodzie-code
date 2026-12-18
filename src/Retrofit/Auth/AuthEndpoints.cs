using Retrofit.Platform;

namespace Retrofit.Auth;

/// Session-cookie authentication: login, logout, the signed-in user and the language preference. Who may call what is
/// decided by the route matrix before an endpoint runs.
internal static class AuthEndpoints
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var auth = routes.MapGroup("/api/auth");
        auth.MapPost("/login", Login)
            .WithName("login")
            .Produces<SessionUser>(StatusCodes.Status200OK, "application/json");
        auth.MapPost("/logout", Logout)
            .WithName("logout")
            .Produces(StatusCodes.Status204NoContent);
        auth.MapGet("/session", Session)
            .WithName("session")
            .Produces<SessionUser>(StatusCodes.Status200OK, "application/json");
        auth.MapPut("/language", ChangeLanguage)
            .WithName("language")
            .Produces(StatusCodes.Status204NoContent);
    }

    // Deliberately no validation of the fields: a blank or missing one must reach the login and get the same 401 as a
    // wrong password, not a 400 that tells the caller which part was wrong.
    internal sealed record LoginRequest(string? Email, string? Password);

    // An open string rather than `Language`: the preference owns the allowlist and answers 422, not a 400 parse error.
    internal sealed record LanguageRequest(string? Language);

    internal sealed record SessionUser(Guid Id, string Email, string DisplayName, IReadOnlyList<Role> Roles, Language Language)
    {
        public static SessionUser Of(UserRecord user) => new(user.Id, user.Email, user.DisplayName, user.Roles, user.Language);
    }

    private static async Task<SessionUser> Login(HttpContext context, LoginService login)
    {
        var body = await RequestBodyReader.Read<LoginRequest>(context);
        return SessionUser.Of(await login.Login(body.Email ?? "", body.Password ?? "", context));
    }

    private static async Task<IResult> Logout(HttpContext context, LoginService login)
    {
        await login.Logout(context);
        return TypedResults.NoContent();
    }

    private static async Task<SessionUser> Session(HttpContext context, UserRepository users)
    {
        var id = SignedInUser.Id(context.User) ?? throw AuthProblems.Unauthenticated();
        return await users.FindById(id, context.RequestAborted) is { Enabled: true } user
            ? SessionUser.Of(user)
            : throw AuthProblems.Unauthenticated();
    }

    private static async Task<IResult> ChangeLanguage(HttpContext context, LanguagePreference preference)
    {
        var body = await RequestBodyReader.Read<LanguageRequest>(context);
        var id = SignedInUser.Id(context.User) ?? throw AuthProblems.Unauthenticated();
        await preference.Change(id, body.Language, context.RequestAborted);
        return TypedResults.NoContent();
    }
}
