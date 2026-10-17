#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Text;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Tests.Archives;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Tags;

/// <summary>ComicBookInfo/1.0 (id cbl): pure format tests (plan 09 9.3).</summary>
public sealed class ComicBookInfoFormatTests
{
    private static readonly ComicBookInfoFormat Format = new();

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static JsonObject Cbi(TagWriteResult result) =>
        JsonNode.Parse(Encoding.UTF8.GetString(result.Data))!.AsObject()["ComicBookInfo/1.0"]!.AsObject();

    private static JsonObject Root(TagWriteResult result) => JsonNode.Parse(Encoding.UTF8.GetString(result.Data))!.AsObject();

    private const string Official = """
        {"appID":"ComicBookLover/221","lastModified":"2010-08-14 19:45:46 +0000","ComicBookInfo/1.0":{
        "series":"Watchmen","title":"A Brother to Dragons","publisher":"DC Comics","publicationMonth":10,"publicationYear":1986,
        "issue":1,"numberOfIssues":12,"volume":1,"numberOfVolumes":2,"rating":5,"genre":"Superhero, Drama","language":"English",
        "country":"United States","credits":[{"person":"Dave Gibbons","role":"Artist","primary":true},{"person":"Alan Moore","role":"writer","primary":false}],
        "tags":["Superhero","Alan Moore"],"comments":"Hello"}}
        """;

    [Fact]
    public void IdsAndStorageAreDescribed()
    {
        Assert.Equal("cbl", Format.Id);
        Assert.Equal("cbl", ComicBookInfoFormat.NormalizeId("cbi"));
        Assert.Equal("cr", ComicBookInfoFormat.NormalizeId("cr"));
        Assert.True(Format.StoredInArchiveComment);
        Assert.Equal("", Format.EntryName);
        Assert.True(Format.SupportsCreditRole("Anything"));
        Assert.False(Format.SupportsCreditRole(" "));
    }

    [Fact]
    public void RegistryMapsTheLegacyIdToCbl()
    {
        var registry = new MetadataFormatRegistry([new ComicInfoFormat(), Format]);
        Assert.Same(Format, registry.Find("cbi"));
        Assert.Same(Format, registry.Get("cbi"));
        Assert.Same(Format, registry.Find("cbl"));
        Assert.Null(registry.Find("nope"));
    }

    [Fact]
    public void ReadsTheOfficialExample()
    {
        var read = Format.Read(Bytes(Official));
        Assert.True(read.Success);
        var m = read.Metadata;
        Assert.Equal("Watchmen", m.Series);
        Assert.Equal("A Brother to Dragons", m.Title);
        Assert.Equal("DC Comics", m.Publisher);
        Assert.Equal(10, m.Month);
        Assert.Equal(1986, m.Year);
        Assert.Equal("1", m.Issue);
        Assert.Equal(12, m.IssueCount);
        Assert.Equal(1, m.Volume);
        Assert.Equal(2, m.VolumeCount);
        Assert.Equal(5m, m.CriticalRating);
        Assert.Equal(["Superhero", "Drama"], m.Genres);
        Assert.Equal("en", m.Language);
        Assert.Equal("United States", m.Country);
        Assert.Equal(["Superhero", "Alan Moore"], m.Tags);
        Assert.Equal("Hello", m.Description);
        Assert.Equal(2, m.Credits.Count);
        Assert.Equal(new Credit("Dave Gibbons", "Artist", true), m.Credits[0]);
        Assert.Equal(new Credit("Alan Moore", "Writer"), m.Credits[1]); // role spelling normalised
        Assert.Empty(read.Warnings);
    }

    [Theory]
    [InlineData("\"issue\":\"1.MU\"", "1.MU")]
    [InlineData("\"issue\":\"½\"", "½")]
    [InlineData("\"issue\":12", "12")]
    [InlineData("\"issue\":12.5", "12.5")]
    [InlineData("\"issue\":1.0", "1")]
    [InlineData("\"issue\":\"001\"", "001")]
    public void IssueAcceptsNumbersAndText(string json, string expected)
    {
        var read = Format.Read(Bytes("{\"ComicBookInfo/1.0\":{" + json + "}}"));
        Assert.Equal(expected, read.Metadata.Issue);
    }

    [Theory]
    [InlineData("\"rating\":3.5", 3.5)]
    [InlineData("\"rating\":\"4\"", 4)]
    [InlineData("\"rating\":\"2,5\"", 2.5)]
    public void RatingAcceptsDecimalsAndText(string json, double expected)
    {
        var read = Format.Read(Bytes("{\"ComicBookInfo/1.0\":{" + json + "}}"));
        Assert.Equal((decimal)expected, read.Metadata.CriticalRating);
    }

    [Fact]
    public void WrongTypesAreSkippedWithWarningsNotCrashes()
    {
        var json = """
            {"ComicBookInfo/1.0":{"series":["x"],"title":"T","publicationMonth":"soon","publicationYear":99999,"numberOfIssues":1.5,
            "rating":9,"tags":[1,"a","a",null],"credits":["x",{"role":"Writer"},{"person":"P","primary":"true"}],"genre":{"a":1},"volume":true}}
            """;
        var read = Format.Read(Bytes(json));
        Assert.True(read.Success);
        Assert.Null(read.Metadata.Series);
        Assert.Equal("T", read.Metadata.Title);
        Assert.Null(read.Metadata.Month);
        Assert.Null(read.Metadata.Year);
        Assert.Null(read.Metadata.IssueCount);
        Assert.Null(read.Metadata.CriticalRating);
        Assert.Null(read.Metadata.Volume);
        Assert.Equal(["a"], read.Metadata.Tags);
        var credit = Assert.Single(read.Metadata.Credits);
        Assert.Equal("P", credit.Person);
        Assert.True(credit.Primary);
        Assert.True(read.Warnings.Count >= 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"appID\":\"x\"}")]
    [InlineData("{\"ComicBookInfo/1.0\":5}")]
    [InlineData("{\"ComicBookInfo/1.0\":")]
    [InlineData("null")]
    public void InvalidBlocksFailWithoutThrowing(string text)
    {
        // Regression: the reference crashed with a KeyError when "ComicBookInfo/1.0" was missing.
        Assert.False(Format.IsValid(Bytes(text)));
        var read = Format.Read(Bytes(text));
        Assert.False(read.Success);
        Assert.NotNull(read.Error);
        Assert.NotNull(read.Metadata);
    }

    [Fact]
    public void DeeplyNestedAndHugeInputIsRejectedOrHandled()
    {
        var deep = new string('[', 5000) + new string(']', 5000);
        Assert.False(Format.IsValid(Bytes(deep)));
        var huge = "{\"ComicBookInfo/1.0\":{\"comments\":\"" + new string('x', 2_000_000) + "\"}}";
        var read = Format.Read(Bytes(huge));
        Assert.True(read.Success);
        Assert.Equal(2_000_000, read.Metadata.Description!.Length);
    }

    [Fact]
    public void ToleratesBomTrailingNulsTrailingCommasAndInvalidUtf8()
    {
        var bytes = new List<byte> { 0xEF, 0xBB, 0xBF };
        bytes.AddRange(Bytes("{\"ComicBookInfo/1.0\":{\"series\":\"A\",},}"));
        bytes.AddRange([0, 0]);
        Assert.Equal("A", Format.Read(bytes.ToArray()).Metadata.Series);
        var bad = Bytes("{\"ComicBookInfo/1.0\":{\"series\":\"A").Concat(new byte[] { 0xFF }).Concat(Bytes("B\"}}")).ToArray();
        Assert.True(Format.Read(bad).Success);
    }

    [Fact]
    public void ContainerKeyIsFoundCaseInsensitively()
    {
        Assert.Equal("S", Format.Read(Bytes("{\"comicbookinfo/1.0\":{\"series\":\"S\"}}")).Metadata.Series);
    }

    [Fact]
    public void WritesOfficialShapeWithoutEmptyValues()
    {
        // Regression: the reference wrote empty strings/lists/None values.
        var result = Format.Write(new GenericMetadata { Series = "Saga", Issue = "4", Title = "  ", Publisher = "", Tags = new OrderedStringSet(["", " "]) }, []);
        var cbi = Cbi(result);
        Assert.Equal(["series", "issue"], cbi.Select(p => p.Key));
        Assert.Equal("Saga", (string)cbi["series"]!);
        Assert.Equal(4, (int)cbi["issue"]!);
        Assert.Equal(System.Text.Json.JsonValueKind.Number, cbi["issue"]!.GetValueKind());
    }


    [Theory]
    [InlineData("1.MU")]
    [InlineData("12.5")]
    [InlineData("½")]
    [InlineData("001")]
    [InlineData("-1")]
    [InlineData("5AU")]
    public void IssueThatIsNotAPlainIntegerIsKeptAsText(string issue)
    {
        // Regression: the reference forced issue into an int and lost "1.MU" or half issues.
        var result = Format.Write(new GenericMetadata { Issue = issue }, []);
        var node = Cbi(result)["issue"]!;
        Assert.Equal(System.Text.Json.JsonValueKind.String, node.GetValueKind());
        Assert.Equal(issue, Format.Read(result.Data).Metadata.Issue);
    }

    [Theory]
    [InlineData(5, "5")]
    [InlineData(3.5, "3.5")]
    public void RatingKeepsFractions(double rating, string text)
    {
        var result = Format.Write(new GenericMetadata { CriticalRating = (decimal)rating }, []);
        Assert.Equal(text, Cbi(result)["rating"]!.ToJsonString());
        Assert.Equal((decimal)rating, Format.Read(result.Data).Metadata.CriticalRating);
    }

    [Fact]
    public void ZeroRatingAndOutOfRangeMonthYearAreNotWritten()
    {
        var cbi = Cbi(Format.Write(new GenericMetadata { CriticalRating = 0, Month = 13, Year = 0, Volume = 0, IssueCount = 0 }, []));
        Assert.Empty(cbi);
    }

    [Fact]
    public void LastModifiedHasATimeZoneAndAppIdHasOurName()
    {
        // Regression: lastModified had no zone and appID was fixed "ComicTagger/1.0.0".
        var root = Root(Format.Write(new GenericMetadata { Series = "S" }, []));
        var modified = (string)root["lastModified"]!;
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \+0000$", modified);
        Assert.True(DateTime.UtcNow - DateTime.Parse(modified.Replace(" +0000", ""), System.Globalization.CultureInfo.InvariantCulture) < TimeSpan.FromMinutes(5));
        var appId = (string)root["appID"]!;
        Assert.StartsWith("ComicBäqqer/", appId);
        Assert.DoesNotContain("ComicTagger", appId);
    }

    [Fact]
    public void OutputIsPureAscii()
    {
        var result = Format.Write(new GenericMetadata { Series = "Tüte ✓ 😀", Description = "ä" }, []);
        Assert.All(result.Data, b => Assert.True(b < 0x80));
        Assert.Equal("Tüte ✓ 😀", Format.Read(result.Data).Metadata.Series);
    }

    [Fact]
    public void TagsKeepOrderAndHaveNoDuplicates()
    {
        // Regression: the reference wrote an unordered set.
        var tags = new OrderedStringSet(["zeta", "alpha", "mid"]);
        var result = Format.Write(new GenericMetadata { Tags = tags }, []);
        Assert.Equal(["zeta", "alpha", "mid"], Cbi(result)["tags"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(["zeta", "alpha", "mid"], Format.Read(result.Data).Metadata.Tags);
    }

    [Fact]
    public void CreditsAndGenresAndLanguageRoundTrip()
    {
        var md = new GenericMetadata
        {
            Language = "de",
            Country = "DE",
            Genres = new OrderedStringSet(["Action", "Comedy"]),
            Credits = [new Credit("A", "Writer", true), new Credit("", "Inker"), new Credit("B", "Cover")],
        };
        var result = Format.Write(md, []);
        var cbi = Cbi(result);
        Assert.Equal("German", (string)cbi["language"]!);
        Assert.Equal("Germany", (string)cbi["country"]!);
        Assert.Equal("Action, Comedy", (string)cbi["genre"]!);
        Assert.Equal(2, cbi["credits"]!.AsArray().Count);
        Assert.Single(result.Warnings);
        var back = Format.Read(result.Data).Metadata;
        Assert.Equal("de", back.Language);
        Assert.Equal(["Action", "Comedy"], back.Genres);
        Assert.Equal([new Credit("A", "Writer", true), new Credit("B", "Cover")], back.Credits);
    }

    [Fact]
    public void RoundTripOfAllFields()
    {
        var md = new GenericMetadata
        {
            Series = "S", Title = "T", Publisher = "P", Month = 2, Year = 2020, Issue = "7", IssueCount = 9, Volume = 3, VolumeCount = 4,
            CriticalRating = 4, Description = "d \"quoted\" \\ \n line", Tags = new OrderedStringSet(["a", "b"]), Language = "fr",
        };
        var back = Format.Read(Format.Write(md, []).Data).Metadata;
        Assert.Equal("S", back.Series);
        Assert.Equal("T", back.Title);
        Assert.Equal("P", back.Publisher);
        Assert.Equal(2, back.Month);
        Assert.Equal(2020, back.Year);
        Assert.Equal("7", back.Issue);
        Assert.Equal(9, back.IssueCount);
        Assert.Equal(3, back.Volume);
        Assert.Equal(4, back.VolumeCount);
        Assert.Equal(4m, back.CriticalRating);
        Assert.Equal("d \"quoted\" \\ \n line", back.Description);
        Assert.Equal(["a", "b"], back.Tags);
        Assert.Equal("fr", back.Language);
    }

    [Fact]
    public void ExistingBlockIsUsedAsTemplateAndForeignKeysSurvive()
    {
        var existing = Bytes("""{"appID":"Other/1","vendorKey":{"x":1},"ComicBookInfo/1.0":{"series":"Old","title":"OldT","vendorField":"keep","tags":["old"]}}""");
        var result = Format.Write(new GenericMetadata { Series = "New" }, existing);
        var root = Root(result);
        Assert.Equal(1, (int)root["vendorKey"]!["x"]!);
        Assert.StartsWith("ComicBäqqer/", (string)root["appID"]!);
        var cbi = root["ComicBookInfo/1.0"]!.AsObject();
        Assert.Equal("New", (string)cbi["series"]!);
        Assert.Null(cbi["title"]); // cleared field is removed
        Assert.Null(cbi["tags"]);
        Assert.Equal("keep", (string)cbi["vendorField"]!);
    }

    [Fact]
    public void NonCbiExistingContentIsIgnoredAsTemplate()
    {
        var result = Format.Write(new GenericMetadata { Series = "N" }, Bytes("just a note"));
        Assert.Equal("N", (string)Cbi(result)["series"]!);
    }

    [Fact]
    public void ReadRawReturnsText()
    {
        Assert.Contains("Watchmen", Format.ReadRaw(Bytes(Official)));
        Assert.Equal("", Format.ReadRaw([]));
    }

    [Fact]
    public void SupportedFieldsExcludeWhatTheFormatCannotStore()
    {
        Assert.Contains(MetadataField.Series, Format.SupportedFields);
        Assert.DoesNotContain(MetadataField.Pages, Format.SupportedFields);
        var md = new GenericMetadata { Series = "S", Gtin = "123", Imprint = "Vertigo" };
        var lost = FormatCompatibility.FieldsNotStoredBy(Format, md);
        Assert.Equal(2, lost.Count);
        Assert.Empty(FormatCompatibility.FieldsNotStoredBy(new ComicInfoFormat(), new GenericMetadata { Series = "S" }));
    }
}

/// <summary>ComicBookInfo stored in the ZIP archive comment through the comic archive (plan 09 9.3).</summary>
public sealed class ComicBookInfoArchiveTests : IDisposable
{
    private static readonly WriteTagsOptions NoApply = new() { ApplyArchiveInfo = false };

    private readonly TempRoot _root = new();
    private readonly ComicArchiveFactory _factory;

    public ComicBookInfoArchiveTests()
    {
        var events = new FileEventBus();
        var ops = new SafeFileOperations(_root.Policy);
        _factory = new ComicArchiveFactory(
            new ArchiveDetector(),
            [new ZipArchiverFactory(ops), new FolderArchiverFactory()],
            new MetadataFormatRegistry([new ComicInfoFormat(), new ComicBookInfoFormat()]),
            _root.Policy,
            new PathLockProvider(),
            ops,
            events);
    }

    public void Dispose() => _root.Dispose();

    private string Zip(string name = "a.cbz", int pages = 2) => ZipFixtures.BuildPages(_root.P(name), pages);

    private static GenericMetadata Meta(string series = "Saga") => new() { Series = series, Issue = "4", Year = 2012 };

    [Fact]
    public async Task WritesAndReadsTheArchiveComment()
    {
        var path = Zip();
        using (var archive = _factory.Open(path))
        {
            Assert.False(archive.HasTags("cbl"));
            var result = await archive.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None);
            Assert.Equal(OperationStatus.Success, result.Status);
            Assert.True(archive.HasTags("cbl"));
            Assert.Equal(["cbl"], archive.GetPresentFormats());
            Assert.Contains("ComicBookInfo/1.0", archive.GetComment());
        }

        using var again = _factory.Open(path);
        var read = await again.ReadTagsAsync("cbl", CancellationToken.None);
        Assert.True(read.Success);
        Assert.Equal("Saga", read.Metadata.Series);
        Assert.Equal("4", read.Metadata.Issue);
        Assert.Equal(2, read.Metadata.PageCount);
        Assert.Contains("Saga", await again.ReadRawTagsAsync("cbl", CancellationToken.None));
        Assert.False(again.HasTags("cr")); // no ComicInfo.xml was added
    }

    [Fact]
    public async Task LegacyIdCbiWorksEverywhere()
    {
        var path = Zip();
        using var archive = _factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.WriteTagsAsync(Meta(), ["cbi", "cbl"], NoApply, CancellationToken.None)).Status);
        Assert.True(archive.HasTags("cbi"));
        Assert.Equal("Saga", (await archive.ReadTagsAsync("cbi", CancellationToken.None)).Metadata.Series);
    }

    [Fact]
    public async Task WritesComicInfoAndCblTogetherInOneRewrite()
    {
        var path = Zip();
        using var archive = _factory.Open(path);
        var result = await archive.WriteTagsAsync(Meta(), ["cr", "cbl"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(["cr", "cbl"], archive.GetPresentFormats());
    }

    [Fact]
    public async Task ForeignCommentIsNeverOverwrittenWithoutAsking()
    {
        var path = Zip();
        ZipFixtures.SetRawComment(path, Encoding.UTF8.GetBytes("Scanned by Hans"));
        using var archive = _factory.Open(path);
        Assert.False(archive.HasTags("cbl")); // not ComicBookInfo
        var before = File.ReadAllBytes(path);

        var refused = await archive.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, refused.Status);
        Assert.Equal("foreign-comment", refused.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("Scanned by Hans", archive.GetComment());

        var allowed = await archive.WriteTagsAsync(Meta(), ["cbl"], new WriteTagsOptions { ApplyArchiveInfo = false, OverwriteForeignComment = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, allowed.Status);
        Assert.True(archive.HasTags("cbl"));
    }

    [Fact]
    public async Task WritingOnlyComicInfoKeepsAnyCommentUntouched()
    {
        var path = Zip();
        ZipFixtures.SetRawComment(path, Encoding.UTF8.GetBytes("Scanned by Hans"));
        using var archive = _factory.Open(path);
        var result = await archive.WriteTagsAsync(Meta(), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("Scanned by Hans", archive.GetComment());

        using var other = _factory.Open(Zip("b.cbz"));
        await other.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None);
        var comment = other.GetComment();
        await other.WriteTagsAsync(Meta("Other"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(comment, other.GetComment());
    }

    [Fact]
    public async Task RewritingCblKeepsForeignKeysOfTheOldBlock()
    {
        var path = Zip();
        ZipFixtures.SetRawComment(path, Encoding.UTF8.GetBytes("""{"ComicBookInfo/1.0":{"series":"Old","extra":"keep"}}"""));
        using var archive = _factory.Open(path);
        Assert.True(archive.HasTags("cbl"));
        Assert.Equal(OperationStatus.Success, (await archive.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None)).Status);
        Assert.Contains("\"extra\":\"keep\"", archive.GetComment());
        Assert.Contains("Saga", archive.GetComment());
    }

    [Fact]
    public async Task LegacyCodePageCommentIsReadAndNeverBreaks()
    {
        var path = Zip();
        // CP437 bytes (invalid UTF-8) around a valid JSON block
        var json = new List<byte>(Encoding.ASCII.GetBytes("{\"ComicBookInfo/1.0\":{\"series\":\"Caf"));
        json.Add(0x82); // e-acute in CP437
        json.AddRange(Encoding.ASCII.GetBytes("\"}}"));
        ZipFixtures.SetRawComment(path, json.ToArray());
        using var archive = _factory.Open(path);
        Assert.True(archive.HasTags("cbl"));
        Assert.Equal("Café", (await archive.ReadTagsAsync("cbl", CancellationToken.None)).Metadata.Series);
    }

    [Fact]
    public async Task OversizedCommentIsRefusedInsteadOfCut()
    {
        var path = Zip();
        var before = File.ReadAllBytes(path);
        using var archive = _factory.Open(path);
        var big = new GenericMetadata { Series = "S", Description = new string('x', 70_000) };
        var result = await archive.WriteTagsAsync(big, ["cbl"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("65535", result.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task HugeForeignCommentIsNotABlock()
    {
        var path = Zip();
        ZipFixtures.SetRawComment(path, Encoding.ASCII.GetBytes(new string('{', 60_000)));
        using var archive = _factory.Open(path);
        Assert.False(archive.HasTags("cbl"));
        Assert.Empty(archive.GetPresentFormats());
        var read = await archive.ReadTagsAsync("cbl", CancellationToken.None);
        Assert.True(read.Success);
        Assert.True(read.Metadata.IsEmpty);
    }

    [Fact]
    public async Task InvalidJsonCommentIsNotABlock()
    {
        var path = Zip();
        ZipFixtures.SetRawComment(path, Encoding.UTF8.GetBytes("{\"ComicBookInfo/1.0\": nope"));
        using var archive = _factory.Open(path);
        Assert.False(archive.HasTags("cbl"));
    }

    [Fact]
    public async Task RemoveTagsClearsOnlyAComicBookInfoComment()
    {
        var path = Zip();
        using var archive = _factory.Open(path);
        await archive.WriteTagsAsync(Meta(), ["cbl", "cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, (await archive.RemoveTagsAsync(["cbl"], CancellationToken.None)).Status);
        Assert.Equal("", archive.GetComment());
        Assert.Equal(["cr"], archive.GetPresentFormats());

        var foreign = Zip("f.cbz");
        ZipFixtures.SetRawComment(foreign, Encoding.UTF8.GetBytes("note"));
        using var other = _factory.Open(foreign);
        var result = await other.RemoveTagsAsync(["cbl"], CancellationToken.None);
        Assert.Equal("unchanged", result.Detail);
        Assert.Equal("note", other.GetComment());
    }

    [Fact]
    public async Task RawBytesRoundTripForUndoSnapshots()
    {
        var path = Zip();
        using var archive = _factory.Open(path);
        Assert.Null(await archive.ReadRawTagBytesAsync("cbl", CancellationToken.None));
        await archive.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None);
        var original = await archive.ReadRawTagBytesAsync("cbl", CancellationToken.None);
        Assert.NotNull(original);

        await archive.WriteTagsAsync(Meta("Changed"), ["cbl"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, (await archive.WriteRawTagsAsync("cbl", original, NoApply, CancellationToken.None)).Status);
        Assert.Equal(original, await archive.ReadRawTagBytesAsync("cbl", CancellationToken.None));

        // restoring "no block" removes the comment
        Assert.Equal(OperationStatus.Success, (await archive.WriteRawTagsAsync("cbl", null, NoApply, CancellationToken.None)).Status);
        Assert.Equal("", archive.GetComment());
    }

    [Fact]
    public async Task FolderArchivesCannotStoreCbl()
    {
        var folder = _root.P("folder");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "001.png"), ZipFixtures.Png(10, 10));
        using var archive = _factory.Open(folder);
        var result = await archive.WriteTagsAsync(Meta(), ["cbl"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("ZIP", result.Message);
        Assert.False(archive.HasTags("cbl"));
    }

    [Fact]
    public async Task DryRunDoesNotTouchTheFile()
    {
        var path = Zip();
        var before = File.ReadAllBytes(path);
        using var archive = _factory.Open(path);
        var result = await archive.WriteTagsAsync(Meta(), ["cbl"], new WriteTagsOptions { ApplyArchiveInfo = false, DryRun = true }, CancellationToken.None);
        Assert.Equal("dry-run", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}
