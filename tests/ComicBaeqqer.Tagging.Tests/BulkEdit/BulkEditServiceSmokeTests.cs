using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

// Module bulk-edit (owns tests/ComicBaeqqer.Tagging.Tests/BulkEdit/ and tests/ComicBaeqqer.Core.Tests/BulkEdit/). Skeleton smoke test.
public sealed class BulkEditServiceSmokeTests
{
    [Fact]
    public void PresetsUseTheSharedSchemaAndSettingsHaveDefaults()
    {
        Assert.Same(AppDatabaseSchema.BulkEditPresets, BulkEditPresetStore.Migrations);
        var settings = new AppSettings();
        Assert.Equal(30, settings.BulkEdit.UndoRetentionDays);
        Assert.True(new BulkEditTarget("x.cbz").ProjectOrder is null);
    }
}
