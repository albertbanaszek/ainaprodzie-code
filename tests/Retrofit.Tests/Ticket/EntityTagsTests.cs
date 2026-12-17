using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

public class EntityTagsTests
{
    [Fact]
    public void TagIsTheQuotedVersion()
    {
        Assert.Equal("\"0\"", EntityTags.Format(0));
        Assert.Equal("\"42\"", EntityTags.Format(42));
    }

    [Fact]
    public void OnlyTheExactCurrentTagMatches()
    {
        Assert.True(EntityTags.Matches("\"7\"", 7));
        Assert.False(EntityTags.Matches("\"6\"", 7));
        Assert.False(EntityTags.Matches("7", 7));
        Assert.False(EntityTags.Matches("*", 7));
        Assert.False(EntityTags.Matches("W/\"7\"", 7));
        Assert.False(EntityTags.Matches("\"7\", \"8\"", 7));
    }
}
