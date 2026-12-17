using System.Globalization;

namespace Retrofit.Platform;

/// Java's string semantics where they differ from .NET's, so lengths and blank checks agree with the Java app.
internal static class JavaText
{
    /// `String.strip()`: removes `Character.isWhitespace` characters, which exclude the no-break spaces.
    public static string Strip(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsWhitespace(text[start]))
        {
            start++;
        }
        while (end > start && IsWhitespace(text[end - 1]))
        {
            end--;
        }
        return text[start..end];
    }

    /// `String.isBlank()`.
    public static bool IsBlank(string text) => text.All(IsWhitespace);

    /// `String.codePointCount`: a surrogate pair counts once, a lone surrogate counts once.
    public static int CodePointLength(string text) => text.EnumerateRunes().Count();

    /// Java's `\s` in a regex: space, tab, line feed, vertical tab, form feed and carriage return only.
    public static bool IsAsciiWhitespace(char c) => c is ' ' or '\t' or '\n' or '\u000B' or '\f' or '\r';

    /// `Character.isWhitespace`: Unicode space, line and paragraph separators except U+00A0, U+2007 and U+202F,
    /// plus U+0009 to U+000D and U+001C to U+001F.
    private static bool IsWhitespace(char c) => c switch
    {
        '\u00A0' or '\u2007' or '\u202F' => false,
        >= '\u0009' and <= '\u000D' => true,
        >= '\u001C' and <= '\u001F' => true,
        _ => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator,
    };
}
