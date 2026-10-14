using System.Text.Json;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Module tagging-services (owns tests/ComicBaeqqer.Tagging.Tests/Services/, incl. batch operations and the settings store).
// Skeleton smoke tests.
public sealed class ServicesSmokeTests
{
    [Fact]
    public void ContextUsesDialogChoiceOverSettings()
    {
        var settings = new AppSettings();
        var context = TaggingContext.FromSettings(settings);
        Assert.Equal(ConversionTargetFormat.Cbz, context.EffectiveConversionTarget);
        Assert.False(context.EffectiveDeleteOriginalAfterConversion);

        var confirmed = context with { AllowConversion = true, ConversionTarget = ConversionTargetFormat.Cb7, DeleteOriginalAfterConversion = true };
        Assert.Equal(ConversionTargetFormat.Cb7, confirmed.EffectiveConversionTarget);
        Assert.True(confirmed.EffectiveDeleteOriginalAfterConversion);
    }

    [Fact]
    public void SettingsSerializeEnumsAsSnakeCase()
    {
        var settings = new AppSettings();
        settings.MetadataOptions.TagMerge = MergeMode.AddMissing;
        var json = JsonSerializer.Serialize(settings, AppSettings.SerializerOptions);
        Assert.Contains("\"add_missing\"", json, StringComparison.Ordinal);
        Assert.Contains("\"conversionTargetFormat\": \"cbz\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("identify-prepare-metadata.json")]
    [InlineData("identify-combine-notes.json")]
    [InlineData("metadata-prepare.json")]
    [InlineData("gui-dialogs-publisher-filter.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
