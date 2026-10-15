using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>R3 review: rename safety (roots, device names, long names, hostile templates).</summary>
public sealed class RenamerSafetyTests
{
    private static readonly MetadataTemplateFormatter Formatter = new();

    private static GenericMetadata Md(string series = "Batman", string issue = "1") => new() { Series = series, Issue = issue, Year = 2007 };

    private static FileRenamer Renamer(TempRoot root) => new(Formatter, root.Policy);

    private static FileRenamerOptions Opt(string template, RenamePlatform p = RenamePlatform.Universal, bool move = false) =>
        new() { Template = template, Platform = p, Move = move };

    [Theory]
    [InlineData("CON", "CON_.cbz")]
    [InlineData("NUL ", "NUL_.cbz")]
    [InlineData("nul.", "nul_.cbz")]
    [InlineData("CON .x", "CON_.x_.cbz")]
    [InlineData("NUL.5", "NUL_.5_.cbz")]
    [InlineData("aux.txt", "aux_.txt_.cbz")]
    [InlineData("LPT1", "LPT1_.cbz")]
    [InlineData("COM10", "COM10.cbz")]
    [InlineData("CONSOLE", "CONSOLE.cbz")]
    public void WindowsDeviceNamesNeverSurviveInTheFinalFileName(string stem, string expected)
    {
        var renamer = new FileRenamer(Formatter, NSubstitute.Substitute.For<Core.FileSystem.IFileAccessPolicy>());
        var result = renamer.DetermineName(Md(), "x.cbz", ".cbz", Opt("{series}") with { Template = stem.Replace("{", "{{").Replace("}", "}}") });
        Assert.Equal(expected, result.RelativePath);
    }

    [Fact]
    public void DeviceNameInDirectoryComponentIsFixedToo()
    {
        var renamer = new FileRenamer(Formatter, NSubstitute.Substitute.For<Core.FileSystem.IFileAccessPolicy>());
        var result = renamer.DetermineName(Md(), "x.cbz", ".cbz", Opt("AUX/CON.x/{series}", move: true));
        Assert.Equal("AUX_/CON_.x_/Batman.cbz", result.RelativePath);
    }

    [Fact]
    public void LinuxPlatformKeepsDeviceNames()
    {
        var renamer = new FileRenamer(Formatter, NSubstitute.Substitute.For<Core.FileSystem.IFileAccessPolicy>());
        var result = renamer.DetermineName(Md(), "x.cbz", ".cbz", Opt("CON", RenamePlatform.Linux));
        Assert.Equal("CON.cbz", result.RelativePath);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("..\\..\\x")]
    [InlineData("/etc/x")]
    [InlineData("\\x")]
    [InlineData("C:\\x")]
    [InlineData("C:/x")]
    public void HostileTemplatesNeverResolveOutsideTheRoot(string template)
    {
        using var root = new TempRoot();
        var source = root.Touch("a/x.cbz");
        var renamer = Renamer(root);
        foreach (var move in new[] { false, true })
        {
            var name = renamer.DetermineName(Md(), "x.cbz", ".cbz", Opt(template, RenamePlatform.Auto, move));
            var target = renamer.ResolveTarget(source, name, null, move);
            if (target.Error is null)
            {
                var full = Path.GetFullPath(target.TargetPath!);
                Assert.StartsWith(Path.GetFullPath(root.Root), full, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void MetadataValuesWithTraversalAreContained()
    {
        using var root = new TempRoot();
        var source = root.Touch("a/x.cbz");
        var renamer = Renamer(root);
        foreach (var series in new[] { "../../evil", "..\\..\\evil", "a/../../b", "..", "." })
        {
            var name = renamer.DetermineName(Md(series), "x.cbz", ".cbz", Opt("{series}/{series}", RenamePlatform.Auto, true));
            var target = renamer.ResolveTarget(source, name, null, true);
            if (target.Error is null)
            {
                Assert.StartsWith(Path.GetFullPath(root.Root), Path.GetFullPath(target.TargetPath!), StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void AbsoluteRenameDirectoryOutsideTheRootsIsRejected()
    {
        using var root = new TempRoot();
        var source = root.Touch("a/x.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult("x.cbz", []), root.Outside, true);
        Assert.NotNull(t.Error);
        Assert.Null(t.TargetPath);
        var up = Renamer(root).ResolveTarget(source, new RenameNameResult("x.cbz", []), "../../..", true);
        Assert.True(up.Error is not null || Path.GetFullPath(up.TargetPath!).StartsWith(Path.GetFullPath(root.Root), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ResolveTargetRejectsDotSegmentsAndHiddenOnlyNames()
    {
        using var root = new TempRoot();
        var source = root.Touch("a/x.cbz");
        var renamer = Renamer(root);
        foreach (var bad in new[] { "../x.cbz", "./x.cbz", "a/./x.cbz", ".", "..", ".cbz", "   ", "a//..", "a/" })
        {
            var t = renamer.ResolveTarget(source, new RenameNameResult(bad, []), null, true);
            Assert.NotNull(t.Error);
        }
    }

    [Fact]
    public void VeryLongSeriesIsTruncatedToTheComponentBudget()
    {
        using var root = new TempRoot();
        var source = root.Touch("a/x.cbz");
        var renamer = Renamer(root);
        foreach (var platform in new[] { RenamePlatform.Windows, RenamePlatform.Linux, RenamePlatform.Universal })
        {
            var name = renamer.DetermineName(Md(new string('ä', 5000)), "x.cbz", ".cbz", Opt("{series} #{issue}", platform));
            var t = renamer.ResolveTarget(source, name, null, false);
            Assert.Null(t.Error);
            Assert.EndsWith(".cbz", t.TargetPath);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(t.TargetPath!)) <= 255 || platform == RenamePlatform.Windows);
            Assert.True(Path.GetFileName(t.TargetPath!).Length <= 255);
        }
    }

    [Fact]
    public void TrailingDotsAndSpacesAreStrippedOnStrictPlatforms()
    {
        var renamer = new FileRenamer(Formatter, NSubstitute.Substitute.For<Core.FileSystem.IFileAccessPolicy>());
        var result = renamer.DetermineName(Md("Batman. . "), "x.cbz", ".cbz", Opt("{series}"));
        Assert.Equal("Batman.cbz", result.RelativePath);
    }

    [Fact]
    public void TargetEqualToAnotherExistingFileIsAConflictNotAnOverwrite()
    {
        using var root = new TempRoot();
        var source = root.Touch("a/one.cbz");
        root.Touch("a/ONE2.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult("one2.cbz", []), null, false);
        Assert.True(t.Conflict);
        Assert.False(t.CaseOnly);
    }
}
