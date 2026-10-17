using ComicBaeqqer.Core.Archives.SevenZip;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>RAR archive comment from the 7-Zip listing header (ComicBookInfo read, plan 09 9.3).</summary>
public sealed class SevenZipListingCommentTests
{
    [Fact]
    public void HeaderCommentIsCapturedIncludingContinuationLines()
    {
        const string output = "Path = a.rar\nType = Rar5\nPhysical Size = 100\nComment = {\"ComicBookInfo/1.0\":{\n\"series\":\"S\"}}\nSolid = -\n\n----------\nPath = 001.png\nSize = 5\nFolder = -\n";
        var listing = SevenZipListParser.Parse("a.rar", output);
        Assert.Equal("{\"ComicBookInfo/1.0\":{\n\"series\":\"S\"}}", listing.Comment);
        Assert.Equal("Rar5", listing.Type);
        Assert.False(listing.IsSolid);
        Assert.Single(listing.Entries);
    }

    [Fact]
    public void NoCommentLineYieldsEmptyComment()
    {
        var listing = SevenZipListParser.Parse("a.rar", "Path = a.rar\nType = Rar\n\n----------\nPath = 1.png\nSize = 5\n");
        Assert.Equal("", listing.Comment);
    }
}
