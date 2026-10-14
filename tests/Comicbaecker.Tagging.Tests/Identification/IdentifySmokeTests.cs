using Comicbaecker.Tagging.Identification;
using Comicbaecker.Tagging.Settings;

namespace Comicbaecker.Tagging.Tests.Identification;

// Module tagging-identify (owns tests/Comicbaecker.Tagging.Tests/Identification/). Skeleton smoke tests.
public sealed class IdentifySmokeTests
{
    [Fact]
    public void OptionsCarryThePlan05Settings()
    {
        var settings = new AppSettings();
        settings.AutoTag.RequireCoverConfirmation = false;
        settings.AutoTag.CompareAllCoversWhenNoNumber = true;
        settings.IssueIdentifier.YearTolerance = 2;

        var options = IdentifierOptions.FromSettings(settings);

        Assert.Equal(IdentificationScope.Auto, options.Scope);
        Assert.False(options.RequireCoverConfirmation);
        Assert.True(options.CompareAllCoversWhenNoNumber);
        Assert.Equal(2, options.YearTolerance);
        Assert.Equal(3, ImageHasher.HammingDistance(0b1011, 0b0000));
    }

    [Theory]
    [InlineData("identify-decision.json")]
    [InlineData("identify-search-keys.json")]
    [InlineData("identify-ahash-pixels.json")]
    [InlineData("identify-phash-pixels.json")]
    [InlineData("identify-quicktag-match-results.json")]
    [InlineData("gui-dialogs-leading-numbers.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
