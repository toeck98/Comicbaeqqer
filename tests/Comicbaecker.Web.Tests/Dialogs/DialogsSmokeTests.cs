using Comicbaecker.Web.Dialogs;

namespace Comicbaecker.Web.Tests.Dialogs;

// Module web-dialogs-projects (owns tests/Comicbaecker.Web.Tests/Dialogs/: dialogs, settings page, projects, reading list
// import). Skeleton smoke tests.
public sealed class DialogsSmokeTests
{
    [Fact]
    public void DialogContractsAreComplete()
    {
        var request = new OnlineSearchRequest("X-Men", "1", 1991, null, false, false, null, null);
        Assert.False(request.SeriesOnly);
        Assert.True((request with { SeriesOnly = true }).SeriesOnly);

        var match = new OnlineSearchResult("comicvine", "4605", "12345", "1").ToMatchRef();
        Assert.Equal("12345", match.IssueId);
        Assert.Equal("4605", match.SeriesId);
    }

    [Theory]
    [InlineData("gui-dialogs-series-ranking.json")]
    [InlineData("gui-dialogs-issue-preselect.json")]
    [InlineData("gui-dialogs-issue-sort.json")]
    [InlineData("gui-dialogs-date-column.json")]
    [InlineData("gui-dialogs-ratelimit-message.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
