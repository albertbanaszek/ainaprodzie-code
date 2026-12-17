using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Json;

namespace Retrofit.Platform;

/// The one JSON setup, used for HTTP bodies and for the idempotency hash. It reproduces what Jackson wrote and read.
internal static class Json
{
    public static JsonSerializerOptions Options { get; } = Create();

    /// Copies the shared settings into the options ASP.NET Core uses for request and response bodies.
    public static void Configure(JsonOptions options) => Apply(options.SerializerOptions);

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Apply(options);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static void Apply(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PropertyNameCaseInsensitive = false;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip;
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new InstantConverter());
        options.Converters.Add(new JavaStringConverter());
    }

    /// `UnsafeRelaxedJsonEscaping` still escapes characters outside the Basic Multilingual Plane (an emoji becomes a
    /// surrogate-pair escape), which Jackson writes as is. Strings holding such a character are written raw here, with the
    /// rest escaped as before; any other string takes the built-in path.
    private sealed class JavaStringConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            if (!value.Any(char.IsHighSurrogate))
            {
                writer.WriteStringValue(value);
                return;
            }

            var text = new System.Text.StringBuilder("\"");
            var start = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    text.Append(JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(value[start..i]));
                    text.Append(value, i, 2);
                    i++;
                    start = i + 1;
                }
            }
            text.Append(JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(value[start..])).Append('"');
            writer.WriteRawValue(text.ToString(), skipInputValidation: true);
        }
    }
}
