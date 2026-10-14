using ComicBaeqqer.Core.FilenameParsing;

namespace ComicBaeqqer.Core.Tests.FilenameParsing;

// Module core-filename-parser (owns tests/ComicBaeqqer.Core.Tests/FilenameParsing/). Skeleton smoke tests.
public sealed class FilenameParsingSmokeTests
{
    [Fact]
    public void KeywordTableKeepsStaticEntries()
    {
        var keywords = LexerKeywords.WithPublishers(["marvel", "image", "dark horse", "cbz"]);
        Assert.Equal(LexItemType.Publisher, keywords.Entries["image"]);
        Assert.Equal(LexItemType.ArchiveType, keywords.Entries["cbz"]);
        Assert.False(keywords.Entries.ContainsKey("dark horse"));
    }

    [Theory]
    [InlineData("filename-lexer-tokens.json")]
    [InlineData("filename-original-parser.json")]
    [InlineData("filename-complicated-parser.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
