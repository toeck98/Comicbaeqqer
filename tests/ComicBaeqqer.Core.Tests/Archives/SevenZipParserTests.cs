#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>
/// Parser tests on recorded 7-Zip output (no installed 7-Zip needed, plan 01 "Tests"). Files named "...-win-7z26" were recorded
/// with the real tool; "synthetic-..." files reproduce the documented layout of other variants (7zz/p7zip/7zr/7za).
/// </summary>
public sealed class SevenZipParserTests
{
    private static string Fixture(string name) => File.ReadAllText(TestData.PathOf("core-archives/" + name));

    [Fact]
    public void ParsesRecorded7zListingWithUmlautsSpacesAndBrackets()
    {
        var listing = SevenZipListParser.Parse("sample.7z", Fixture("list-7z-win-7z26.txt"));
        Assert.Equal("7z", listing.Type);
        Assert.True(listing.IsSolid);
        Assert.False(listing.IsEncrypted);
        Assert.Equal(5, listing.Entries.Count);
        var names = listing.Entries.Where(e => !e.IsDirectory).Select(e => e.Path).ToArray();
        Assert.Contains("001 Cover (Äpfel).jpg", names);
        Assert.Contains("Ünder Ordner/02 Seite [x] ü.png", names); // backslash separators are normalised
        Assert.Contains("ComicInfo.xml", names);
        var folder = Assert.Single(listing.Entries, e => e.IsDirectory);
        Assert.Equal("Ünder Ordner", folder.Path);
        var cover = listing.Entries.Single(e => e.Path.StartsWith("001", StringComparison.Ordinal));
        Assert.Equal(11, cover.Size);
        Assert.NotNull(cover.Modified);
        Assert.Equal(2026, cover.Modified!.Value.Year);
    }

    [Fact]
    public void ZeroByteFilesAreListed()
    {
        // B-31 (original rar.py dropped zero-size entries, so an empty ComicInfo.xml was invisible)
        var listing = SevenZipListParser.Parse("sample.7z", Fixture("list-7z-win-7z26.txt"));
        var empty = Assert.Single(listing.Entries, e => e.Path == "leer.txt");
        Assert.Equal(0, empty.Size);
        Assert.False(empty.IsDirectory);
    }

    [Fact]
    public void WorksWithoutHeaderWhenListedWithBa()
    {
        var listing = SevenZipListParser.Parse("sample.7z", Fixture("list-7z-win-7z26-ba.txt"));
        Assert.Null(listing.Type);
        Assert.Equal(5, listing.Entries.Count);
    }

    [Fact]
    public void ParsesRecordedRar5()
    {
        var listing = SevenZipListParser.Parse("fake_cbr.cbr", Fixture("list-rar5-win-7z26.txt"));
        Assert.Equal("Rar5", listing.Type);
        Assert.Equal(ArchiveFormat.Rar, SevenZipListParser.FormatOf(listing.Type));
        Assert.False(listing.IsSolid);
        Assert.Equal(10, listing.Entries.Count);
        Assert.All(listing.Entries, e => Assert.Equal(2, e.Size));
        Assert.Contains(listing.Entries, e => e.Path == ".ignored.jpg");
        Assert.Contains(listing.Entries, e => e.Path == "!cover.jpg");
        Assert.Equal(20, listing.TotalSize);
    }

    [Fact]
    public void ParsesRecordedTarWithModeInsteadOfAttributes()
    {
        var listing = SevenZipListParser.Parse("sample.tar", Fixture("list-tar-win-7z26.txt"));
        Assert.Equal("tar", listing.Type);
        Assert.Equal(ArchiveFormat.Tar, SevenZipListParser.FormatOf(listing.Type));
        Assert.Contains(listing.Entries, e => e.IsDirectory && e.Path == "Ünder Ordner");
        Assert.Equal(4, listing.Entries.Count(e => !e.IsDirectory));
    }

    [Fact]
    public void ParsesRecordedEncryptedArchive()
    {
        var listing = SevenZipListParser.Parse("enc.7z", Fixture("list-7z-encrypted-win-7z26.txt"));
        Assert.True(listing.IsEncrypted);
        var entry = Assert.Single(listing.Entries);
        Assert.True(entry.Encrypted);
        Assert.Equal("ComicInfo.xml", entry.Path);
    }

    [Fact]
    public void ParsesLinuxTarListing()
    {
        var listing = SevenZipListParser.Parse("/srv/comics/Batman (2016) #12.cbt", Fixture("synthetic-list-tar-linux-7zz.txt"));
        Assert.Equal("tar", listing.Type);
        Assert.Equal(4, listing.Entries.Count);
        Assert.Equal(["pages/page 001 (Cover).jpg", "pages/Seite 2 - Größe.png", "ComicInfo.xml"], listing.Entries.Where(e => !e.IsDirectory).Select(e => e.Path));
        Assert.Contains(listing.Entries, e => e.IsDirectory && e.Path == "pages");
        Assert.Equal(0, listing.Entries.Single(e => e.Path == "ComicInfo.xml").Size);
    }

    [Fact]
    public void ParsesSolidRar4FromP7zip()
    {
        var listing = SevenZipListParser.Parse("/home/tim/Old Comic.cbr", Fixture("synthetic-list-rar4-solid-p7zip.txt"));
        Assert.Equal("Rar", listing.Type);
        Assert.True(listing.IsSolid);
        Assert.Equal(3, listing.Entries.Count);
        Assert.True(listing.Entries.Single(e => e.Path == "Old Comic").IsDirectory);
        Assert.Equal("A -rw-r--r--", listing.Entries[0].Attributes);
        Assert.False(listing.IsEncrypted);
    }

    [Fact]
    public void WindowsLineEndingsAndMissingBlankLinesAreTolerated()
    {
        var text = "Type = 7z\r\nSolid = +\r\n\r\n----------\r\nPath = a.jpg\r\nSize = 5\r\nPath = b b.jpg\r\nSize = 7\r\nEncrypted = +\r\n";
        var listing = SevenZipListParser.Parse("x", text);
        Assert.True(listing.IsSolid);
        Assert.Equal(["a.jpg", "b b.jpg"], listing.Entries.Select(e => e.Path));
        Assert.True(listing.Entries[1].Encrypted);
        Assert.Equal(12, listing.TotalSize);
    }

    [Fact]
    public void EmptyAndGarbageOutputGiveEmptyListing()
    {
        Assert.Empty(SevenZipListParser.Parse("x", "").Entries);
        var garbage = SevenZipListParser.Parse("x", "Errors: 1\n\nERROR: x : Cannot open the file as archive\n");
        Assert.Empty(garbage.Entries);
        Assert.Null(garbage.Type);
    }

    [Fact]
    public void AlternateDataStreamsAreSkipped()
    {
        var text = "----------\nPath = page.jpg\nSize = 3\nAlternate Stream = -\n\nPath = page.jpg:Zone.Identifier\nSize = 26\nAlternate Stream = +\n";
        var listing = SevenZipListParser.Parse("x", text);
        Assert.Equal(["page.jpg"], listing.Entries.Select(e => e.Path));
    }

    [Theory]
    [InlineData("D", true)]
    [InlineData("D_ drwxr-xr-x", true)]
    [InlineData("D drwxr-xr-x", true)]
    [InlineData("drwxr-xr-x", true)]
    [InlineData("A", false)]
    [InlineData("A -rw-r--r--", false)]
    [InlineData(" -rw-rw-r--", false)]
    [InlineData("RA", false)]
    [InlineData("", false)]
    public void RecognisesDirectoryAttributes(string attributes, bool expected) =>
        Assert.Equal(expected, SevenZipListParser.AttributesMarkDirectory(attributes));

    [Theory]
    [InlineData("zip", ArchiveFormat.Zip)]
    [InlineData("7z", ArchiveFormat.SevenZip)]
    [InlineData("Rar", ArchiveFormat.Rar)]
    [InlineData("Rar5", ArchiveFormat.Rar)]
    [InlineData("tar", ArchiveFormat.Tar)]
    [InlineData("Iso", ArchiveFormat.Unknown)]
    [InlineData(null, ArchiveFormat.Unknown)]
    public void MapsListingTypeToFormat(string? type, ArchiveFormat expected) =>
        Assert.Equal(expected, SevenZipListParser.FormatOf(type));

    [Fact]
    public void InfoParserReadsRecordedWindowsOutput()
    {
        var info = SevenZipInfoParser.Parse(Fixture("info-win-7z26.txt"));
        Assert.True(info.Recognised);
        Assert.Equal("26.04", info.Version);
        Assert.Equal(SevenZipVariant.Official, info.Variant);
        Assert.Contains("7z", info.Formats);
        Assert.Contains("zip", info.Formats);
        Assert.Contains("tar", info.Formats);
        Assert.Contains("rar", info.Formats);
        Assert.Contains("rar5", info.Formats);
        Assert.DoesNotContain("copy", info.Formats); // codecs are a different section
    }

    [Fact]
    public void SevenZrOnlyReads7z()
    {
        var info = SevenZipInfoParser.Parse(Fixture("synthetic-info-7zr.txt"));
        Assert.Equal("23.01", info.Version);
        Assert.Equal(["7z"], info.Formats);
        var status = new SevenZipStatus(true, "7zr.exe", info.Version, info.Variant, null, DateTimeOffset.UtcNow) { Formats = info.Formats };
        Assert.True(status.Supports(ArchiveFormat.SevenZip));
        Assert.False(status.Supports(ArchiveFormat.Rar));
        Assert.False(status.Supports(ArchiveFormat.Tar));
        Assert.False(status.Supports(ArchiveFormat.Zip));
    }

    [Fact]
    public void SevenZaReadsZipAndTarButNotRar()
    {
        var info = SevenZipInfoParser.Parse(Fixture("synthetic-info-7za.txt"));
        var status = new SevenZipStatus(true, "7za.exe", info.Version, info.Variant, null, DateTimeOffset.UtcNow) { Formats = info.Formats };
        Assert.True(status.Supports(ArchiveFormat.Tar));
        Assert.True(status.Supports(ArchiveFormat.Zip));
        Assert.True(status.Supports(ArchiveFormat.SevenZip));
        Assert.False(status.Supports(ArchiveFormat.Rar));
    }

    [Fact]
    public void P7zipIsRecognisedByItsSecondBannerLine()
    {
        var info = SevenZipInfoParser.Parse(Fixture("synthetic-info-p7zip-16.02.txt"));
        Assert.Equal(SevenZipVariant.P7Zip, info.Variant);
        Assert.Equal("16.02", info.Version);
        Assert.Contains("rar", info.Formats);
        Assert.Contains("zip", info.Formats);
    }

    [Fact]
    public void OfficialLinuxBuildWithRarIsRecognised()
    {
        var info = SevenZipInfoParser.Parse(Fixture("synthetic-info-7zz-linux-with-rar.txt"));
        Assert.Equal(SevenZipVariant.Official, info.Variant);
        Assert.Equal("24.08", info.Version);
        Assert.Contains("rar5", info.Formats);
        Assert.Contains("tar", info.Formats);
    }

    [Fact]
    public void InfoParserRejectsForeignOutput()
    {
        var info = SevenZipInfoParser.Parse("host-name-of-this-machine\n");
        Assert.False(info.Recognised);
        Assert.Empty(info.Formats);
    }
}
