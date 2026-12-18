using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Retrofit.Platform;

/// The body of a request, which Spring read from `application/json` only: another media type is a 415 (a request
/// without a content type and without a body is allowed when the body is optional) and a body that is empty, not JSON
/// or of the wrong shape is a 400. Read here rather than bound, because the framework answers a body of another media
/// type with a 405 once the route carries a body parameter.
internal static class RequestBodyReader
{
    public static async Task<T> Read<T>(HttpContext context)
        where T : class =>
        await Read<T>(context, required: true) ?? throw Unreadable();

    public static async Task<T?> Read<T>(HttpContext context, bool required)
        where T : class
    {
        if (await ReadJson(context, required) is not { } json)
        {
            return null;
        }

        try
        {
            return json.Deserialize<T>(context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions) ?? (required ? throw Unreadable() : null);
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    public static async Task<JsonElement?> ReadJson(HttpContext context, bool required)
    {
        var request = context.Request;
        var ct = context.RequestAborted;
        using var buffer = new MemoryStream();
        var json = MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            && mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
        if (!json && (required || !string.IsNullOrEmpty(request.ContentType)))
        {
            throw new BadHttpRequestException("Unsupported media type.", StatusCodes.Status415UnsupportedMediaType);
        }

        await request.Body.CopyToAsync(buffer, ct);
        if (buffer.Length == 0)
        {
            return required ? throw Unreadable() : null;
        }

        if (!json)
        {
            throw new BadHttpRequestException("Unsupported media type.", StatusCodes.Status415UnsupportedMediaType);
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
            return document.RootElement.ValueKind == JsonValueKind.Null && !required ? null : document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    public static ProblemException Unreadable() => ProblemException.MalformedRequest("The request body could not be read.");
}
