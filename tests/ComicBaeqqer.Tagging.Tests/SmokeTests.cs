using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void SettingsDefaultsAndCloneWork()
    {
        var settings = new AppSettings();
        Assert.Equal("{series} #{issue} ({year})", settings.FileRename.Template);
        Assert.Equal(91, settings.IssueIdentifier.SeriesMatchIdentifyThreshold);
        var clone = settings.Clone();
        Assert.NotSame(settings.AutoTag.PublisherFilter, clone.AutoTag.PublisherFilter);
        Assert.Equal(settings.AutoTag.PublisherFilter, clone.AutoTag.PublisherFilter);
        Assert.True(File.Exists(TestData.PathOf("identify-decision.json")));
    }
}
