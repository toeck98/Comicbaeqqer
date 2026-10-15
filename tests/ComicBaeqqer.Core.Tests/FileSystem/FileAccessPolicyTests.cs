#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these file system tests

using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

public sealed class FileAccessPolicyTests
{
    [Fact]
    public void NoRootsMeansNoAccess()
    {
        using var t = new TempRoot();
        var policy = t.PolicyWith(_ => { });
        Assert.False(policy.HasRoots);
        Assert.Empty(policy.Roots);
        Assert.False(policy.Check(t.Root, FileAccessKind.List).Allowed);
    }

    [Fact]
    public void RootValidationSkipsInvalidAndDuplicateRoots()
    {
        using var t = new TempRoot();
        var policy = t.PolicyWith(o => o.Roots =
        [
            new FileRootOptions { Name = "A", Path = t.Root + Path.DirectorySeparatorChar },
            new FileRootOptions { Name = "a", Path = t.Outside },
            new FileRootOptions { Name = "Rel", Path = "relative/dir" },
            new FileRootOptions { Name = "", Path = t.Outside },
            new FileRootOptions { Name = "Dots", Path = Path.Combine(t.Root, "..", "x") },
            new FileRootOptions { Name = "Missing", Path = Path.Combine(t.Base, "missing") },
        ]);

        Assert.Equal(["A", "Missing"], policy.Roots.Select(r => r.Name));
        Assert.Equal(t.Root, policy.Roots[0].FullPath);
        Assert.True(policy.Roots[0].Available);
        Assert.False(policy.Roots[1].Available);
        Assert.True(policy.HasRoots);
        Assert.False(policy.Check(Path.Combine(t.Base, "missing", "x.cbz"), FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void AllowsPathsInsideTheRootAndRootItself()
    {
        using var t = new TempRoot();
        var file = t.Touch("a/b.cbz");
        var result = t.Policy.Check(file, FileAccessKind.Read);
        Assert.True(result.Allowed);
        Assert.Equal(file, result.FullPath);
        Assert.Equal("Lib", result.Root!.Name);
        Assert.True(t.Policy.Check(t.Root, FileAccessKind.List).Allowed);
        Assert.True(t.Policy.Check(t.Root + Path.DirectorySeparatorChar, FileAccessKind.List).Allowed);
        Assert.Equal(file, t.Policy.EnsureAllowed(file, FileAccessKind.Write));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPathIsDenied(string path)
    {
        using var t = new TempRoot();
        Assert.False(t.Policy.Check(path, FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void NullCharacterIsDenied()
    {
        using var t = new TempRoot();
        Assert.False(t.Policy.Check(t.Root + Path.DirectorySeparatorChar + "a\0b", FileAccessKind.Read).Allowed);
    }

    [Theory]
    [InlineData("../outside/x.cbz")]
    [InlineData("a/../../outside/x.cbz")]
    [InlineData("a/../b.cbz")]
    [InlineData("a\\..\\b.cbz")]
    public void DotDotIsRejectedEvenWhenItStaysInside(string relative)
    {
        using var t = new TempRoot();
        var result = t.Policy.Check(t.Root + Path.DirectorySeparatorChar + relative.Replace('/', Path.DirectorySeparatorChar), FileAccessKind.Read);
        Assert.False(result.Allowed);
        Assert.Contains("'..'", result.DenialReason);
        Assert.Throws<FileAccessDeniedException>(() => t.Policy.EnsureAllowed(Path.Combine(t.Root, relative), FileAccessKind.Read));
    }

    [Fact]
    public void AbsolutePathsOutsideRootsAreDenied()
    {
        using var t = new TempRoot();
        var result = t.Policy.Check(Path.Combine(t.Outside, "x.cbz"), FileAccessKind.Read);
        Assert.False(result.Allowed);
        Assert.Contains("outside", result.DenialReason);
        Assert.Null(result.Root);
    }

    [Fact]
    public void SiblingWithSamePrefixIsNotInsideTheRoot()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.Root + "-evil");
        Assert.False(t.Policy.Check(Path.Combine(t.Root + "-evil", "x.cbz"), FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void RelativeInputIsNeverInsideTheRootUnlessCwdIs()
    {
        using var t = new TempRoot();
        Assert.False(t.Policy.Check("x.cbz", FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void CaseHandlingFollowsThePlatform()
    {
        using var t = new TempRoot();
        var upper = t.Root.ToUpperInvariant() + Path.DirectorySeparatorChar + "x.cbz";
        var allowed = t.Policy.Check(upper, FileAccessKind.Read).Allowed;
        Assert.Equal(OperatingSystem.IsWindows(), allowed);
    }

    [Fact]
    public void WindowsAlternateDataStreamsAreDenied()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        var file = t.Touch("a.cbz");
        Assert.False(t.Policy.Check(file + ":secret", FileAccessKind.Read).Allowed);
        Assert.False(t.Policy.Check(file + "::$DATA", FileAccessKind.Read).Allowed);
        Assert.False(t.Policy.Check(Path.Combine(t.Root, "dir:stream", "x"), FileAccessKind.Read).Allowed);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("lpt9.txt")]
    [InlineData("aux.cbz")]
    [InlineData("COM¹.cbz")]
    [InlineData("LPT²")]
    [InlineData("con .cbz")]
    public void WindowsDeviceNamesAreDenied(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        var result = t.Policy.Check(Path.Combine(t.Root, name), FileAccessKind.Create);
        Assert.False(result.Allowed);
        Assert.Contains("device", result.DenialReason);
        Assert.True(t.Policy.Check(Path.Combine(t.Root, "console.cbz"), FileAccessKind.Create).Allowed);
    }

    [Fact]
    public void WindowsDevicePrefixIsDenied()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        Assert.False(t.Policy.Check(@"\\?\" + t.Root + @"\x.cbz", FileAccessKind.Read).Allowed);
        Assert.False(t.Policy.Check(@"\\.\" + "C:\\x", FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void UncPathOutsideRootsIsDenied()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        Assert.False(t.Policy.Check(@"\\server\share\x.cbz", FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void UncRootIsSupported()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        var policy = t.PolicyWith(o => o.Roots = [new FileRootOptions { Name = "Share", Path = @"\\server\share\comics" }]);
        Assert.Equal(@"\\server\share\comics", policy.Roots[0].FullPath);
        Assert.False(policy.Roots[0].Available);
        Assert.Equal("Share:/a/b.cbz", policy.ToDisplayPath(@"\\server\share\comics\a\b.cbz"));
        Assert.False(policy.Check(@"\\server\share\other\x.cbz", FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void ReadOnlyRootDeniesAllModifications()
    {
        using var t = new TempRoot(readOnly: true);
        var file = t.Touch("a.cbz");
        Assert.True(t.Policy.Check(file, FileAccessKind.Read).Allowed);
        Assert.True(t.Policy.Check(t.Root, FileAccessKind.List).Allowed);
        foreach (var kind in new[] { FileAccessKind.Write, FileAccessKind.Create, FileAccessKind.Delete })
        {
            var result = t.Policy.Check(file, kind);
            Assert.False(result.Allowed);
            Assert.Contains("read-only", result.DenialReason);
        }

        Assert.NotNull(t.Policy.GetWriteBlockReason(file));
    }

    [Theory]
    [InlineData(FileAccessKind.Write)]
    [InlineData(FileAccessKind.Create)]
    [InlineData(FileAccessKind.Delete)]
    public void RootDirectoryItselfCannotBeModified(FileAccessKind kind)
    {
        using var t = new TempRoot();
        Assert.False(t.Policy.Check(t.Root, kind).Allowed);
    }

    [Fact]
    public void JunctionOrSymlinkPointingOutsideIsDenied()
    {
        using var t = new TempRoot();
        File.WriteAllText(Path.Combine(t.Outside, "secret.cbz"), "x");
        var link = t.P("escape");
        if (!TempRoot.TryCreateDirectoryLink(link, t.Outside))
        {
            Assert.Skip("cannot create directory links here");
        }

        var result = t.Policy.Check(Path.Combine(link, "secret.cbz"), FileAccessKind.Read);
        Assert.False(result.Allowed);
        Assert.Contains("outside roots", result.DenialReason);
        Assert.False(t.Policy.Check(link, FileAccessKind.List).Allowed);
    }

    [Fact]
    public void LinkPointingOutsideIsAllowedWhenConfigured()
    {
        using var t = new TempRoot(followSymlinks: true);
        var link = t.P("escape");
        if (!TempRoot.TryCreateDirectoryLink(link, t.Outside))
        {
            Assert.Skip("cannot create directory links here");
        }

        Assert.True(t.Policy.Check(Path.Combine(link, "x.cbz"), FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void LinkInsideTheRootIsAllowedAndFileLinkOutsideDenied()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.P("real"));
        t.Touch("real/x.cbz");
        var inside = t.P("alias");
        if (!TempRoot.TryCreateDirectoryLink(inside, t.P("real")))
        {
            Assert.Skip("cannot create directory links here");
        }

        Assert.True(t.Policy.Check(Path.Combine(inside, "x.cbz"), FileAccessKind.Read).Allowed);

        var outsideFile = Path.Combine(t.Outside, "o.cbz");
        File.WriteAllText(outsideFile, "x");
        var fileLink = t.P("o.cbz");
        if (TempRoot.TryCreateFileLink(fileLink, outsideFile))
        {
            Assert.False(t.Policy.Check(fileLink, FileAccessKind.Read).Allowed);
        }
    }

    [Fact]
    public void LinkIntoReadOnlyRootDeniesWrites()
    {
        using var t = new TempRoot();
        var ro = Path.Combine(t.Base, "ro");
        Directory.CreateDirectory(ro);
        var policy = t.PolicyWith(o => o.Roots =
        [
            new FileRootOptions { Name = "Lib", Path = t.Root },
            new FileRootOptions { Name = "Ro", Path = ro, ReadOnly = true },
        ]);
        var link = t.P("toro");
        if (!TempRoot.TryCreateDirectoryLink(link, ro))
        {
            Assert.Skip("cannot create directory links here");
        }

        Assert.True(policy.Check(Path.Combine(link, "x.cbz"), FileAccessKind.Read).Allowed);
        Assert.False(policy.Check(Path.Combine(link, "x.cbz"), FileAccessKind.Create).Allowed);
    }

    [Fact]
    public void FindRootPicksTheLongestMatch()
    {
        using var t = new TempRoot();
        var inner = t.P("inner");
        Directory.CreateDirectory(inner);
        var policy = t.PolicyWith(o => o.Roots =
        [
            new FileRootOptions { Name = "Outer", Path = t.Root },
            new FileRootOptions { Name = "Inner", Path = inner },
        ]);
        Assert.Equal("Inner", policy.FindRoot(Path.Combine(inner, "a.cbz"))!.Name);
        Assert.Equal("Outer", policy.FindRoot(t.P("b.cbz"))!.Name);
        Assert.Null(policy.FindRoot(t.Outside));
        Assert.Null(policy.FindRoot(""));
    }

    [Fact]
    public void ResolveLocationBuildsCanonicalPaths()
    {
        using var t = new TempRoot();
        var file = t.Touch("Marvel/X-Men/001.cbz");
        var result = t.Policy.Resolve(new FileLocation("lib", "Marvel/X-Men/001.cbz"), FileAccessKind.Read);
        Assert.True(result.Allowed);
        Assert.Equal(file, result.FullPath);
        Assert.True(t.Policy.Resolve(new FileLocation("Lib", ""), FileAccessKind.List).Allowed);
    }

    [Theory]
    [InlineData("Nope", "a")]
    [InlineData("Lib", "../outside")]
    [InlineData("Lib", "a/../b")]
    [InlineData("Lib", "a/./b")]
    [InlineData("Lib", "/etc/passwd")]
    [InlineData("Lib", "a//b")]
    [InlineData("Lib", "a/")]
    [InlineData("Lib", "a\0b")]
    public void ResolveLocationRejectsBadInput(string root, string relative)
    {
        using var t = new TempRoot();
        Assert.False(t.Policy.Resolve(new FileLocation(root, relative), FileAccessKind.Read).Allowed);
    }

    [Theory]
    [InlineData("C:/Windows")]
    [InlineData("a:stream")]
    [InlineData("a\\b")]
    public void ResolveLocationRejectsWindowsSpecials(string relative)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        Assert.False(t.Policy.Resolve(new FileLocation("Lib", relative), FileAccessKind.Read).Allowed);
    }

    [Fact]
    public void ResolveLocationHonoursReadOnlyRoot()
    {
        using var t = new TempRoot(readOnly: true);
        t.Touch("a.cbz");
        Assert.True(t.Policy.Resolve(new FileLocation("Lib", "a.cbz"), FileAccessKind.Read).Allowed);
        Assert.False(t.Policy.Resolve(new FileLocation("Lib", "a.cbz"), FileAccessKind.Write).Allowed);
    }

    [Fact]
    public void ToLocationRoundTrips()
    {
        using var t = new TempRoot();
        var file = t.Touch("A/B/c.cbz");
        var location = t.Policy.ToLocation(file)!;
        Assert.Equal(new FileLocation("Lib", "A/B/c.cbz"), location);
        Assert.Equal(file, t.Policy.Resolve(location, FileAccessKind.Read).FullPath);
        Assert.Equal(new FileLocation("Lib", ""), t.Policy.ToLocation(t.Root));
        Assert.Null(t.Policy.ToLocation(Path.Combine(t.Outside, "x")));
        Assert.Null(t.Policy.ToLocation(""));
    }

    [Fact]
    public void DisplayPathsNeverRevealServerPaths()
    {
        using var t = new TempRoot();
        var file = t.Touch("A/c.cbz");
        Assert.Equal("Lib:/A/c.cbz", t.Policy.ToDisplayPath(file));
        Assert.Equal("Lib:/", t.Policy.ToDisplayPath(t.Root));
        var outside = t.Policy.ToDisplayPath(Path.Combine(t.Outside, "secret.cbz"));
        Assert.DoesNotContain(t.Base, outside);
        Assert.EndsWith("secret.cbz", outside);
        Assert.Equal(file, t.Policy.FromDisplayPath("Lib:/A/c.cbz"));
        Assert.Equal(file, t.Policy.FromDisplayPath("lib:/A/c.cbz/"));
        Assert.Equal(t.Root, t.Policy.FromDisplayPath("Lib:/"));
        Assert.Null(t.Policy.FromDisplayPath("Other:/A"));
        Assert.Null(t.Policy.FromDisplayPath("Lib:/../outside"));
        Assert.Null(t.Policy.FromDisplayPath("garbage"));
        Assert.Null(t.Policy.FromDisplayPath(""));
    }

    [Theory]
    [InlineData("page.jpg", "page.jpg")]
    [InlineData("a/b/page.jpg", "a/b/page.jpg")]
    [InlineData("a\\b\\page.jpg", "a/b/page.jpg")]
    [InlineData("a//b/", "a/b")]
    [InlineData("a/b ../x", "a/b ../x")]
    public void ResolveBelowAcceptsSafeNames(string entry, string expectedRelative)
    {
        using var t = new TempRoot();
        var target = t.P("out");
        var expected = Path.Combine(target, expectedRelative.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(expected.TrimEnd(Path.DirectorySeparatorChar), t.Policy.ResolveBelow(target, entry, FileAccessKind.Create));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a/../b.txt")]
    [InlineData("./a.txt")]
    [InlineData("a/./b.txt")]
    [InlineData("/abs.txt")]
    [InlineData("\\abs.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("")]
    [InlineData("///")]
    [InlineData("a\0.txt")]
    public void ResolveBelowRejectsZipSlipNames(string entry)
    {
        using var t = new TempRoot();
        Assert.Throws<FileAccessDeniedException>(() => t.Policy.ResolveBelow(t.P("out"), entry, FileAccessKind.Create));
    }

    [Theory]
    [InlineData("C:\\evil.txt")]
    [InlineData("C:evil.txt")]
    [InlineData("a/b:stream")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("con")]
    [InlineData("a/NUL.txt")]
    public void ResolveBelowRejectsWindowsSpecials(string entry)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var t = new TempRoot();
        Assert.Throws<FileAccessDeniedException>(() => t.Policy.ResolveBelow(t.P("out"), entry, FileAccessKind.Create));
    }

    [Fact]
    public void ResolveBelowRejectsTargetOutsideRootsAndReadOnlyRoot()
    {
        using var t = new TempRoot();
        Assert.Throws<FileAccessDeniedException>(() => t.Policy.ResolveBelow(t.Outside, "a.txt", FileAccessKind.Create));
        using var ro = new TempRoot(readOnly: true);
        Assert.Throws<FileAccessDeniedException>(() => ro.Policy.ResolveBelow(ro.P("out"), "a.txt", FileAccessKind.Create));
        Assert.NotNull(ro.Policy.ResolveBelow(ro.P("out"), "a.txt", FileAccessKind.Read));
    }

    [Fact]
    public void ResolveBelowRejectsEscapeThroughLinkInsideTarget()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.P("out"));
        if (!TempRoot.TryCreateDirectoryLink(t.P("out/link"), t.Outside))
        {
            Assert.Skip("cannot create directory links here");
        }

        Assert.Throws<FileAccessDeniedException>(() => t.Policy.ResolveBelow(t.P("out"), "link/evil.txt", FileAccessKind.Create));
    }

    [Fact]
    public void WriteBlockReasonCoversExistenceAttributesAndPolicy()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz");
        Assert.Null(t.Policy.GetWriteBlockReason(file));
        Assert.Empty(Directory.GetFiles(t.Root, ".*"));
        Assert.Equal("file does not exist", t.Policy.GetWriteBlockReason(t.P("missing.cbz")));
        Assert.NotNull(t.Policy.GetWriteBlockReason(Path.Combine(t.Outside, "x.cbz")));

        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal("file is read-only", t.Policy.GetWriteBlockReason(file));
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public void ConstructorDoesNoIoAndNeverThrows()
    {
        var policy = new FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new FileAccessOptions { Roots = [new FileRootOptions { Name = "X", Path = Path.Combine(Path.GetTempPath(), "cbq-nonexistent-" + Guid.NewGuid().ToString("N")) }] }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FileAccessPolicy>.Instance);
        Assert.False(policy.HasRoots);
    }
}
