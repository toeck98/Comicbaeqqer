#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these file system tests

using System.Text;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

public sealed class SafeFileOperationsTests
{
    private static Func<Stream, CancellationToken, Task> Writer(string text) =>
        async (stream, ct) => await stream.WriteAsync(Encoding.UTF8.GetBytes(text), ct);

    private static SafeFileOperations Ops(TempRoot t) => new(t.Policy);

    private static string[] Leftovers(string dir) => Directory.GetFiles(dir, ".*.tmp");

    // ---- GetUniquePath (vectors) ----

    public static IEnumerable<object[]> UniqueVectors()
    {
        foreach (var file in new[] { "utils-unique-file.json", "archives-unique-file.json" })
        {
            using var doc = TestData.ReadJson(file);
            var index = 0;
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                var existing = v.GetProperty("existing").EnumerateArray().Select(e => e.GetString()!).ToArray();
                var input = (v.TryGetProperty("desired", out var d) ? d : v.GetProperty("input")).GetString()!;
                yield return [file, index++, string.Join("|", existing), input, v.GetProperty("expected").GetString()!];
            }
        }
    }

    private static void CreateExisting(string dir, string existingJoined)
    {
        foreach (var entry in existingJoined.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.EndsWith('/'))
            {
                Directory.CreateDirectory(Path.Combine(dir, entry.TrimEnd('/')));
            }
            else
            {
                File.WriteAllText(Path.Combine(dir, entry), "x");
            }
        }
    }

    [Theory]
    [MemberData(nameof(UniqueVectors))]
    public void GetUniquePathMatchesVectors(string file, int index, string existing, string desired, string expected)
    {
        _ = (file, index);
        using var t = new TempRoot();
        CreateExisting(t.Root, existing);
        Assert.Equal(Path.Combine(t.Root, expected), Ops(t).GetUniquePath(Path.Combine(t.Root, desired)));
    }

    [Theory]
    [MemberData(nameof(UniqueVectors))]
    public async Task CreateUniqueClaimsVectorNames(string file, int index, string existing, string desired, string expected)
    {
        _ = (file, index);
        using var t = new TempRoot();
        CreateExisting(t.Root, existing);
        var final = await Ops(t).CreateFileAtomicAsync(Path.Combine(t.Root, desired), Writer("new"), null, ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.Equal(Path.Combine(t.Root, expected), final);
        Assert.Equal("new", File.ReadAllText(final));
        Assert.Empty(Leftovers(t.Root));
    }

    [Fact]
    public void GetUniquePathEdgeCases()
    {
        using var t = new TempRoot();
        var ops = Ops(t);
        Assert.Equal("nothing-here.cbz", ops.GetUniquePath("nothing-here.cbz"));
        t.Touch(".hidden");
        Assert.Equal(Path.Combine(t.Root, ".hidden (1)"), ops.GetUniquePath(Path.Combine(t.Root, ".hidden")));
        t.Touch("trailing.");
        Assert.Equal(Path.Combine(t.Root, "trailing. (1)"), ops.GetUniquePath(Path.Combine(t.Root, "trailing.")));
        t.Touch("Ä ü.cbz");
        Assert.Equal(Path.Combine(t.Root, "Ä ü (1).cbz"), ops.GetUniquePath(Path.Combine(t.Root, "Ä ü.cbz")));
        Assert.Throws<ArgumentException>(() => ops.GetUniquePath(""));
    }

    // ---- Move ----

    [Fact]
    public async Task MoveRenamesFileAndCreatesTargetDirectories()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbr", "data");
        var result = await Ops(t).MoveAsync(src, t.P("new/sub/b.cbz"), ConflictPolicy.Fail, CancellationToken.None);
        Assert.Equal(t.P("new/sub/b.cbz"), result.FinalPath);
        Assert.False(result.Unchanged);
        Assert.False(result.CaseOnly);
        Assert.False(File.Exists(src));
        Assert.Equal("data", File.ReadAllText(result.FinalPath));
    }

    [Fact]
    public async Task MoveToSamePathIsUnchanged()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbz");
        var result = await Ops(t).MoveAsync(src, src, ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.True(result.Unchanged);
        Assert.Equal(src, result.FinalPath);
        Assert.True(File.Exists(src));
        Assert.Equal(new[] { "a.cbz" }, Directory.GetFiles(t.Root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CaseOnlyRenameWorksViaTwoStepMove()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        using var t = new TempRoot();
        var src = t.Touch("batman.cbz", "data");
        var result = await Ops(t).MoveAsync(src, t.P("Batman.cbz"), ConflictPolicy.Fail, CancellationToken.None);
        Assert.True(result.CaseOnly);
        Assert.False(result.Unchanged);
        Assert.Equal(["Batman.cbz"], Directory.GetFiles(t.Root).Select(Path.GetFileName));
        Assert.Equal("data", File.ReadAllText(t.P("Batman.cbz")));
    }

    [Fact]
    public async Task CaseOnlyRenameOfFolderArchive()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        using var t = new TempRoot();
        t.Touch("folder.cbz/page.jpg");
        var result = await Ops(t).MoveAsync(t.P("folder.cbz"), t.P("Folder.cbz"), ConflictPolicy.Fail, CancellationToken.None);
        Assert.True(result.CaseOnly);
        Assert.Equal(["Folder.cbz"], Directory.GetDirectories(t.Root).Select(Path.GetFileName));
        Assert.True(File.Exists(t.P("Folder.cbz/page.jpg")));
    }

    [Fact]
    public async Task MoveFailPolicyRefusesExistingTargetAndKeepsBoth()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbz", "A");
        t.Touch("b.cbz", "B");
        var ex = await Assert.ThrowsAsync<IOException>(() => Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.Fail, CancellationToken.None));
        Assert.Contains("b.cbz", ex.Message);
        Assert.Equal("A", File.ReadAllText(src));
        Assert.Equal("B", File.ReadAllText(t.P("b.cbz")));
    }

    [Fact]
    public async Task MoveCreateUniqueUsesOriginalStemCounter()
    {
        using var t = new TempRoot();
        t.Touch("b.cbz", "B");
        t.Touch("b (1).cbz", "B1");
        var src = t.Touch("a.cbz", "A");
        var result = await Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.Equal(t.P("b (2).cbz"), result.FinalPath);
        Assert.Equal("A", File.ReadAllText(result.FinalPath));
        Assert.Equal("B", File.ReadAllText(t.P("b.cbz")));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public async Task MoveCreateUniqueTreatsDirectoryAsTaken()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.P("b.cbz"));
        var src = t.Touch("a.cbz");
        var result = await Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.Equal(t.P("b (1).cbz"), result.FinalPath);
    }

    [Fact]
    public async Task MoveOverwriteReplacesTarget()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbz", "A");
        t.Touch("b.cbz", "B");
        var result = await Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.Overwrite, CancellationToken.None);
        Assert.Equal(t.P("b.cbz"), result.FinalPath);
        Assert.Equal("A", File.ReadAllText(t.P("b.cbz")));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public async Task MoveFolderArchive()
    {
        using var t = new TempRoot();
        t.Touch("f.cbz/001.jpg", "1");
        t.Touch("f.cbz/sub/002.jpg", "2");
        var result = await Ops(t).MoveAsync(t.P("f.cbz"), t.P("g/f2.cbz"), ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.Equal(t.P("g/f2.cbz"), result.FinalPath);
        Assert.Equal("2", File.ReadAllText(t.P("g/f2.cbz/sub/002.jpg")));
        Assert.False(Directory.Exists(t.P("f.cbz")));
    }

    [Fact]
    public async Task MoveOfMissingSourceThrowsNamingTheFile()
    {
        using var t = new TempRoot();
        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => Ops(t).MoveAsync(t.P("missing.cbz"), t.P("x.cbz"), ConflictPolicy.Fail, CancellationToken.None));
        Assert.Contains("missing.cbz", ex.Message);
    }

    [Fact]
    public async Task MoveIsPolicyChecked()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbz");
        var outside = Path.Combine(t.Outside, "a.cbz");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).MoveAsync(src, outside, ConflictPolicy.Fail, CancellationToken.None));
        File.WriteAllText(outside, "o");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).MoveAsync(outside, t.P("o.cbz"), ConflictPolicy.Fail, CancellationToken.None));
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).MoveAsync(src, t.P("../escape.cbz"), ConflictPolicy.Fail, CancellationToken.None));
        Assert.True(File.Exists(src));
        Assert.False(File.Exists(Path.Combine(t.Outside, "a.cbz.moved")));
        Assert.Equal("o", File.ReadAllText(outside));
    }

    [Fact]
    public async Task MoveInReadOnlyRootIsDenied()
    {
        using var t = new TempRoot(readOnly: true);
        var src = t.Touch("a.cbz");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.Fail, CancellationToken.None));
        Assert.True(File.Exists(src));
    }

    [Fact]
    public async Task MoveHonoursCancellation()
    {
        using var t = new TempRoot();
        var src = t.Touch("a.cbz");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ops(t).MoveAsync(src, t.P("b.cbz"), ConflictPolicy.Fail, new CancellationToken(true)));
        Assert.True(File.Exists(src));
    }

    /// <summary>Regression B-13/U-18: parallel moves to the same target never overwrite each other.</summary>
    [Fact]
    public async Task ParallelCreateUniqueMovesNeverLoseData()
    {
        using var t = new TempRoot();
        var ops = Ops(t);
        const int n = 24;
        var sources = Enumerable.Range(0, n).Select(i => t.Touch($"src/s{i}.cbz", "content-" + i)).ToArray();
        var results = await Task.WhenAll(sources.Select(s => ops.MoveAsync(s, t.P("same.cbz"), ConflictPolicy.CreateUnique, CancellationToken.None)));

        Assert.Equal(n, results.Select(r => r.FinalPath).Distinct(PathText.Comparer).Count());
        var contents = Directory.GetFiles(t.Root).Select(File.ReadAllText).OrderBy(x => x).ToArray();
        Assert.Equal(Enumerable.Range(0, n).Select(i => "content-" + i).OrderBy(x => x), contents);
    }

    /// <summary>Regression B-13/U-18: parallel atomic creates to the same name all get distinct files.</summary>
    [Fact]
    public async Task ParallelCreateFileAtomicNeverOverwrites()
    {
        using var t = new TempRoot();
        var ops = Ops(t);
        const int n = 24;
        var results = await Task.WhenAll(Enumerable.Range(0, n).Select(i =>
            ops.CreateFileAtomicAsync(t.P("export.cbz"), Writer("v" + i), null, ConflictPolicy.CreateUnique, CancellationToken.None)));
        Assert.Equal(n, results.Distinct(PathText.Comparer).Count());
        Assert.Equal(n, Directory.GetFiles(t.Root).Length);
        Assert.Equal(Enumerable.Range(0, n).Select(i => "v" + i).OrderBy(x => x), Directory.GetFiles(t.Root).Select(File.ReadAllText).OrderBy(x => x));
    }

    // ---- CreateFileAtomic ----

    [Fact]
    public async Task CreateFileAtomicWritesFlushesAndVerifiesTemp()
    {
        using var t = new TempRoot();
        string? verifiedPath = null;
        string? verifiedContent = null;
        var final = await Ops(t).CreateFileAtomicAsync(
            t.P("out/x.cbz"),
            Writer("hello"),
            (path, _) =>
            {
                verifiedPath = path;
                verifiedContent = File.ReadAllText(path);
                return Task.FromResult(true);
            },
            ConflictPolicy.Fail,
            CancellationToken.None);

        Assert.Equal(t.P("out/x.cbz"), final);
        Assert.Equal("hello", File.ReadAllText(final));
        Assert.Equal("hello", verifiedContent);
        Assert.NotEqual(final, verifiedPath);
        Assert.Equal(Path.GetDirectoryName(final), Path.GetDirectoryName(verifiedPath));
        Assert.StartsWith(".x.cbz.", Path.GetFileName(verifiedPath));
        Assert.EndsWith(".tmp", verifiedPath);
        Assert.Empty(Leftovers(t.P("out")));
    }

    [Fact]
    public async Task CreateFileAtomicFailedVerifyLeavesNothing()
    {
        using var t = new TempRoot();
        await Assert.ThrowsAsync<IOException>(() => Ops(t).CreateFileAtomicAsync(t.P("x.cbz"), Writer("bad"), (_, _) => Task.FromResult(false), ConflictPolicy.Fail, CancellationToken.None));
        Assert.Empty(Directory.GetFileSystemEntries(t.Root));
    }

    [Fact]
    public async Task CreateFileAtomicFailedVerifyKeepsExistingTarget()
    {
        using var t = new TempRoot();
        t.Touch("x.cbz", "orig");
        await Assert.ThrowsAsync<IOException>(() => Ops(t).CreateFileAtomicAsync(t.P("x.cbz"), Writer("bad"), (_, _) => Task.FromResult(false), ConflictPolicy.Overwrite, CancellationToken.None));
        Assert.Equal("orig", File.ReadAllText(t.P("x.cbz")));
        Assert.Empty(Leftovers(t.Root));
    }

    [Fact]
    public async Task CreateFileAtomicWriterExceptionCleansUp()
    {
        using var t = new TempRoot();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ops(t).CreateFileAtomicAsync(
            t.P("x.cbz"),
            async (s, ct) =>
            {
                await s.WriteAsync(new byte[] { 1, 2, 3 }, ct);
                throw new InvalidOperationException("disk full");
            },
            null,
            ConflictPolicy.Fail,
            CancellationToken.None));
        Assert.Empty(Directory.GetFileSystemEntries(t.Root));
    }

    [Fact]
    public async Task CreateFileAtomicCancellationCleansUp()
    {
        using var t = new TempRoot();
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ops(t).CreateFileAtomicAsync(
            t.P("x.cbz"),
            async (s, ct) =>
            {
                await s.WriteAsync(new byte[] { 1 }, ct);
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            },
            null,
            ConflictPolicy.Fail,
            cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(t.Root));
    }

    [Fact]
    public async Task CreateFileAtomicConflictPolicies()
    {
        using var t = new TempRoot();
        t.Touch("x.cbz", "orig");
        var ops = Ops(t);

        var ex = await Assert.ThrowsAsync<IOException>(() => ops.CreateFileAtomicAsync(t.P("x.cbz"), Writer("new"), null, ConflictPolicy.Fail, CancellationToken.None));
        Assert.Contains("x.cbz", ex.Message);
        Assert.Equal("orig", File.ReadAllText(t.P("x.cbz")));
        Assert.Empty(Leftovers(t.Root));

        var unique = await ops.CreateFileAtomicAsync(t.P("x.cbz"), Writer("new"), null, ConflictPolicy.CreateUnique, CancellationToken.None);
        Assert.Equal(t.P("x (1).cbz"), unique);
        Assert.Equal("orig", File.ReadAllText(t.P("x.cbz")));

        await ops.CreateFileAtomicAsync(t.P("x.cbz"), Writer("over"), null, ConflictPolicy.Overwrite, CancellationToken.None);
        Assert.Equal("over", File.ReadAllText(t.P("x.cbz")));
        Assert.Empty(Leftovers(t.Root));
    }

    [Fact]
    public async Task CreateFileAtomicIsPolicyChecked()
    {
        using var t = new TempRoot();
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).CreateFileAtomicAsync(Path.Combine(t.Outside, "x.cbz"), Writer("x"), null, ConflictPolicy.Fail, CancellationToken.None));
        using var ro = new TempRoot(readOnly: true);
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(ro).CreateFileAtomicAsync(ro.P("x.cbz"), Writer("x"), null, ConflictPolicy.Fail, CancellationToken.None));
        Assert.Empty(Directory.GetFileSystemEntries(ro.Root));
        Assert.Empty(Directory.GetFileSystemEntries(t.Outside));
    }

    // ---- ReplaceFileAtomic ----

    [Fact]
    public async Task ReplaceFileAtomicSwapsContentAndVerifiesFirst()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz", "old");
        string? seen = null;
        await Ops(t).ReplaceFileAtomicAsync(file, Writer("new"), (p, _) =>
        {
            seen = File.ReadAllText(p);
            Assert.Equal("old", File.ReadAllText(file));
            return Task.FromResult(true);
        }, preserveLastWriteTime: false, CancellationToken.None);
        Assert.Equal("new", seen);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Empty(Leftovers(t.Root));
    }

    /// <summary>Regression B-23/KI-REQ-02: failed write or verification must leave the original untouched.</summary>
    [Fact]
    public async Task ReplaceFileAtomicFailureKeepsOriginal()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz", "old");
        var ops = Ops(t);
        await Assert.ThrowsAsync<IOException>(() => ops.ReplaceFileAtomicAsync(file, Writer("new"), (_, _) => Task.FromResult(false), false, CancellationToken.None));
        Assert.Equal("old", File.ReadAllText(file));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ops.ReplaceFileAtomicAsync(file, (_, _) => throw new InvalidOperationException("boom"), null, false, CancellationToken.None));
        Assert.Equal("old", File.ReadAllText(file));
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ops.ReplaceFileAtomicAsync(file, Writer("new"), (_, _) =>
        {
            cts.Cancel();
            return Task.FromResult(true);
        }, false, cts.Token));
        Assert.Equal("old", File.ReadAllText(file));
        Assert.Empty(Leftovers(t.Root));
    }

    [Fact]
    public async Task ReplaceFileAtomicPreservesLastWriteTimeOnRequest()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz", "old");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);
        var ops = Ops(t);

        await ops.ReplaceFileAtomicAsync(file, Writer("new1"), null, preserveLastWriteTime: true, CancellationToken.None);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
        Assert.Equal("new1", File.ReadAllText(file));

        await ops.ReplaceFileAtomicAsync(file, Writer("new2"), null, preserveLastWriteTime: false, CancellationToken.None);
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public async Task ReplaceFileAtomicChecksExistenceAndPolicy()
    {
        using var t = new TempRoot();
        await Assert.ThrowsAsync<FileNotFoundException>(() => Ops(t).ReplaceFileAtomicAsync(t.P("missing.cbz"), Writer("x"), null, false, CancellationToken.None));
        var outside = Path.Combine(t.Outside, "o.cbz");
        File.WriteAllText(outside, "o");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).ReplaceFileAtomicAsync(outside, Writer("x"), null, false, CancellationToken.None));
        Assert.Equal("o", File.ReadAllText(outside));
        using var ro = new TempRoot(readOnly: true);
        var file = ro.Touch("a.cbz", "old");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(ro).ReplaceFileAtomicAsync(file, Writer("x"), null, false, CancellationToken.None));
        Assert.Equal("old", File.ReadAllText(file));
    }

    [Fact]
    public async Task ReplaceFileAtomicHandlesLargeContent()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz", "old");
        var payload = new byte[3_000_000];
        new Random(1).NextBytes(payload);
        await Ops(t).ReplaceFileAtomicAsync(file, async (s, ct) => await s.WriteAsync(payload, ct), (p, _) => Task.FromResult(new FileInfo(p).Length == payload.Length), false, CancellationToken.None);
        Assert.Equal(payload, File.ReadAllBytes(file));
    }

    // ---- Delete ----

    [Fact]
    public async Task DeleteRemovesFilesAndFolderArchives()
    {
        using var t = new TempRoot();
        var file = t.Touch("a.cbz");
        t.Touch("f.cbz/1.jpg");
        var ops = Ops(t);
        await ops.DeleteAsync(file, false, CancellationToken.None);
        Assert.False(File.Exists(file));
        await Assert.ThrowsAnyAsync<IOException>(() => ops.DeleteAsync(t.P("f.cbz"), false, CancellationToken.None));
        Assert.True(Directory.Exists(t.P("f.cbz")));
        await ops.DeleteAsync(t.P("f.cbz"), true, CancellationToken.None);
        Assert.False(Directory.Exists(t.P("f.cbz")));
        await ops.DeleteAsync(t.P("gone.cbz"), false, CancellationToken.None); // idempotent
    }

    [Fact]
    public async Task DeleteIsPolicyChecked()
    {
        using var t = new TempRoot();
        var outside = Path.Combine(t.Outside, "o.cbz");
        File.WriteAllText(outside, "o");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).DeleteAsync(outside, false, CancellationToken.None));
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(t).DeleteAsync(t.Root, true, CancellationToken.None));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(t.Root));
        using var ro = new TempRoot(readOnly: true);
        var file = ro.Touch("a.cbz");
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => Ops(ro).DeleteAsync(file, false, CancellationToken.None));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task DeletingALinkNeverTouchesItsTarget()
    {
        using var t = new TempRoot();
        t.Touch("real/keep.cbz");
        var link = t.P("alias");
        if (!TempRoot.TryCreateDirectoryLink(link, t.P("real")))
        {
            Assert.Skip("cannot create directory links here");
        }

        await Ops(t).DeleteAsync(link, true, CancellationToken.None);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(t.P("real/keep.cbz")));
    }
}
