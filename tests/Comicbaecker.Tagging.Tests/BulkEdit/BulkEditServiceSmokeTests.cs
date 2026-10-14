using Comicbaecker.Tagging.BulkEdit;
using Comicbaecker.Tagging.Data;
using Comicbaecker.Tagging.Settings;

namespace Comicbaecker.Tagging.Tests.BulkEdit;

// Module bulk-edit (owns tests/Comicbaecker.Tagging.Tests/BulkEdit/ and tests/Comicbaecker.Core.Tests/BulkEdit/). Skeleton smoke test.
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
