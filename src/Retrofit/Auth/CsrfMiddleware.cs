using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace Retrofit.Auth;

/// Spring Security's SPA CSRF setup with a script-readable cookie: every response to a request without the `XSRF-TOKEN`
/// cookie sets a new one, and any method other than GET, HEAD, TRACE and OPTIONS must send the cookie's value back,
/// raw, in `X-XSRF-TOKEN`. The cookie is written by hand because the golden attribute spelling (`Path`, `SameSite`) and
/// the 1970 `Expires` of a cleared cookie are compared exactly.
internal sealed class CsrfMiddleware(RequestDelegate next)
{
    public const string CookieName = "XSRF-TOKEN";
    public const string HeaderName = "X-XSRF-TOKEN";

    public async Task Invoke(HttpContext context)
    {
        var cookie = context.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(cookie))
        {
            Rotate(context);
        }

        if (IsUnsafe(context.Request.Method) && !Matches(cookie, context.Request.Headers[HeaderName]))
        {
            await AuthProblems.Refuse(context, AuthProblems.Forbidden());
            return;
        }

        await next(context);
    }

    /// Replaces the cookie of this response with a new token, as a request without one and login do.
    public static void Rotate(HttpContext context) =>
        Write(context, $"{CookieName}={Guid.NewGuid()}; Path=/; SameSite=Lax");

    /// Expires the cookie, as logout does: an empty value and an Expires in 1970, no Max-Age.
    public static void Clear(HttpContext context) =>
        Write(context, $"{CookieName}=; Expires=Thu, 01 Jan 1970 00:00:10 GMT; Path=/; SameSite=Lax");

    private static void Write(HttpContext context, string cookie)
    {
        if (context.Request.IsHttps)
        {
            cookie += "; Secure";
        }

        var headers = context.Response.Headers;
        var kept = headers.SetCookie.Where(line => line?.StartsWith(CookieName + "=", StringComparison.Ordinal) != true);
        headers.SetCookie = new StringValues([.. kept, cookie]);
    }

    private static bool IsUnsafe(string method) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsTrace(method) && !HttpMethods.IsOptions(method);

    private static bool Matches(string? cookie, StringValues header)
    {
        if (string.IsNullOrEmpty(cookie) || header.Count != 1 || header[0] is not { Length: > 0 } sent)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(sent));
    }
}
