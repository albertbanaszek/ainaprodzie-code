using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Retrofit.Platform;

/// Writes an instant as Java's `DateTimeFormatter.ISO_INSTANT` does: UTC with `Z`, and a fraction of 0, 3, 6 or 9 digits.
internal sealed partial class InstantConverter : JsonConverter<DateTimeOffset>
{
    // ISO_INSTANT: an unsigned year has exactly 4 digits, a signed one 4 to 10; seconds are optional; the offset
    // is `Z` or a numeric one. A date alone is not an instant.
    [GeneratedRegex(
        @"^(?<year>[+-]\d{4,10}|\d{4})-(?<month>\d{2})-(?<day>\d{2})T(?<hour>\d{2}):(?<minute>\d{2})(?::(?<second>\d{2})(?:\.(?<fraction>\d{1,9}))?)?(?<offset>Z|[+-]\d{2}:\d{2}(?::\d{2})?)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex IsoInstant();

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && TryParse(reader.GetString(), out var value, out var outOfRange)
            && !outOfRange)
        {
            return value;
        }
        throw new JsonException("The value is not an instant.");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Format(value));

    public static string Format(DateTimeOffset instant)
    {
        var utc = instant.UtcDateTime;
        var nanos = utc.Ticks % TimeSpan.TicksPerSecond * 100;
        var fraction = nanos switch
        {
            0 => "",
            _ when nanos % 1_000_000 == 0 => "." + (nanos / 1_000_000).ToString("D3", CultureInfo.InvariantCulture),
            _ when nanos % 1_000 == 0 => "." + (nanos / 1_000).ToString("D6", CultureInfo.InvariantCulture),
            _ => "." + nanos.ToString("D9", CultureInfo.InvariantCulture),
        };
        return utc.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss", CultureInfo.InvariantCulture) + fraction + "Z";
    }

    /// Parses what Spring accepted for an instant request parameter. A well-formed instant outside the years 1 to 9999
    /// (only a signed year can be) returns true with `yearOutOfRange` set, so the caller can answer its own 422.
    public static bool TryParse(string? text, out DateTimeOffset value, out bool yearOutOfRange)
    {
        value = default;
        yearOutOfRange = false;
        var match = text is null ? null : IsoInstant().Match(text);
        if (match is null || !match.Success)
        {
            return false;
        }

        var seconds = match.Groups["second"].Success ? int.Parse(match.Groups["second"].Value, CultureInfo.InvariantCulture) : 0;
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        var month = int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
        if (seconds > 59 || minute > 59 || hour > 23 || month is < 1 or > 12 || day < 1)
        {
            return false;
        }

        var year = long.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
        if (year is < 1 or > 9999)
        {
            yearOutOfRange = true;
            return true;
        }
        if (day > DateTime.DaysInMonth((int)year, month))
        {
            return false;
        }

        var offsetText = match.Groups["offset"].Value;
        var offset = TimeSpan.Zero;
        if (offsetText != "Z")
        {
            var sign = offsetText[0] == '-' ? -1 : 1;
            var parts = offsetText[1..].Split(':');
            var offsetSeconds = parts.Length > 2 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0;
            offset = sign * new TimeSpan(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), offsetSeconds);
        }

        var ticks = 0L;
        if (match.Groups["fraction"].Success)
        {
            var digits = match.Groups["fraction"].Value.PadRight(7, '0')[..7];
            ticks = long.Parse(digits, CultureInfo.InvariantCulture);
        }

        var local = new DateTime((int)year, month, day, hour, minute, seconds, DateTimeKind.Unspecified).AddTicks(ticks);
        try
        {
            value = new DateTimeOffset(local, offset).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            value = default;
            yearOutOfRange = true;
        }
        return true;
    }
}
