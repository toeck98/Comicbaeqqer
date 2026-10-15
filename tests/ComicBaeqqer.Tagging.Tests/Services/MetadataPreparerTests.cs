using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

// MetadataPreparer: md.py prepare_metadata with the port fixes (vectors identify-prepare-metadata / metadata-prepare /
// identify-combine-notes, KI-REQ-01, SRC-18, SRC-21, T32, C-1, #845).
public sealed class MetadataPreparerTests
{
    private static readonly DateTimeOffset Now = new(2022, 4, 16, 15, 52, 26, TimeSpan.Zero);

    private static MetadataPreparer Create(IPublisherRegistry? publishers = null) =>
        new(publishers ?? Substitute.For<IPublisherRegistry>(), Substitute.For<IMetadataSourceRegistry>(), new FixedTimeProvider(Now)) { Version = "1.3.2a5" };

    private static GenericMetadata FromJson(JsonElement e)
    {
        var md = new GenericMetadata();
        foreach (var p in e.EnumerateObject())
        {
            switch (p.Name)
            {
                case "issue_id": md.IssueId = p.Value.GetString(); break;
                case "series": md.Series = p.Value.GetString(); break;
                case "notes": md.Notes = p.Value.GetString(); break;
                case "description": md.Description = p.Value.GetString(); break;
                case "data_origin": md.DataOrigin = new MetadataOrigin(p.Value.GetProperty("id").GetString()!, p.Value.GetProperty("name").GetString()!); break;
                default: throw new InvalidOperationException($"unmapped vector field {p.Name}");
            }
        }

        return md;
    }

    [Fact]
    public void VectorIdentifyPrepareMetadata()
    {
        using var doc = TestData.ReadJson("identify-prepare-metadata.json");
        var n = 0;
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var result = Create().Prepare(FromJson(c.GetProperty("local")), FromJson(c.GetProperty("online")), new AppSettings(), new ApplyMatchOptions());
            Assert.Equal(c.GetProperty("expectedNotes").GetString()!.Replace("ComicTagger", "ComicBaeqqer", StringComparison.Ordinal), result.Notes);
            Assert.False(result.IsEmpty);
            n++;
        }

        Assert.True(n >= 3);
    }

    [Fact]
    public void VectorMetadataPrepare()
    {
        using var doc = TestData.ReadJson("metadata-prepare.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var expected = c.GetProperty("expected");
            var result = Create().Prepare(FromJson(c.GetProperty("md")), FromJson(c.GetProperty("new_md")), new AppSettings(), new ApplyMatchOptions());
            Assert.Equal(expected.GetProperty("notes").GetString()!.Replace("ComicTagger", "ComicBaeqqer", StringComparison.Ordinal), result.Notes);
            Assert.Equal(expected.TryGetProperty("issue_id", out var id) ? id.GetString() : null, result.IssueId);
            Assert.False(result.IsEmpty);
        }
    }

    [Fact]
    public void VectorCombineNotesFixedViaPreparer()
    {
        // The marker line is replaced, text before and after survives (ID-B16 / SRC-18); "Tagged with ComicTagger" is recognised too.
        var local = new GenericMetadata { Notes = "mine before\nTagged with ComicTagger 1.0 on 2020-01-01 00:00:00. [Issue ID 5]\nmine after" };
        var result = Create().Prepare(local, new GenericMetadata { IssueId = "7" }, new AppSettings(), new ApplyMatchOptions());
        Assert.Equal("mine before\nTagged with ComicBaeqqer 1.3.2a5 on 2022-04-16 15:52:26. [Issue ID 7]\nmine after", result.Notes);
    }

    [Fact]
    public void NotesAreAppendedWhenNoMarker()
    {
        var result = Create().Prepare(new GenericMetadata { Notes = "keep me" }, new GenericMetadata(), new AppSettings(), new ApplyMatchOptions());
        Assert.Equal("keep me\nTagged with ComicBaeqqer 1.3.2a5 on 2022-04-16 15:52:26.", result.Notes);
    }

    [Fact]
    public void OnlineValuesOverlayLocalAndInputsAreUntouched()
    {
        var local = new GenericMetadata { Series = "Local", Title = "Keep" };
        var online = new GenericMetadata { Series = "Online", Description = "<p>Hello</p>" };
        var result = Create().Prepare(local, online, new AppSettings(), new ApplyMatchOptions());
        Assert.Equal("Online", result.Series);
        Assert.Equal("Keep", result.Title);
        Assert.Equal("Local", local.Series);
        Assert.Null(local.Notes);
        Assert.Equal("<p>Hello</p>", online.Description);
        Assert.NotSame(local, result);
    }

    [Fact]
    public void ClearExistingAppliesOnlyToThisStep_845()
    {
        var local = new GenericMetadata { Series = "Local", Title = "Old title", Publisher = "Old" };
        var online = new GenericMetadata { Series = "Online" };
        var cleared = Create().Prepare(local, online, new AppSettings(), new ApplyMatchOptions { ClearExisting = true });
        Assert.Equal("Online", cleared.Series);
        Assert.Null(cleared.Title);
        Assert.Null(cleared.Publisher);
        Assert.Equal("Old title", local.Title); // caller's object untouched

        var kept = Create().Prepare(local, online, new AppSettings(), new ApplyMatchOptions { ClearExisting = false });
        Assert.Equal("Old title", kept.Title);
    }

    [Fact]
    public void ClearExistingFallsBackToSettings()
    {
        var settings = new AppSettings();
        settings.AutoTag.ClearTags = true;
        var result = Create().Prepare(new GenericMetadata { Title = "gone" }, new GenericMetadata { Series = "S" }, settings, new ApplyMatchOptions());
        Assert.Null(result.Title);
        var explicitOff = Create().Prepare(new GenericMetadata { Title = "stay" }, new GenericMetadata { Series = "S" }, settings, new ApplyMatchOptions { ClearExisting = false });
        Assert.Equal("stay", explicitOff.Title);
    }

    [Fact]
    public void HtmlIsCleanedOnlyOnTheSourceDescription_T32()
    {
        var local = new GenericMetadata { Description = "a <b>literal</b> text typed by the user" };
        var online = new GenericMetadata { Series = "S", Description = "<p>Plain <b>online</b></p>" };
        var result = Create().Prepare(local, online, new AppSettings(), new ApplyMatchOptions());
        Assert.DoesNotContain("<", result.Description, StringComparison.Ordinal);
        Assert.Contains("online", result.Description, StringComparison.Ordinal);

        // Without an online description the user's text is NOT touched.
        var untouched = Create().Prepare(local, new GenericMetadata { Series = "S" }, new AppSettings(), new ApplyMatchOptions());
        Assert.Equal(local.Description, untouched.Description);
    }

    [Fact]
    public void EmptyOnlineDescriptionBecomesNull()
    {
        var result = Create().Prepare(new GenericMetadata(), new GenericMetadata { Series = "S", Description = "<p></p>" }, new AppSettings(), new ApplyMatchOptions());
        Assert.Null(result.Description);
    }

    [Fact]
    public void UserEditsWinOverOnlineAndNotes()
    {
        var edits = new MetadataPatch { Values = new GenericMetadata { Series = "Mine", Notes = "my notes" } };
        edits.FieldsToSet.Add(MetadataField.Series);
        edits.FieldsToSet.Add(MetadataField.Notes);
        var result = Create().Prepare(new GenericMetadata(), new GenericMetadata { Series = "Online" }, new AppSettings(), new ApplyMatchOptions { UserEdits = edits });
        Assert.Equal("Mine", result.Series);
        Assert.Equal("my notes", result.Notes);
    }

    [Fact]
    public void UserEditsSurviveClearExisting()
    {
        var edits = new MetadataPatch { Values = new GenericMetadata { Title = "Mine" } };
        edits.FieldsToSet.Add(MetadataField.Title);
        var result = Create().Prepare(new GenericMetadata { Title = "old", Publisher = "P" }, new GenericMetadata { Series = "S" }, new AppSettings(), new ApplyMatchOptions { ClearExisting = true, UserEdits = edits });
        Assert.Equal("Mine", result.Title);
        Assert.Null(result.Publisher);
    }

    [Fact(Skip = "waits for core-templates-renamer: CblTransformer")]
    public void CblTransformRunsOnImportOnce_C1()
    {
        var settings = new AppSettings();
        settings.MetadataOptions.ApplyTransformOnImport = true;
        settings.MetadataOptions.CopyCharactersToTags = true;
        var online = new GenericMetadata { Series = "S" };
        online.Characters.Add("Batman");
        var result = Create().Prepare(new GenericMetadata(), online, settings, new ApplyMatchOptions());
        Assert.Contains("Batman", result.Tags);
        Assert.Empty(online.Tags); // the source object is not changed
        Assert.Equal(1, result.Tags.Count(t => t == "Batman"));

        var off = Create().Prepare(new GenericMetadata(), online, new AppSettings(), new ApplyMatchOptions());
        Assert.DoesNotContain("Batman", off.Tags);
    }

    [Fact]
    public void AutoImprintUsesRegistryWhenEnabled()
    {
        var publishers = Substitute.For<IPublisherRegistry>();
        publishers.GetPublisher("Vertigo").Returns(("Vertigo", "DC Comics"));
        var online = new GenericMetadata { Series = "S", Publisher = "Vertigo" };

        var on = Create(publishers).Prepare(new GenericMetadata(), online, new AppSettings(), new ApplyMatchOptions { AutoImprint = true });
        Assert.Equal("DC Comics", on.Publisher);
        Assert.Equal("Vertigo", on.Imprint);

        var off = Create(publishers).Prepare(new GenericMetadata(), online, new AppSettings(), new ApplyMatchOptions { AutoImprint = false });
        Assert.Equal("Vertigo", off.Publisher);
        Assert.True(string.IsNullOrEmpty(off.Imprint));
    }

    [Fact]
    public void IssueCountOnlyWhenEnabled_SRC21()
    {
        var online = new GenericMetadata { Series = "S", IssueCount = 12, DataOrigin = new MetadataOrigin("comicvine", "Comic Vine") };
        var off = Create().Prepare(new GenericMetadata(), online, new AppSettings(), new ApplyMatchOptions());
        Assert.Null(off.IssueCount);

        var settings = new AppSettings();
        settings.Sources.ComicVine.WriteIssueCount = true;
        var on = Create().Prepare(new GenericMetadata(), online, settings, new ApplyMatchOptions());
        Assert.Equal(12, on.IssueCount);
    }

    [Fact]
    public void StampUsesOriginAndIssueIdFromTheMergedResult()
    {
        var local = new GenericMetadata { IssueId = "1", DataOrigin = new MetadataOrigin("x", "Old Origin") };
        var online = new GenericMetadata { IssueId = "42", DataOrigin = new MetadataOrigin("comicvine", "Comic Vine") };
        var result = Create().Prepare(local, online, new AppSettings(), new ApplyMatchOptions());
        Assert.Equal("Tagged with ComicBaeqqer 1.3.2a5 using info from Comic Vine on 2022-04-16 15:52:26. [Issue ID 42]", result.Notes);
    }

    [Fact]
    public void DefaultVersionIsNotEmpty() =>
        Assert.False(string.IsNullOrWhiteSpace(new MetadataPreparer(Substitute.For<IPublisherRegistry>(), Substitute.For<IMetadataSourceRegistry>(), TimeProvider.System).Version));
}
