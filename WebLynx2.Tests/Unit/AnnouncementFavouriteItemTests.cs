using Xunit;

namespace WebLynx2.Tests.Unit;

public class AnnouncementFavouriteItemTests
{
    [Fact]
    public void TwoLineMessage_SplitsIntoFirstLineAndTranslation()
    {
        var item = new AnnouncementFavouriteItem("Racing resumes in 10 minutes\r\nReprise des courses dans 10 minutes");

        Assert.Equal("Racing resumes in 10 minutes", item.FirstLine);
        Assert.Equal("Reprise des courses dans 10 minutes", item.OtherLines);
        Assert.True(item.HasOtherLines);
    }

    [Fact]
    public void OneLineMessage_HasNoOtherLines()
    {
        var item = new AnnouncementFavouriteItem("Ice resurfacing in progress");

        Assert.Equal("Ice resurfacing in progress", item.FirstLine);
        Assert.False(item.HasOtherLines);
    }

    [Fact]
    public void Text_KeepsTheMessageAsSaved()
    {
        const string message = "Line one\n\nLine two";

        Assert.Equal(message, new AnnouncementFavouriteItem(message).Text);
    }
}
