using System.Text.Json;
using ComicBaeqqer.Core.Archives;

namespace ComicBaeqqer.Core.Tests.Archives;

public sealed class PageListTests
{
    private static string[] Strings(JsonElement element) => [.. element.EnumerateArray().Select(e => e.GetString()!)];

    public static IEnumerable<object[]> PageListVectors()
    {
        using var doc = TestData.ReadJson("archives-page-list.json");
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var expected = v.TryGetProperty("expected_pages_port", out var port) ? port : v.GetProperty("expected_pages_original");
            yield return [v.GetProperty("name").GetString()!, string.Join("\u0001", Strings(v.GetProperty("file_list"))), string.Join("\u0001", Strings(v.GetProperty("image_extensions"))), string.Join("\u0001", Strings(expected))];
        }
    }

    [Theory]
    [MemberData(nameof(PageListVectors))]
    public void ArchivesPageListVectors(string name, string files, string extensions, string expected)
    {
        var set = new HashSet<string>(extensions.Split('\u0001'), StringComparer.OrdinalIgnoreCase);
        var actual = PageList.FromEntries(files.Split('\u0001'), set);
        Assert.True(string.Join("\u0001", actual) == expected, name);
    }

    public static IEnumerable<object[]> NamedVectors()
    {
        using var doc = TestData.ReadJson("utils-page-name-list.json");
        var index = 0;
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            yield return [index++, string.Join("\u0001", Strings(v.GetProperty("input"))), string.Join("\u0001", Strings(v.GetProperty("imageExtensions"))), string.Join("\u0001", Strings(v.GetProperty("expected")))];
        }
    }

    [Theory]
    [MemberData(nameof(NamedVectors))]
    public void UtilsPageNameListVectors(int index, string input, string extensions, string expected)
    {
        var set = new HashSet<string>(extensions.Split('\u0001'), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expected, string.Join("\u0001", PageList.FromEntries(input.Split('\u0001'), set)));
        Assert.True(index >= 0);
    }

    public static IEnumerable<object[]> ScannerVectors()
    {
        using var doc = TestData.ReadJson("archives-scanner-page.json");
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var expected = v.GetProperty("expected_index");
            yield return [v.GetProperty("name").GetString()!, string.Join("\u0001", Strings(v.GetProperty("page_list"))), expected.ValueKind == JsonValueKind.Null ? -1 : expected.GetInt32()];
        }
    }

    [Theory]
    [MemberData(nameof(ScannerVectors))]
    public void ScannerPageVectors(string name, string pages, int expected)
    {
        var actual = PageList.GuessScannerPageIndex(pages.Split('\u0001'));
        Assert.Equal(expected < 0 ? null : expected, actual);
        Assert.NotEmpty(name);
    }

    [Fact]
    public void DefaultExtensionsAreCaseInsensitiveAndDoNotDependOnDecoders()
    {
        Assert.Equal(["a.JPG", "b.Tiff", "c.heic"], PageList.FromEntries(["c.heic", "a.JPG", "b.Tiff", "notes.txt"]));
    }

    [Fact]
    public void DirectoryEntriesHiddenFilesAndMacosxAreNotPages()
    {
        Assert.Equal(["01.jpg"], PageList.FromEntries(["dir/", "__macosx/01.jpg", "x/__MACOSX/02.png", ".jpg", "sub\\.hidden.png", "01.jpg"]));
    }

    [Fact]
    public void ExtensionNeedsRealBasenameExtension()
    {
        // ".jpg" is a hidden file without extension; "a.jpg.txt" ends in .txt; names with several dots use the last one.
        Assert.Equal(["a.b.c.png"], PageList.FromEntries([".jpg", "a.jpg.txt", "a.b.c.png", "noext"]));
    }

    [Fact]
    public void EmptyInputGivesEmptyList() => Assert.Empty(PageList.FromEntries([]));

    [Fact]
    public void ScannerGuessCountsCodePointsNotUtf16Units()
    {
        // Mode length is 7 code points (but 8 UTF-16 units) and there is no common prefix: "probably numbers" branch applies.
        var names = new[] { "😀" + "12.jpg", "😁" + "13.jpg", "😂" + "14.jpg", "😃" + "15.jpg", "😄" + "16.jpg", "😅" + "123.jpg" };
        Assert.Equal(5, PageList.GuessScannerPageIndex(names));
    }

    [Fact]
    public void ScannerGuessHandlesBackslashPaths()
    {
        var names = new List<string> { "ch\\01.jpg", "ch\\02.jpg", "ch\\03.jpg", "ch\\04.jpg", "ch\\05.jpg", "ch\\scanner_credit.jpg" };
        Assert.Equal(5, PageList.GuessScannerPageIndex(names));
    }
}
