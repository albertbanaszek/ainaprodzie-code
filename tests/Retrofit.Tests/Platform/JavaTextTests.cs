using Retrofit.Platform;

namespace Retrofit.Tests.Platform;

public class JavaTextTests
{
    [Fact]
    public void StripKeepsNoBreakSpace()
    {
        Assert.Equal("\u00A0a\u00A0", JavaText.Strip(" \t\u00A0a\u00A0\u2003\n"));
        Assert.False(JavaText.IsBlank("\u00A0"));
        Assert.False(JavaText.IsBlank("\u202F"));
        Assert.True(JavaText.IsBlank(" \u2003\u001C"));
    }

    [Fact]
    public void CodePointLengthCountsASurrogatePairOnce()
    {
        Assert.Equal(3, JavaText.CodePointLength("a\U0001F600b"));
        Assert.Equal(1, JavaText.CodePointLength("\uD83D"));
    }

    [Fact]
    public void WhitespaceClassIsAsciiOnly()
    {
        foreach (var c in " \t\n\u000B\f\r")
        {
            Assert.True(JavaText.IsAsciiWhitespace(c));
        }
        foreach (var c in "\u00A0\u2003\u0085a")
        {
            Assert.False(JavaText.IsAsciiWhitespace(c));
        }
    }
}
