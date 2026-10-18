using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

/// <summary>
/// <see cref="IFileAccessPolicy.CheckWritableDirectory"/> / <see cref="IFileAccessPolicy.ResolveWritableDirectory"/>
/// (docs/plans/12-ablage-in-freigabe-wurzel.md 12.2): the root of a share is a valid target directory, the root itself stays protected.
/// </summary>
public sealed class WritableDirectoryCheckTests
{
    [Fact]
    public void TheRootIsAWritableTargetDirectory()
    {
        using var t = new TempRoot();
        var result = t.Policy.CheckWritableDirectory(t.Root);
        Assert.True(result.Allowed, result.DenialReason);
        Assert.Equal(t.Root, result.FullPath);
        Assert.Equal("Lib", result.Root!.Name);

        var resolved = t.Policy.ResolveWritableDirectory(new FileLocation("Lib", ""));
        Assert.True(resolved.Allowed, resolved.DenialReason);
        Assert.Equal(t.Root, resolved.FullPath);
    }

    [Fact]
    public void TheRootWithATrailingSeparatorIsAllowed()
    {
        using var t = new TempRoot();
        Assert.True(t.Policy.CheckWritableDirectory(t.Root + Path.DirectorySeparatorChar).Allowed);
    }

    [Fact]
    public void SubFoldersAreAllowedWhetherOrNotTheyExist()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.P("Marvel"));
        Assert.True(t.Policy.CheckWritableDirectory(t.P("Marvel")).Allowed);
        Assert.True(t.Policy.CheckWritableDirectory(t.P("Missing/Deeper")).Allowed);
        Assert.True(t.Policy.ResolveWritableDirectory(new FileLocation("Lib", "Marvel")).Allowed);
        Assert.True(t.Policy.ResolveWritableDirectory(new FileLocation("lib", "Missing/Deeper")).Allowed);
    }

    [Fact]
    public void TheRootOfAReadOnlyShareIsDenied()
    {
        using var t = new TempRoot(readOnly: true);
        var result = t.Policy.CheckWritableDirectory(t.Root);
        Assert.False(result.Allowed);
        Assert.Equal("root is read-only", result.DenialReason);
        Assert.False(t.Policy.CheckWritableDirectory(t.P("sub")).Allowed);
        Assert.Equal("root is read-only", t.Policy.ResolveWritableDirectory(new FileLocation("Lib", "")).DenialReason);
    }

    [Fact]
    public void OutsideTheSharesDotDotAndUnknownRootsAreDenied()
    {
        using var t = new TempRoot();
        Assert.Contains("outside configured roots", t.Policy.CheckWritableDirectory(t.Outside).DenialReason);
        Assert.Contains("outside configured roots", t.Policy.CheckWritableDirectory(t.Base).DenialReason);
        Assert.Equal("'..' not allowed", t.Policy.CheckWritableDirectory(Path.Combine(t.Root, "a", "..", "b")).DenialReason);
        Assert.Equal("'..' not allowed", t.Policy.CheckWritableDirectory(Path.Combine(t.Root, "..")).DenialReason);
        Assert.False(t.Policy.CheckWritableDirectory("").Allowed);
        Assert.False(t.Policy.CheckWritableDirectory("a\0b").Allowed);
        Assert.False(t.Policy.ResolveWritableDirectory(new FileLocation("Lib", "a/../b")).Allowed);
        Assert.False(t.Policy.ResolveWritableDirectory(new FileLocation("Nope", "")).Allowed);
    }

    [Fact]
    public void DevicePathsAreDeniedOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows-only path forms");
        }

        using var t = new TempRoot();
        Assert.False(t.Policy.CheckWritableDirectory(@"\\?\" + t.Root).Allowed);
        Assert.False(t.Policy.CheckWritableDirectory(t.P("CON")).Allowed);
        Assert.False(t.Policy.CheckWritableDirectory(t.Root + ":stream").Allowed);
    }

    [Fact]
    public void ASymlinkPointingOutsideIsDenied()
    {
        using var t = new TempRoot();
        var link = t.P("escape");
        if (!TempRoot.TryCreateDirectoryLink(link, t.Outside))
        {
            Assert.Skip("cannot create directory links here");
        }

        var result = t.Policy.CheckWritableDirectory(link);
        Assert.False(result.Allowed);
        Assert.Contains("outside roots", result.DenialReason);
        Assert.False(t.Policy.CheckWritableDirectory(Path.Combine(link, "sub")).Allowed);
    }

    [Fact]
    public void ASymlinkIntoAReadOnlyShareIsDenied()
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

        Assert.True(policy.Check(link, FileAccessKind.List).Allowed);
        Assert.False(policy.CheckWritableDirectory(link).Allowed);
    }

    [Fact]
    public void AnUnavailableShareIsDenied()
    {
        using var t = new TempRoot();
        var missing = Path.Combine(t.Base, "missing");
        var policy = t.PolicyWith(o => o.Roots = [new FileRootOptions { Name = "Gone", Path = missing }]);
        Assert.Equal("root is not available", policy.CheckWritableDirectory(missing).DenialReason);
    }

    [Theory]
    [InlineData(FileAccessKind.Write)]
    [InlineData(FileAccessKind.Create)]
    [InlineData(FileAccessKind.Delete)]
    public void TheRootItselfStaysProtectedForModifications(FileAccessKind kind)
    {
        // Regression (plan 12 12.1): the new check must not weaken the protection of the root directory itself.
        using var t = new TempRoot();
        Assert.True(t.Policy.CheckWritableDirectory(t.Root).Allowed);
        var result = t.Policy.Check(t.Root, kind);
        Assert.False(result.Allowed);
        Assert.Equal("the root directory itself cannot be modified", result.DenialReason);
        Assert.False(t.Policy.Resolve(new FileLocation("Lib", ""), kind).Allowed);
        Assert.Throws<FileAccessDeniedException>(() => t.Policy.EnsureAllowed(t.Root, kind));
    }

    [Fact]
    public void EntriesDirectlyInTheRootMayBeCreatedChangedAndDeleted()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz");
        Assert.True(t.Policy.Check(file, FileAccessKind.Write).Allowed);
        Assert.True(t.Policy.Check(file, FileAccessKind.Delete).Allowed);
        Assert.True(t.Policy.Check(t.P("new.cbz"), FileAccessKind.Create).Allowed);
        Assert.Equal(t.P("Series/new.cbz"), t.Policy.ResolveBelow(t.Root, "Series/new.cbz", FileAccessKind.Create));
    }
}
