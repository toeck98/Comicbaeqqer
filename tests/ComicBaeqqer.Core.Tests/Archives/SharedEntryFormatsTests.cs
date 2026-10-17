#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Plan 09 section 9.3: Comic Rack and Comic Info XML share ComicInfo.xml inside an archive.</summary>
public sealed class SharedEntryFormatsTests : IDisposable
{
    private static readonly WriteTagsOptions NoApply = new() { ApplyArchiveInfo = false };
    private readonly TempRoot _root = new(readOnly: false);
    private readonly ComicArchiveFactory _factory;

    public SharedEntryFormatsTests()
    {
        var events = new FileEventBus();
        var ops = new SafeFileOperations(_root.Policy);
        _factory = new ComicArchiveFactory(
            new ArchiveDetector(),
            [new ZipArchiverFactory(ops), new FolderArchiverFactory()],
            new MetadataFormatRegistry([new ComicInfoFormat(ComicInfoProfile.V21), new ComicInfoFormat(ComicInfoProfile.V20)]),
            _root.Policy,
            new PathLockProvider(),
            ops,
            events);
    }

    public void Dispose() => _root.Dispose();

    private static GenericMetadata Meta()
    {
        var md = new GenericMetadata { Series = "Batman" };
        md.Tags.Add("tag1");
        return md;
    }

    private string Build(string name) => ZipFixtures.BuildPages(_root.P(name), 2);

    private static string Xml(IComicArchive archive, string id) =>
        Encoding.UTF8.GetString(archive.ReadRawTagBytesAsync(id, CancellationToken.None).GetAwaiter().GetResult()!);

    [Fact]
    public async Task BothSelected_WriteOneFileAs21()
    {
        using var archive = _factory.Open(Build("a.cbz"));
        var result = await archive.WriteTagsAsync(Meta(), ["cr", "cix"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("<Tags>tag1</Tags>", Xml(archive, "cix"));
        Assert.Equal(Xml(archive, "cix"), Xml(archive, "cr"));
    }

    [Fact]
    public async Task OnlyComicRack_DoesNotWriteVersion21Elements()
    {
        using var archive = _factory.Open(Build("b.cbz"));
        var result = await archive.WriteTagsAsync(Meta(), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.DoesNotContain("<Tags>", Xml(archive, "cr"));
        Assert.Contains("Tags", string.Join(' ', result.Warnings));
    }

    [Fact]
    public async Task PresentFormats_ListsBothProfilesForOneFile()
    {
        using var archive = _factory.Open(Build("c.cbz"));
        await archive.WriteTagsAsync(Meta(), ["cix"], NoApply, CancellationToken.None);
        Assert.Equal(["cix", "cr"], archive.GetPresentFormats());
        Assert.True(archive.HasTags("cr"));
        Assert.True(archive.HasTags("cix"));
    }

    [Fact]
    public async Task RemovingEitherProfile_RemovesTheSharedFile()
    {
        using var archive = _factory.Open(Build("d.cbz"));
        await archive.WriteTagsAsync(Meta(), ["cix"], NoApply, CancellationToken.None);
        var result = await archive.RemoveTagsAsync(["cr"], CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(archive.HasTags("cix"));
    }
}
