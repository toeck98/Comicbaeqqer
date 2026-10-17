using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Plan 09 section 9.3: Tags column per format, copy hint, shared entry (Comic Rack / Comic Info XML).</summary>
public sealed class FormatProfilesTests
{
    private static readonly MetadataFormatRegistry Registry = new([new ComicInfoFormat(ComicInfoProfile.V21), new ComicInfoFormat(ComicInfoProfile.V20)]);

    private static FileEntry File(int kinds, bool tags = true) => new()
    {
        Name = "a",
        Location = new FileLocation("R", "a"),
        Version = new FileVersion(1, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        Index = new IndexEntry { Location = new FileLocation("R", "a"), Version = new FileVersion(1, DateTime.UtcNow), HasTags = tags, TagKinds = kinds },
    };

    [Theory]
    [InlineData(IndexTagKinds.ComicInfo, "CR/CIX")]
    [InlineData(IndexTagKinds.ComicBookLover, "CBL")]
    [InlineData(IndexTagKinds.ComicInfo | IndexTagKinds.ComicBookLover, "CR/CIX, CBL")]
    public void TagsColumnNamesTheFormats(int kinds, string expected) => Assert.Equal(expected, FileListModel.TagsText(File(kinds)));

    [Fact]
    public void TagsColumnFallsBackToCheckmarkWhenUnclassified()
    {
        Assert.Equal("✔", FileListModel.TagsText(File(0)));
        Assert.Equal("–", FileListModel.TagsText(File(0, tags: false)));
    }

    [Fact]
    public void TagKindsOfFormatIds()
    {
        Assert.Equal(IndexTagKinds.ComicInfo, IndexTagKinds.Of(["cix", "cr"]));
        Assert.Equal(IndexTagKinds.ComicInfo | IndexTagKinds.ComicBookLover, IndexTagKinds.Of(["cr", "cbl"]));
        Assert.Equal(IndexTagKinds.ComicBookLover, IndexTagKinds.Of(["cbi"]));
        Assert.Equal(IndexTagKinds.Other, IndexTagKinds.Of(["x"]));
        Assert.Equal(0, IndexTagKinds.Of([]));
    }

    [Fact]
    public void CopyHintListsFieldsTheTargetDoesNotKnow()
    {
        var lost = FormatCopyHint.UnsupportedFields(Registry, ["cix"], ["cr"]);
        Assert.Contains("Tags", lost);
        Assert.Contains("GTIN", lost);
        Assert.Contains("Übersetzer", lost);
        Assert.Contains("Story-Arc-Nummern", lost);
        Assert.Empty(FormatCopyHint.UnsupportedFields(Registry, ["cr"], ["cix"]));
        Assert.Contains("Hinweis", FormatCopyHint.Sentence(Registry, ["cix"], ["cr"]));
        Assert.Equal("", FormatCopyHint.Sentence(Registry, ["cr"], ["cix"]));
    }

    [Fact]
    public void ComicRackAndComicInfoXmlShareOneEntry()
    {
        Assert.True(FormatCopyHint.SharesEntry(Registry, "cr", "cix"));
        Assert.False(FormatCopyHint.SharesEntry(Registry, "cr", "unknown"));
    }
}
