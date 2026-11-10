#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

/// <summary>Reversible fake secret protector ("enc:" prefix) so tests can see what lands on disk.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public string? Protect(string? plaintext) => plaintext is null ? null : "enc:" + plaintext;

    public string? Unprotect(string? protectedText) =>
        protectedText is not null && protectedText.StartsWith("enc:", StringComparison.Ordinal) ? protectedText[4..] : null;
}

// Module tagging-services: JsonSettingsStore (spec 07 §7.5/§7.6, KI-REQ-13, CLI-15, CLI-16, CLI-20, CLI-22, #687, #32, #567).
public sealed class JsonSettingsStoreTests
{
    private static async Task<(JsonSettingsStore Store, SettingsDir Dir)> LoadAsync(string? json, ISecretProtector? secrets = null)
    {
        var dir = new SettingsDir();
        if (json is not null)
        {
            await File.WriteAllTextAsync(dir.File, json);
        }

        var store = dir.Store(secrets);
        await store.LoadAsync(CancellationToken.None);
        return (store, dir);
    }

    // ---- load ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MissingFileGivesDefaultsWithoutWarnings()
    {
        var (store, dir) = await LoadAsync(null);
        using (dir)
        {
            Assert.Empty(store.LoadWarnings);
            Assert.Equal(new AppSettings().MetadataOptions.TagMerge, store.Current.MetadataOptions.TagMerge);
            Assert.Equal(91, store.Current.IssueIdentifier.SeriesMatchIdentifyThreshold);
        }
    }

    [Fact]
    public async Task LoadRaisesChanged()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        AppSettings? seen = null;
        store.Changed += (_, s) => seen = s;
        await store.LoadAsync(CancellationToken.None);
        Assert.Same(store.Current, seen);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    public async Task CorruptFileGivesDefaultsAndIsKept_KIREQ13(string content)
    {
        var (store, dir) = await LoadAsync(content);
        using (dir)
        {
            Assert.Contains(store.LoadWarnings, w => w.Contains("not valid", StringComparison.Ordinal));
            Assert.Equal(91, store.Current.IssueIdentifier.SeriesMatchIdentifyThreshold);
            Assert.False(File.Exists(dir.File));
            var kept = Directory.GetFiles(dir.Directory, "settings.json.corrupt-*");
            Assert.Single(kept);
            Assert.Equal(content, await File.ReadAllTextAsync(kept[0]));
        }
    }

    [Fact]
    public async Task FileOfNullBytesDoesNotCrash_32()
    {
        using var dir = new SettingsDir();
        await File.WriteAllBytesAsync(dir.File, new byte[64]);
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        Assert.NotEmpty(store.LoadWarnings);
        Assert.Equal(3, store.Current.FileRename.IssueNumberPadding);
    }

    [Fact]
    public async Task UnknownKeysAreIgnoredWithWarning_687()
    {
        var (store, dir) = await LoadAsync("""{ "removedGroup": { "x": 1 }, "general": { "blur": true, "oldOption": 5 } }""");
        using (dir)
        {
            Assert.True(store.Current.General.Blur);
            Assert.Contains(store.LoadWarnings, w => w.Contains("'removedGroup'", StringComparison.Ordinal));
            Assert.Contains(store.LoadWarnings, w => w.Contains("'General.oldOption'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task InvalidEnumValueFallsBackToDefaultWithWarning_CLI20()
    {
        var (store, dir) = await LoadAsync("""{ "metadataOptions": { "tagMerge": "foo", "metadataMerge": "Overlay ", "tagMergeLists": false } }""");
        using (dir)
        {
            Assert.Equal(MergeMode.Overlay, store.Current.MetadataOptions.TagMerge);
            Assert.Equal(MergeMode.Overlay, store.Current.MetadataOptions.MetadataMerge);
            Assert.False(store.Current.MetadataOptions.TagMergeLists); // the valid sibling survives
            Assert.Contains(store.LoadWarnings, w => w.Contains("MetadataOptions.TagMerge", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ValidEnumValuesLoad()
    {
        var (store, dir) = await LoadAsync("""{ "metadataOptions": { "tagMerge": "add_missing" }, "archives": { "conversionTargetFormat": "cb7" } }""");
        using (dir)
        {
            Assert.Equal(MergeMode.AddMissing, store.Current.MetadataOptions.TagMerge);
            Assert.Equal(ComicBaeqqer.Core.Archives.ConversionTargetFormat.Cb7, store.Current.Archives.ConversionTargetFormat);
            Assert.Empty(store.LoadWarnings);
        }
    }

    [Fact]
    public async Task NumericUndefinedEnumValueIsRejected()
    {
        var (store, dir) = await LoadAsync("""{ "metadataOptions": { "tagMerge": 99 } }""");
        using (dir)
        {
            Assert.Equal(MergeMode.Overlay, store.Current.MetadataOptions.TagMerge);
            Assert.Contains(store.LoadWarnings, w => w.Contains("TagMerge", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task WrongTypedNumberFallsBackToDefault_CLI20()
    {
        var (store, dir) = await LoadAsync("""{ "fileRename": { "issueNumberPadding": "3a", "template": "{series}" }, "issueIdentifier": { "yearTolerance": 1.5 } }""");
        using (dir)
        {
            Assert.Equal(3, store.Current.FileRename.IssueNumberPadding);
            Assert.Equal("{series}", store.Current.FileRename.Template);
            Assert.Equal(1, store.Current.IssueIdentifier.YearTolerance);
            Assert.Equal(2, store.LoadWarnings.Count(w => w.Contains("invalid value", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task NumberAsStringIsAccepted()
    {
        var (store, dir) = await LoadAsync("""{ "fileRename": { "issueNumberPadding": "5" } }""");
        using (dir)
        {
            Assert.Equal(5, store.Current.FileRename.IssueNumberPadding);
        }
    }

    [Fact]
    public async Task OutOfRangeValuesAreClamped()
    {
        var (store, dir) = await LoadAsync("""{ "fileRename": { "issueNumberPadding": 99 }, "issueIdentifier": { "seriesMatchIdentifyThreshold": -5, "seriesMatchSearchThreshold": 400 } }""");
        using (dir)
        {
            Assert.Equal(10, store.Current.FileRename.IssueNumberPadding);
            Assert.Equal(0, store.Current.IssueIdentifier.SeriesMatchIdentifyThreshold);
            Assert.Equal(100, store.Current.IssueIdentifier.SeriesMatchSearchThreshold);
            Assert.Equal(3, store.LoadWarnings.Count(w => w.Contains("out of range", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task NullForNonNullablePropertyKeepsDefault()
    {
        var (store, dir) = await LoadAsync("""{ "fileRename": { "template": null }, "sources": { "comicVine": { "apiKey": null } } }""");
        using (dir)
        {
            Assert.Equal("{series} #{issue} ({year})", store.Current.FileRename.Template);
            Assert.Null(store.Current.Sources.ComicVine.ApiKey);
            Assert.Contains(store.LoadWarnings, w => w.Contains("FileRename.Template", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task GroupOfWrongKindKeepsDefaults()
    {
        var (store, dir) = await LoadAsync("""{ "general": 5, "quickTag": [1] }""");
        using (dir)
        {
            Assert.True(store.Current.General.PromptOnSave);
            Assert.Equal(8, store.Current.QuickTag.Max);
            Assert.Equal(2, store.LoadWarnings.Count);
        }
    }

    [Fact]
    public async Task CommentsAndTrailingCommasAreAccepted()
    {
        var (store, dir) = await LoadAsync("""
            {
              // hand edited
              "general": { "blur": true, },
            }
            """);
        using (dir)
        {
            Assert.True(store.Current.General.Blur);
            Assert.Empty(store.LoadWarnings);
        }
    }

    [Fact]
    public async Task PropertyNamesAreCaseInsensitive()
    {
        var (store, dir) = await LoadAsync("""{ "General": { "BLUR": true } }""");
        using (dir)
        {
            Assert.True(store.Current.General.Blur);
            Assert.Empty(store.LoadWarnings);
        }
    }

    [Fact]
    public async Task LegacyCbiIdsInTagListsBecomeCblWithoutDuplicates()
    {
        var (store, dir) = await LoadAsync("""{ "ui": { "readTags": ["cbi", "cr", "cbl"], "writeTags": ["cbi"] } }""");
        using (dir)
        {
            Assert.Equal(["cbl", "cr"], store.Current.Ui.ReadTags);
            Assert.Equal(["cbl"], store.Current.Ui.WriteTags);
        }
    }

    [Fact]
    public async Task ProtofoliusForcesAllowLetterAndOnlyMoveForcesMove_GD41()
    {
        var (store, dir) = await LoadAsync("""{ "filenameParsing": { "protofoliusIssueNumberScheme": true }, "fileRename": { "onlyMove": true } }""");
        using (dir)
        {
            Assert.True(store.Current.FilenameParsing.AllowIssueStartWithLetter);
            Assert.True(store.Current.FileRename.Move);
        }
    }

    [Theory]
    [InlineData("""{ "ui": { "readTags": "cbi", "writeTags": 2 } }""", "cbl", "comet")]
    [InlineData("""{ "ui": { "readTags": 0, "writeTags": 1 } }""", "cbl", "cr")]
    [InlineData("""{ "ui": { "readTags": true, "writeTags": 7 } }""", "cr", "cr")]
    public async Task LegacyTagSettingsAreMigrated(string json, string read, string write)
    {
        var (store, dir) = await LoadAsync(json);
        using (dir)
        {
            Assert.Equal([read], store.Current.Ui.ReadTags);
            Assert.Equal([write], store.Current.Ui.WriteTags);
        }
    }

    [Fact]
    public async Task ListTagSettingsAreCleanedAndNeverEmpty()
    {
        var (store, dir) = await LoadAsync("""{ "ui": { "readTags": [" cr ", "cr", ""], "writeTags": [] } }""");
        using (dir)
        {
            Assert.Equal(["cr"], store.Current.Ui.ReadTags);
            Assert.Equal(["cr"], store.Current.Ui.WriteTags);
        }
    }

    [Fact]
    public async Task ExtensionListsAreNormalisedAndNeverEmpty()
    {
        var (store, dir) = await LoadAsync("""{ "archives": { "comicExtensions": ["CBZ", ".Cbr", "cbz", " "], "imageExtensions": [] } }""");
        using (dir)
        {
            Assert.Equal([".cbz", ".cbr"], store.Current.Archives.ComicExtensions);
            Assert.NotEmpty(store.Current.Archives.ImageExtensions);
        }
    }

    [Fact]
    public async Task InvalidTemplateAtLoadFallsBackToDefault()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "fileRename": { "template": "{broken", "namedTemplates": [ { "name": "ok", "template": "{series}" }, { "name": "bad", "template": "{broken" } ] } }""");
        var formatter = Substitute.For<IMetadataTemplateFormatter>();
        formatter.Validate(Arg.Any<string>()).Returns(ci => ci.Arg<string>().Contains("{broken", StringComparison.Ordinal) ? ["unbalanced brace"] : []);
        var store = dir.Store(formatter: formatter);
        await store.LoadAsync(CancellationToken.None);
        Assert.Equal("{series} #{issue} ({year})", store.Current.FileRename.Template);
        var named = Assert.Single(store.Current.FileRename.NamedTemplates);
        Assert.Equal("ok", named.Name);
        Assert.Contains(store.LoadWarnings, w => w.Contains("FileRename.Template", StringComparison.Ordinal));
        Assert.Contains(store.LoadWarnings, w => w.Contains("NamedTemplates[1]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnregisteredSourceAtLoadFallsBackToDefault()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "sources": { "source": "metron" } }""");
        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.Find("comicvine").Returns(Substitute.For<IMetadataSource>());
        registry.Find("metron").Returns((IMetadataSource?)null);
        var store = dir.Store(sources: registry);
        await store.LoadAsync(CancellationToken.None);
        Assert.Equal("comicvine", store.Current.Sources.Source);
        Assert.Contains(store.LoadWarnings, w => w.Contains("Sources.Source", StringComparison.Ordinal));
    }

    // ---- publisher filter (vector gui-dialogs-publisher-filter.json, CLI-22) -----------------------------------

    [Fact]
    public void PublisherFilterVectorsParseAsSpecified()
    {
        using var doc = TestData.ReadJson("gui-dialogs-publisher-filter.json");
        var count = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var saved = item.GetProperty("savedList").EnumerateArray().Select(e => e.GetString()).ToList();
            var expected = item.GetProperty("afterLoadParseFilter").EnumerateArray().Select(e => e.GetString()!).ToList();
            Assert.Equal(expected, SettingsRules.ParseFilter(saved));
            count++;
        }

        Assert.True(count >= 8);
    }

    [Fact]
    public async Task PublisherFilterIsNormalisedOnLoad()
    {
        var (store, dir) = await LoadAsync("""{ "autoTag": { "publisherFilter": [" A ", "A", "B", "A-", "", "C"] } }""");
        using (dir)
        {
            Assert.Equal(["B", "C"], store.Current.AutoTag.PublisherFilter);
        }
    }

    [Fact]
    public void PublisherFilterRemovalStripsOnlyTheTrailingMarker_CLI22()
    {
        Assert.Equal([], SettingsRules.ParseFilter(["-X", "-X-"]));
        Assert.Equal(["-X"], SettingsRules.ParseFilter(["-X", "X-"]));
        Assert.Equal(["a", "A"], SettingsRules.ParseFilter(["a", "A"]));
    }

    // ---- secrets -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApiKeyIsEncryptedOnDiskAndPlainInMemory()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(new FakeSecretProtector());
        var settings = new AppSettings();
        settings.Sources.ComicVine.ApiKey = "  secret-key  ";
        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.True(result.IsValid);
        Assert.Equal("secret-key", store.Current.Sources.ComicVine.ApiKey); // trimmed (T29)
        var text = await File.ReadAllTextAsync(dir.File);
        Assert.DoesNotContain("\"apiKey\": \"secret-key\"", text, StringComparison.Ordinal);
        Assert.Contains("enc:secret-key", text, StringComparison.Ordinal);

        var reloaded = dir.Store(new FakeSecretProtector());
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Equal("secret-key", reloaded.Current.Sources.ComicVine.ApiKey);
        Assert.Empty(reloaded.LoadWarnings);
    }

    [Fact]
    public async Task UndecryptableApiKeyIsDroppedWithWarning()
    {
        var (store, dir) = await LoadAsync("""{ "sources": { "comicVine": { "apiKey": "garbage" } } }""", new FakeSecretProtector());
        using (dir)
        {
            Assert.Null(store.Current.Sources.ComicVine.ApiKey);
            Assert.Contains(store.LoadWarnings, w => w.Contains("API key", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task SavedSettingsNeverLeakTheKeyInThePlainSnapshotSerializationOfClone()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(new FakeSecretProtector());
        var settings = new AppSettings();
        settings.Sources.ComicVine.ApiKey = "k";
        await store.SaveAsync(settings, CancellationToken.None);
        Assert.Equal("k", settings.Sources.ComicVine.ApiKey); // the caller's object is untouched
    }

    // ---- validation & save ---------------------------------------------------------------------------------------

    [Fact]
    public void ValidateReportsRangesTemplateSourceAndDirectory()
    {
        using var dir = new SettingsDir();
        var formatter = Substitute.For<IMetadataTemplateFormatter>();
        formatter.Validate("{bad").Returns(["unbalanced brace"]);
        formatter.Validate(Arg.Is<string>(t => t != "{bad")).Returns([]);
        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.Find("unknown").Returns((IMetadataSource?)null);
        var store = dir.Store(formatter: formatter, sources: registry);
        var settings = new AppSettings();
        settings.FileRename.Template = "{bad";
        settings.FileRename.IssueNumberPadding = 11;
        settings.FileRename.Dir = "../escape";
        settings.IssueIdentifier.SeriesMatchSearchThreshold = 101;
        settings.Sources.Source = "unknown";
        settings.QuickTag.Url = "not a url";
        settings.FileRename.NamedTemplates = [new NamedTemplate { Name = "", Template = "{series}" }, new NamedTemplate { Name = "x", Template = "{bad" }];

        var errors = store.Validate(settings).Errors;
        Assert.Equal("unbalanced brace", errors["FileRename.Template"]);
        Assert.Contains("out of range", errors["FileRename.IssueNumberPadding"], StringComparison.Ordinal);
        Assert.Contains("'..'", errors["FileRename.Dir"], StringComparison.Ordinal);
        Assert.Contains("out of range", errors["IssueIdentifier.SeriesMatchSearchThreshold"], StringComparison.Ordinal);
        Assert.Contains("'unknown'", errors["Sources.Source"], StringComparison.Ordinal);
        Assert.Contains("http", errors["QuickTag.Url"], StringComparison.Ordinal);
        Assert.Contains("FileRename.NamedTemplates[0].Name", errors.Keys);
        Assert.Contains("FileRename.NamedTemplates[1].Template", errors.Keys);
    }

    [Fact]
    public void ValidateAcceptsDefaults()
    {
        using var dir = new SettingsDir();
        Assert.True(dir.Store().Validate(new AppSettings()).IsValid);
    }

    [Fact]
    public void ValidateChecksAbsoluteRenameDirAgainstTheRoots_KIREQ07()
    {
        using var dir = new SettingsDir();
        var policy = Substitute.For<ComicBaeqqer.Core.FileSystem.IFileAccessPolicy>();
        policy.Check(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FileSystem.FileAccessKind>())
            .Returns(ComicBaeqqer.Core.FileSystem.PathCheckResult.Deny(null, "outside configured roots"));
        policy.CheckWritableDirectory(Arg.Any<string>())
            .Returns(ComicBaeqqer.Core.FileSystem.PathCheckResult.Deny(null, "outside configured roots"));
        var store = dir.Store(policy: policy);
        var settings = new AppSettings();
        settings.FileRename.Dir = Path.GetFullPath(Path.Combine(dir.Directory, "elsewhere"));
        Assert.Contains("outside configured roots", store.Validate(settings).Errors["FileRename.Dir"], StringComparison.Ordinal);
        settings.FileRename.Dir = "sub/folder"; // relative = relative to the archive folder (R-3)
        Assert.True(store.Validate(settings).IsValid);
    }

    [Fact]
    public async Task RenameDirectoryMayBeTheRootOfAShare_Plan12()
    {
        using var dir = new SettingsDir();
        var share = Path.GetFullPath(Path.Combine(dir.Directory, "share"));
        var readOnly = Path.GetFullPath(Path.Combine(dir.Directory, "ro"));
        Directory.CreateDirectory(share);
        Directory.CreateDirectory(readOnly);
        var policy = new ComicBaeqqer.Core.FileSystem.FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new ComicBaeqqer.Core.FileSystem.FileAccessOptions
            {
                Roots =
                [
                    new ComicBaeqqer.Core.FileSystem.FileRootOptions { Name = "Comics", Path = share },
                    new ComicBaeqqer.Core.FileSystem.FileRootOptions { Name = "Archiv", Path = readOnly, ReadOnly = true },
                ],
            }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ComicBaeqqer.Core.FileSystem.FileAccessPolicy>.Instance);
        var store = dir.Store(policy: policy);
        var settings = new AppSettings();

        settings.FileRename.Dir = share;
        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Values));
        Assert.Equal(share, store.Current.FileRename.Dir);

        settings.FileRename.Dir = Path.Combine(share, "Sorted");
        Assert.True(store.Validate(settings).IsValid);

        settings.FileRename.Dir = readOnly; // read-only shares stay read-only
        Assert.Contains("root is read-only", store.Validate(settings).Errors["FileRename.Dir"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveWithErrorsWritesNothingAndKeepsCurrent_CLI15()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.FileRename.IssueNumberPadding = 50;
        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.False(result.IsValid);
        Assert.False(File.Exists(dir.File));
        Assert.Equal(3, store.Current.FileRename.IssueNumberPadding);
    }

    [Fact]
    public async Task SaveWritesAtomicallyKeepsBackupAndNotifies_CLI16()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var notifications = new List<AppSettings>();
        store.Changed += (_, s) => notifications.Add(s);

        var first = new AppSettings();
        first.General.Blur = true;
        Assert.True((await store.SaveAsync(first, CancellationToken.None)).IsValid);
        Assert.True(File.Exists(dir.File));
        Assert.False(File.Exists(dir.File + ".bak"));

        var second = store.Current.Clone();
        second.General.Blur = false;
        second.FileRename.IssueNumberPadding = 4;
        Assert.True((await store.SaveAsync(second, CancellationToken.None)).IsValid);

        Assert.True(File.Exists(dir.File + ".bak"));
        using (var backup = JsonDocument.Parse(await File.ReadAllTextAsync(dir.File + ".bak")))
        {
            Assert.True(backup.RootElement.GetProperty("general").GetProperty("blur").GetBoolean());
        }

        Assert.Empty(Directory.GetFiles(dir.Directory, "*.tmp-*"));
        Assert.Equal(2, notifications.Count);
        Assert.Equal(4, notifications[1].FileRename.IssueNumberPadding);
        Assert.Same(store.Current, notifications[1]);

        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Equal(4, reloaded.Current.FileRename.IssueNumberPadding);
        Assert.False(reloaded.Current.General.Blur);
        Assert.Empty(reloaded.LoadWarnings);
    }

    [Fact]
    public async Task SaveDoesNotRetainTheCallersObject()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        await store.SaveAsync(settings, CancellationToken.None);
        settings.General.Blur = true; // later edits of the editor copy must not leak into the live snapshot (KI-REQ-12)
        Assert.False(store.Current.General.Blur);
        Assert.NotSame(settings, store.Current);
    }

    [Fact]
    public async Task SaveNormalisesBeforeWriting()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.AutoTag.PublisherFilter = ["A", "B", "A-", "  "];
        settings.FilenameParsing.ProtofoliusIssueNumberScheme = true;
        settings.FileRename.OnlyMove = true;
        await store.SaveAsync(settings, CancellationToken.None);
        Assert.Equal(["B"], store.Current.AutoTag.PublisherFilter);
        Assert.True(store.Current.FilenameParsing.AllowIssueStartWithLetter);
        Assert.True(store.Current.FileRename.Move);
        var text = await File.ReadAllTextAsync(dir.File);
        Assert.Contains("\"allowIssueStartWithLetter\": true", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveFailureIsReportedNotSwallowed_CLI15()
    {
        using var dir = new SettingsDir();
        Directory.CreateDirectory(dir.File); // a directory where the file should go -> replace/move fails
        var store = dir.Store();
        var settings = new AppSettings();
        settings.General.Blur = true;
        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.False(result.IsValid);
        Assert.Contains("could not be saved", result.Errors[""], StringComparison.Ordinal);
        Assert.False(store.Current.General.Blur);
        Assert.Empty(Directory.GetFiles(dir.Directory, "*.tmp-*"));
    }

    [Fact]
    public async Task SaveCreatesTheDataDirectory()
    {
        using var dir = new SettingsDir();
        Directory.Delete(dir.Directory, recursive: true);
        var store = dir.Store();
        Assert.True((await store.SaveAsync(new AppSettings(), CancellationToken.None)).IsValid);
        Assert.True(File.Exists(dir.File));
    }

    [Fact]
    public async Task FailingChangeHandlerDoesNotBreakSaveOrOtherHandlers()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var called = false;
        store.Changed += (_, _) => throw new InvalidOperationException("handler bug");
        store.Changed += (_, _) => called = true;
        Assert.True((await store.SaveAsync(new AppSettings(), CancellationToken.None)).IsValid);
        Assert.True(called);
    }

    [Fact]
    public async Task ConcurrentSavesKeepTheFileValid()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var tasks = Enumerable.Range(0, 16).Select(i => Task.Run(() =>
        {
            var s = new AppSettings();
            s.FileRename.IssueNumberPadding = i % 10;
            return store.SaveAsync(s, CancellationToken.None);
        })).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.IsValid));
        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Empty(reloaded.LoadWarnings);
        Assert.Equal(store.Current.FileRename.IssueNumberPadding, reloaded.Current.FileRename.IssueNumberPadding);
    }

    [Fact]
    public async Task DefaultsRoundTripWithoutWarnings()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(new FakeSecretProtector());
        await store.SaveAsync(new AppSettings(), CancellationToken.None);
        var reloaded = dir.Store(new FakeSecretProtector());
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Empty(reloaded.LoadWarnings);
        Assert.Equal(
            JsonSerializer.Serialize(store.Current, AppSettings.SerializerOptions),
            JsonSerializer.Serialize(reloaded.Current, AppSettings.SerializerOptions));
    }

    [Fact]
    public async Task ReplacementTablesRoundTrip()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.FileRename.Replacements = new Replacements { LiteralText = [new Replacement("a", "b", true)], FormatValue = [] };
        await store.SaveAsync(settings, CancellationToken.None);
        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);
        var literal = Assert.Single(reloaded.Current.FileRename.Replacements.LiteralText);
        Assert.Equal(new Replacement("a", "b", true), literal);
    }

    [Fact]
    public async Task MalformedReplacementsFallBackToDefault_CLI20()
    {
        var (store, dir) = await LoadAsync("""{ "fileRename": { "replacements": [[1],[2]] } }""");
        using (dir)
        {
            Assert.NotNull(store.Current.FileRename.Replacements);
            Assert.Contains(store.LoadWarnings, w => w.Contains("FileRename.Replacements", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task OnlineSettingsProviderFollowsTheStore()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var provider = new SettingsOnlineSettingsProvider(store);
        var settings = new AppSettings();
        settings.Sources.ComicVine.ApiKey = "abc";
        await store.SaveAsync(settings, CancellationToken.None);
        Assert.Equal("abc", provider.Current.ComicVine.ApiKey);
    }

    // ---- plan 15 15.7 item 8: image cleanup and cover comparison settings ----------------------------------------

    [Fact]
    public async Task OldSettingsFileWithoutTheNewGroupsGetsDefaults()
    {
        var (store, dir) = await LoadAsync("""{ "schemaVersion": 1, "fileRename": { "template": "{series}" } }""");
        using (dir)
        {
            Assert.Empty(store.LoadWarnings);
            Assert.True(store.Current.ImageCleanup.AutoRemove);
            Assert.Equal(3, store.Current.ImageCleanup.MinimumPages);
            Assert.Equal(3, store.Current.ImageCleanup.MinArchives);
            Assert.Empty(store.Current.CoverCompare.Choices);
        }
    }

    [Fact]
    public async Task NullGroupsAndOutOfRangeValuesAreRepairedOnLoad()
    {
        var (store, dir) = await LoadAsync("""{ "imageCleanup": { "minimumPages": 0, "minArchives": 1 }, "coverCompare": null }""");
        using (dir)
        {
            Assert.Equal(1, store.Current.ImageCleanup.MinimumPages);
            Assert.Equal(2, store.Current.ImageCleanup.MinArchives);
            Assert.NotNull(store.Current.CoverCompare);
        }

        var (store2, dir2) = await LoadAsync("""{ "imageCleanup": null, "coverCompare": { "choices": [ { "key": "", "index": 1 }, { "key": "a", "index": -1 }, { "key": "ok", "index": 2 } ] } }""");
        using (dir2)
        {
            Assert.True(store2.Current.ImageCleanup.AutoRemove);
            var kept = Assert.Single(store2.Current.CoverCompare.Choices);
            Assert.Equal("ok", kept.Key);
        }
    }

    [Fact]
    public async Task ImageCleanupAndCoverChoicesSurviveASaveAndReload()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        var copy = store.Current.Clone();
        copy.ImageCleanup.AutoRemove = false;
        copy.ImageCleanup.MinimumPages = 7;
        copy.ImageCleanup.MinArchives = 5;
        copy.CoverCompare.Choices = [new CoverChoiceEntry { Key = "A-X", Index = 2 }];
        await store.SaveAsync(copy, CancellationToken.None);

        var again = dir.Store();
        await again.LoadAsync(CancellationToken.None);
        Assert.False(again.Current.ImageCleanup.AutoRemove);
        Assert.Equal(7, again.Current.ImageCleanup.MinimumPages);
        Assert.Equal(5, again.Current.ImageCleanup.MinArchives);
        var choice = Assert.Single(again.Current.CoverCompare.Choices);
        Assert.Equal(("A-X", 2), (choice.Key, choice.Index));
    }

    [Fact]
    public async Task CoverChoicesAreCappedKeepingTheNewest()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        var copy = store.Current.Clone();
        copy.CoverCompare.Choices = [.. Enumerable.Range(0, CoverCompareSettings.MaxChoices + 10).Select(i => new CoverChoiceEntry { Key = "k" + i, Index = 1 })];
        await store.SaveAsync(copy, CancellationToken.None);

        Assert.Equal(CoverCompareSettings.MaxChoices, store.Current.CoverCompare.Choices.Count);
        Assert.Equal("k10", store.Current.CoverCompare.Choices[0].Key);
    }
}
