namespace Retrofit.Ticket;

/// A ticket's entity tag is its version in quotes, `"7"`.
internal static class EntityTags
{
    public static string Format(long version) => "\"" + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

    /// Only the exact current tag matches: `*`, a weak tag and a list of tags never do.
    public static bool Matches(string ifMatch, long version) => ifMatch == Format(version);
}
