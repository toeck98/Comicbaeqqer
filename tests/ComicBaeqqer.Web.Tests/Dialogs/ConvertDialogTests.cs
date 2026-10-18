using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Convert dialog target folder (docs/plans/12-ablage-in-freigabe-wurzel.md): the root of a share is a valid target folder.</summary>
public sealed class ConvertDialogTests : DialogTestBase
{
    private readonly string _base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-conv-" + Guid.NewGuid().ToString("N")));
    private readonly FileAccessPolicy _policy;

    public ConvertDialogTests()
    {
        Directory.CreateDirectory(Path.Combine(_base, "c"));
        Directory.CreateDirectory(Path.Combine(_base, "ro"));
        _policy = new FileAccessPolicy(
            Options.Create(new FileAccessOptions
            {
                Roots =
                [
                    new FileRootOptions { Name = "Comics", Path = Path.Combine(_base, "c") },
                    new FileRootOptions { Name = "Archiv", Path = Path.Combine(_base, "ro"), ReadOnly = true },
                ],
            }),
            NullLogger<FileAccessPolicy>.Instance);
        // The base registers a substitute policy (services are frozen after the first render): delegate to the real one.
        Policy.ResolveWritableDirectory(Arg.Any<FileLocation>()).Returns(call => _policy.ResolveWritableDirectory(call.Arg<FileLocation>()));
        Policy.Resolve(Arg.Any<FileLocation>(), Arg.Any<FileAccessKind>()).Returns(call => _policy.Resolve(call.Arg<FileLocation>(), call.Arg<FileAccessKind>()));
        Policy.ToDisplayPath(Arg.Any<string>()).Returns(call => _policy.ToDisplayPath(call.Arg<string>()));
    }

    private Task<ConvertDialogResult?> Open(int readOnlyCount = 1)
    {
        var task = RealLauncher.ShowConvertAsync(new ConvertDialogRequest(1, 0, readOnlyCount));
        WaitFor("pick-folder");
        return task;
    }

    private void Pick(string root, string relative)
    {
        Launcher.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(Task.FromResult<FolderPickerResult?>(new FolderPickerResult(new FileLocation(root, relative))));
        El("pick-folder").Click();
    }

    [Fact]
    public async Task TheRootOfAShareCanBeChosenAsTargetFolder()
    {
        var task = Open();

        Pick("Comics", "");

        WaitFor("target-folder");
        Assert.False(Has("folder-error"));
        Assert.Equal("Comics:/", El("target-folder").TextContent.Trim());
        El("convert-ok").Click();
        var result = await task;
        Assert.NotNull(result);
        Assert.Equal(Path.Combine(_base, "c"), result.Options.TargetDirectory);
    }

    [Fact]
    public void ASubFolderCanBeChosenAsTargetFolder()
    {
        _ = Open();

        Pick("Comics", "Converted");

        WaitFor("target-folder");
        Assert.False(Has("folder-error"));
    }

    [Fact]
    public void TheRootOfAReadOnlyShareIsRefused()
    {
        _ = Open();

        Pick("Archiv", "");

        WaitFor("folder-error");
        Assert.Contains("root is read-only", El("folder-error").TextContent, StringComparison.Ordinal);
        Assert.False(Has("target-folder"));
        Assert.True(El("convert-ok").HasAttribute("disabled"));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try
            {
                Directory.Delete(_base, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }
}
