using System.Globalization;
using System.Text.RegularExpressions;
using Retrofit.Platform;

namespace Retrofit.Ticket;

internal sealed partial record TicketReference(long Number)
{
    [GeneratedRegex(@"\A(?i)RET-([0-9]{1,18})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    /// The reference in `text` (surrounding whitespace dropped, `RET` in any case), or null when it is not one.
    public static TicketReference? Parse(string text)
    {
        var match = Format().Match(JavaText.Strip(text));
        return match.Success ? new TicketReference(long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
    }

    public override string ToString() => "RET-" + Number.ToString(CultureInfo.InvariantCulture);
}
