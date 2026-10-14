using System.Text.Json;
using System.Text.Json.Serialization;
using Comicbaecker.Core.BulkEdit;
using Comicbaecker.Core.Metadata;

namespace Comicbaecker.Core.Tests.BulkEdit;

// Module bulk-edit (owns tests/Comicbaecker.Core.Tests/BulkEdit/ and tests/Comicbaecker.Tagging.Tests/BulkEdit/). Skeleton smoke tests.
public sealed class BulkEditSpecTests
{
    [Fact]
    public void FieldModesFollowThePlanTable()
    {
        Assert.Equal(FieldEditMode.Set, FieldEditModes.For(MetadataField.Issue)[0]);
        Assert.True(FieldEditModes.IsAllowed(MetadataField.Series, FieldEditMode.SearchReplace));
        Assert.True(FieldEditModes.IsAllowed(MetadataField.Genres, FieldEditMode.ListAdd));
        Assert.True(FieldEditModes.IsAllowed(MetadataField.Credits, FieldEditMode.CreditsRemove));
        Assert.False(FieldEditModes.IsAllowed(MetadataField.MaturityRating, FieldEditMode.SearchReplace));
        Assert.Empty(FieldEditModes.For(MetadataField.Pages));
    }

    [Fact]
    public void SpecRoundTripsThroughJson()
    {
        var spec = new BulkEditSpec
        {
            Edits =
            [
                new FieldEdit { Field = MetadataField.Issue, Mode = FieldEditMode.Set, Value = "{n:03}" },
                new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsAdd, Credits = [new Credit("A", "Writer", true)] },
            ],
            Counter = new CounterOptions { Start = 25, Order = CounterOrder.FileName, RestartPer = CounterRestart.PerSeries },
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

        var copy = JsonSerializer.Deserialize<BulkEditSpec>(JsonSerializer.Serialize(spec, options), options)!;

        Assert.Equal("{n:03}", copy.Edits[0].Value);
        Assert.Equal(new Credit("A", "Writer", true), copy.Edits[1].Credits[0]);
        Assert.Equal(CounterRestart.PerSeries, copy.Counter.RestartPer);
    }
}
