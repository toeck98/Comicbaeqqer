using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

// Module core-filesystem (owns tests/ComicBaeqqer.Core.Tests/FileSystem/). Skeleton smoke tests of the complete value types.
public sealed class FileSystemSmokeTests
{
    [Fact]
    public void FileLocationNavigates()
    {
        var file = new FileLocation("Comics", "Marvel/X-Men/X-Men 001.cbz");
        Assert.Equal("X-Men 001.cbz", file.Name);
        Assert.Equal(new FileLocation("Comics", "Marvel/X-Men"), file.Parent);
        Assert.Equal("Comics:/Marvel/X-Men/X-Men 001.cbz", file.ToString());
        Assert.Equal(file, new FileLocation("Comics", "Marvel/X-Men").Combine("X-Men 001.cbz"));
        Assert.True(FileLocation.Comparer.Equals(new FileLocation("comics", "a"), new FileLocation("Comics", "a")));
    }

    [Fact]
    public void FileEventBusDeliversUntilUnsubscribed()
    {
        var bus = new FileEventBus();
        var received = new List<FileEvent>();
        var subscription = bus.Subscribe(received.Add);
        bus.Subscribe(_ => throw new InvalidOperationException("must not break other handlers"));

        bus.Publish(new FileEvent(FileEventKind.Moved, "a.cbr", "a.cbz"));
        subscription.Dispose();
        bus.Publish(new FileEvent(FileEventKind.Deleted, "b.cbz"));

        var single = Assert.Single(received);
        Assert.Equal("a.cbz", single.NewPath);
    }

    [Theory]
    [InlineData("utils-recursive-filelist.json")]
    [InlineData("utils-unique-file.json")]
    [InlineData("archives-unique-file.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
