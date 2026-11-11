using ComicBaeqqer.Web.Components.Editor;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Messages shown in the UI must not reveal absolute server paths.</summary>
public sealed class MessageTextTests
{
    [Fact]
    public void AbsolutePathIsReplacedByTheFileName()
    {
        var full = Path.Combine(Path.GetTempPath(), "secret-dir", "book.cbz");

        var text = MessageText.HidePath($"Cannot read '{full}': broken", full);

        Assert.Equal("Cannot read 'book.cbz': broken", text);
    }

    [Theory]
    [InlineData(null, "x")]
    [InlineData("", "x")]
    [InlineData("no path here", null)]
    [InlineData("no path here", "")]
    public void MissingInputIsReturnedUnchanged(string? message, string? path) =>
        Assert.Equal(message, MessageText.HidePath(message, path));

    [Theory]
    [InlineData(@"Access to the path 'C:\Users\me\Comics\Batman' is denied.", "Access to the path 'Batman' is denied.")]
    [InlineData(@"Cannot move '\\nas\share\Comics\Batman' now", "Cannot move 'Batman' now")]
    [InlineData("Could not find file '/srv/comics/Batman/a.cbz'.", "Could not find file 'a.cbz'.")]
    [InlineData("Nothing to hide, a/b is fine", "Nothing to hide, a/b is fine")]
    public void AnyAbsolutePathIsReducedToItsLastSegment(string message, string expected) =>
        Assert.Equal(expected, MessageText.HideAbsolutePaths(message));
}
