#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Folders;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Tests.Library;
using ComicBaeqqer.Tagging.Volumes;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Tests.Folders;

/// <summary>The filing rig (shares Down and Lib) plus the folder operation service.</summary>
internal sealed class FolderRig : IDisposable
{
    public FolderRig(IFilingIo? io = null, bool readOnlyLibrary = false)
    {
        Filing = new FilingRig(io, readOnlyLibrary);
        var store = NSubstitute.Substitute.For<ISettingsStore>();
        NSubstitute.SubstituteExtensions.Returns(store.Current, _ => Filing.Settings);
        Service = new FolderOperationService(Filing.Policy, Filing.Ops, Filing.Locks, Filing.Events, io, Filing.Log, store);
    }

    public FilingRig Filing { get; }

    public FolderOperationService Service { get; }

    public string Down => Filing.Down;

    public string Lib => Filing.Lib;

    public static FileLocation Down_(string relative) => new("Down", relative);

    public static FileLocation Lib_(string relative) => new("Lib", relative);

    public string Folder(string relative, params string[] files)
    {
        var path = Path.Combine(Down, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(path);
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(path, file), "content of " + file);
        }

        return path;
    }

    public async Task<IReadOnlyList<ChangeLogEntry>> EntriesAsync(params ChangeAction[] actions) =>
        await Filing.Log!.QueryAsync(new ChangeLogQuery { Actions = actions, OldestFirst = true }, CancellationToken.None);

    public void Dispose() => Filing.Dispose();
}

/// <summary>Reports that two paths are on different volumes so that the copy route is taken (the copy itself is real).</summary>
internal sealed class ForcedCopyIo(Func<string, bool>? failCopy = null) : IFilingIo
{
    private readonly FilingIo _inner = new();

    public int Copies { get; private set; }

    public bool IsSameVolume(string source, string destination) => false;

    public Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if (failCopy?.Invoke(source) == true)
        {
            throw new IOException("disk full");
        }

        Copies++;
        return _inner.CopyFileAsync(source, destination, cancellationToken);
    }
}

// Plan 15 (package F1, 15.6): rename, move and create folders; undo.
public sealed class FolderOperationServiceTests
{
    // ------------------------------------------------------------------------------------------------------- rename

    [Fact]
    public async Task Rename_MovesTheFolderPublishesOneEventAndLogsIt()
    {
        using var rig = new FolderRig();
        var old = rig.Folder("Batman", "a.cbz");
        Directory.CreateDirectory(Path.Combine(old, "sub"));
        File.WriteAllText(Path.Combine(old, "sub", "b.cbz"), "b");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("Batman"), "Batman (2016)", CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(FolderRig.Down_("Batman (2016)"), result.NewLocation);
        var target = Path.Combine(rig.Down, "Batman (2016)");
        Assert.False(Directory.Exists(old));
        Assert.True(File.Exists(Path.Combine(target, "a.cbz")));
        Assert.True(File.Exists(Path.Combine(target, "sub", "b.cbz")));
        var moved = Assert.Single(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        Assert.Equal(old, moved.Path);
        Assert.Equal(target, moved.NewPath);
        var entry = Assert.Single(await rig.EntriesAsync(ChangeAction.RenameFolder));
        Assert.Equal(ChangeState.Done, entry.State);
        Assert.Equal(entry.Id, result.ChangeEntryId);
    }

    [Fact]
    public async Task Rename_TrimsTheName()
    {
        using var rig = new FolderRig();
        rig.Folder("a");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "  b  ", CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "b")));
    }

    [Fact]
    public async Task Rename_ShareRootIsNeverTouched()
    {
        using var rig = new FolderRig();

        var result = await rig.Service.RenameAsync(FolderRig.Down_(""), "x", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Blocked, result.Status);
        Assert.Equal("root", result.Code);
        Assert.True(Directory.Exists(rig.Down));
        Assert.DoesNotContain(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
    }

    [Theory]
    [InlineData("Comics")]
    [InlineData("Manga")]
    public async Task Rename_ConfiguredLibraryTargetFolderIsRefused(string name)
    {
        using var rig = new FolderRig();
        Directory.CreateDirectory(Path.Combine(rig.Lib, name));

        var result = await rig.Service.RenameAsync(FolderRig.Lib_(name), "Other", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Blocked, result.Status);
        Assert.Equal("role-folder", result.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Lib, name)));
    }

    [Fact]
    public async Task Rename_ConfiguredDownloadFolderIsRefused()
    {
        using var rig = new FolderRig();
        rig.Folder("Loads");
        rig.Filing.Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "Loads" }];

        var result = await rig.Service.RenameAsync(FolderRig.Down_("Loads"), "Other", CancellationToken.None);

        Assert.Equal("role-folder", result.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "Loads")));
    }

    [Fact]
    public async Task Move_FolderThatContainsAConfiguredFolderIsRefused()
    {
        using var rig = new FolderRig();
        rig.Folder("Group/Loads");
        rig.Filing.Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "Group/Loads" }];

        var result = await rig.Service.RenameAsync(FolderRig.Down_("Group"), "Other", CancellationToken.None);

        Assert.Equal("contains-role-folder", result.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "Group", "Loads")));
    }

    [Fact]
    public async Task Rename_OnAReadOnlyShareIsRefused()
    {
        using var rig = new FolderRig(readOnlyLibrary: true);
        Directory.CreateDirectory(Path.Combine(rig.Lib, "Other"));

        var result = await rig.Service.RenameAsync(FolderRig.Lib_("Other"), "x", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Blocked, result.Status);
        Assert.Equal("read-only", result.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Lib, "Other")));
    }

    [Fact]
    public async Task Rename_ExistingTargetAbortsWithoutMerging()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");
        rig.Folder("b", "two.cbz");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.TargetExists, result.Status);
        Assert.Equal("target-exists", result.Code);
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "one.cbz")));
        Assert.False(File.Exists(Path.Combine(rig.Down, "b", "one.cbz")));
        Assert.DoesNotContain(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        Assert.Empty(await rig.EntriesAsync(ChangeAction.RenameFolder));
    }

    [Fact]
    public async Task Rename_ExistingFileAsTargetAlsoAborts()
    {
        using var rig = new FolderRig();
        rig.Folder("a");
        File.WriteAllText(Path.Combine(rig.Down, "b"), "file");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);

        Assert.Equal("target-exists", result.Code);
    }

    [Fact]
    public async Task Rename_OnlyTheCaseChangesWorks()
    {
        using var rig = new FolderRig();
        rig.Folder("series", "a.cbz");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("series"), "Series", CancellationToken.None);

        Assert.True(result.Success, result.Message);
        var names = Directory.GetDirectories(rig.Down).Select(Path.GetFileName).ToList();
        Assert.Equal(["Series"], names);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Series", "a.cbz")));
        Assert.Equal(FolderRig.Down_("Series"), result.NewLocation);
    }

    [Fact]
    public async Task Rename_SameNameIsUnchanged()
    {
        using var rig = new FolderRig();
        rig.Folder("a");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "a", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Unchanged, result.Status);
        Assert.DoesNotContain(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("a|b")]
    public async Task Rename_InvalidNamesAreRefused(string name)
    {
        using var rig = new FolderRig();
        rig.Folder("a");

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), name, CancellationToken.None);

        Assert.Equal(FolderOperationStatus.InvalidName, result.Status);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "a")));
    }

    [Fact]
    public async Task Rename_ReservedNamesAreRefusedOnWindows()
    {
        using var rig = new FolderRig();
        rig.Folder("a");

        Assert.Equal(OperatingSystem.IsWindows() ? "invalid-name" : null, rig.Service.ValidateName("CON"));
        Assert.Equal(OperatingSystem.IsWindows() ? "invalid-name" : null, rig.Service.ValidateName("name."));
        Assert.Null(rig.Service.ValidateName("Batman #1 (2016)"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Rename_FolderThatDoesNotExistIsReported()
    {
        using var rig = new FolderRig();

        var result = await rig.Service.RenameAsync(FolderRig.Down_("ghost"), "x", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task Rename_AFileInUseByARunningJobStopsEverythingNothingIsMoved()
    {
        using var rig = new FolderRig();
        var folder = rig.Folder("a", "one.cbz", "two.cbz");
        await using var held = await rig.Filing.Locks.AcquireAsync(Path.Combine(folder, "two.cbz"), CancellationToken.None);

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Locked, result.Status);
        Assert.Equal("locked", result.Code);
        Assert.True(Directory.Exists(folder));
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "b")));
        Assert.DoesNotContain(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        // the locks the operation took for the other files are released again
        Assert.False(rig.Filing.Locks.IsLocked(Path.Combine(folder, "one.cbz")));
    }

    [Fact]
    public async Task Rename_ReleasesAllLocksAfterwards()
    {
        using var rig = new FolderRig();
        var folder = rig.Folder("a", "one.cbz");

        await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);

        Assert.False(rig.Filing.Locks.IsLocked(Path.Combine(folder, "one.cbz")));
    }

    // --------------------------------------------------------------------------------------------------------- move

    [Fact]
    public async Task Move_WithinAShareMovesTheWholeFolder()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");
        rig.Folder("target");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Down_("target"), null, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.False(result.Copied);
        Assert.Equal(FolderRig.Down_("target/a"), result.NewLocation);
        Assert.True(File.Exists(Path.Combine(rig.Down, "target", "a", "one.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "a")));
        Assert.Single(await rig.EntriesAsync(ChangeAction.MoveFolder));
    }

    [Fact]
    public async Task Move_AcrossSharesOnOneVolumeIsARename()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), null, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(FolderRig.Lib_("a"), result.NewLocation);
        Assert.True(File.Exists(Path.Combine(rig.Lib, "a", "one.cbz")));
        var moved = Assert.Single(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        Assert.Equal(Path.Combine(rig.Down, "a"), moved.Path);
        Assert.Equal(Path.Combine(rig.Lib, "a"), moved.NewPath);
    }

    [Fact]
    public async Task Move_ToAReadOnlyShareIsRefused()
    {
        using var rig = new FolderRig(readOnlyLibrary: true);
        rig.Folder("a", "one.cbz");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), null, CancellationToken.None);

        Assert.Equal("read-only", result.Code);
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "one.cbz")));
    }

    [Fact]
    public async Task Move_ExistingTargetAbortsWithoutMerging()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");
        rig.Folder("target/a", "other.cbz");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Down_("target"), null, CancellationToken.None);

        Assert.Equal(FolderOperationStatus.TargetExists, result.Status);
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "one.cbz")));
        Assert.False(File.Exists(Path.Combine(rig.Down, "target", "a", "one.cbz")));
    }

    [Fact]
    public async Task Move_IntoItselfOrASubFolderIsRefused()
    {
        using var rig = new FolderRig();
        rig.Folder("a/sub");

        var inside = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Down_("a/sub"), null, CancellationToken.None);
        var self = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Down_("a"), null, CancellationToken.None);

        Assert.Equal("target-inside-source", inside.Code);
        Assert.Equal("target-inside-source", self.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "a", "sub")));
    }

    [Fact]
    public async Task Move_ToTheSameParentIsUnchanged()
    {
        using var rig = new FolderRig();
        rig.Folder("p/a");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("p/a"), FolderRig.Down_("p"), null, CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Unchanged, result.Status);
    }

    [Fact]
    public async Task Move_ShareRootAndRoleFoldersAreRefused()
    {
        using var rig = new FolderRig();
        rig.Folder("t");
        Directory.CreateDirectory(Path.Combine(rig.Lib, "Comics"));

        var root = await rig.Service.MoveAsync(FolderRig.Down_(""), FolderRig.Lib_(""), null, CancellationToken.None);
        var role = await rig.Service.MoveAsync(FolderRig.Lib_("Comics"), FolderRig.Down_("t"), null, CancellationToken.None);

        Assert.Equal("root", root.Code);
        Assert.Equal("role-folder", role.Code);
        Assert.True(Directory.Exists(Path.Combine(rig.Lib, "Comics")));
    }

    [Fact]
    public async Task Move_AFileInUseStopsTheMove()
    {
        using var rig = new FolderRig();
        var a = rig.Folder("a", "one.cbz");
        rig.Folder("t");
        await using var held = await rig.Filing.Locks.AcquireAsync(Path.Combine(a, "one.cbz"), CancellationToken.None);

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Down_("t"), null, CancellationToken.None);

        Assert.Equal("locked", result.Code);
        Assert.True(File.Exists(Path.Combine(a, "one.cbz")));
    }

    // ------------------------------------------------------------------------------------------------ copy route

    [Fact]
    public async Task Move_CopyRouteCopiesVerifiesAndRemovesTheSourceWithProgress()
    {
        var io = new ForcedCopyIo();
        using var rig = new FolderRig(io);
        var a = rig.Folder("a", "one.cbz", "two.cbz");
        Directory.CreateDirectory(Path.Combine(a, "sub", "empty"));
        File.WriteAllText(Path.Combine(a, "sub", "three.cbz"), "three");
        var reports = new List<BatchProgress>();

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), new SyncProgress(reports), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(result.Copied);
        Assert.Equal(3, result.FileCount);
        Assert.Equal(3, io.Copies);
        Assert.False(Directory.Exists(a));
        var target = Path.Combine(rig.Lib, "a");
        Assert.Equal("content of one.cbz", File.ReadAllText(Path.Combine(target, "one.cbz")));
        Assert.Equal("three", File.ReadAllText(Path.Combine(target, "sub", "three.cbz")));
        Assert.True(Directory.Exists(Path.Combine(target, "sub", "empty")));
        Assert.Empty(Directory.EnumerateFiles(rig.Lib, "*.tmp", SearchOption.AllDirectories));
        Assert.Equal(3, reports.Count(r => r.Completed is not null));
        Assert.All(reports, r => Assert.Equal(3, r.Total));
        var moved = Assert.Single(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        Assert.Equal(target, moved.NewPath);
    }

    [Fact]
    public async Task Move_CopyRouteFailureRemovesTheCopyAndKeepsTheSource()
    {
        var io = new ForcedCopyIo(source => source.EndsWith("two.cbz", StringComparison.Ordinal));
        using var rig = new FolderRig(io);
        var a = rig.Folder("a", "one.cbz", "two.cbz");

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), null, CancellationToken.None);

        Assert.Equal(FolderOperationStatus.Failed, result.Status);
        Assert.True(File.Exists(Path.Combine(a, "one.cbz")));
        Assert.True(File.Exists(Path.Combine(a, "two.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Lib, "a")));
        Assert.DoesNotContain(rig.Filing.Seen, e => e.Kind == FileEventKind.Moved);
        Assert.Empty(await rig.EntriesAsync(ChangeAction.MoveFolder, ChangeAction.RenameFolder).ContinueWith(t => t.Result.Where(e => e.State == ChangeState.Done).ToList()));
    }

    [Fact]
    public async Task Move_CopyRouteCancelRemovesThePartialCopy()
    {
        var io = new ForcedCopyIo();
        using var rig = new FolderRig(io);
        var a = rig.Folder("a", "one.cbz", "two.cbz", "three.cbz");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(null) { OnReport = r => { if (r.Completed is not null && r.Index == 1) { cts.Cancel(); } } };

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), progress, cts.Token);

        Assert.Equal(FolderOperationStatus.Cancelled, result.Status);
        Assert.True(File.Exists(Path.Combine(a, "three.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Lib, "a")));
    }

    [Fact]
    public async Task Move_CopyRouteRefusesAFolderWithLinks()
    {
        var io = new ForcedCopyIo();
        using var rig = new FolderRig(io);
        var a = rig.Folder("a", "one.cbz");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(a, "link"), rig.Folder("elsewhere"));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // creating links needs a privilege here
        }

        var result = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), null, CancellationToken.None);

        Assert.Equal("contains-links", result.Code);
        Assert.True(File.Exists(Path.Combine(a, "one.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Lib, "a")));
    }

    [Fact]
    public async Task RequiresCopy_FollowsTheVolumeCheck()
    {
        using var same = new FolderRig();
        using var different = new FolderRig(new ForcedCopyIo());
        same.Folder("a");
        different.Folder("a");

        Assert.False(same.Service.RequiresCopy(FolderRig.Down_("a"), FolderRig.Lib_("")));
        Assert.True(different.Service.RequiresCopy(FolderRig.Down_("a"), FolderRig.Lib_("")));
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------------- create

    [Fact]
    public async Task Create_MakesTheFolderAndPublishesAnEvent()
    {
        using var rig = new FolderRig();
        rig.Folder("p");

        var result = await rig.Service.CreateAsync(FolderRig.Down_("p"), " New ", CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "p", "New")));
        Assert.Equal(FolderRig.Down_("p/New"), result.NewLocation);
        Assert.Contains(rig.Filing.Seen, e => e.Kind == FileEventKind.Created && e.Path == Path.Combine(rig.Down, "p", "New"));
    }

    [Fact]
    public async Task Create_ExistingNameInvalidNameAndReadOnlyShareAreRefused()
    {
        using var rig = new FolderRig(readOnlyLibrary: true);
        rig.Folder("p/New");

        Assert.Equal("target-exists", (await rig.Service.CreateAsync(FolderRig.Down_("p"), "New", CancellationToken.None)).Code);
        Assert.Equal("invalid-name", (await rig.Service.CreateAsync(FolderRig.Down_("p"), "a/b", CancellationToken.None)).Code);
        Assert.Equal("read-only", (await rig.Service.CreateAsync(FolderRig.Lib_(""), "x", CancellationToken.None)).Code);
        Assert.False(Directory.Exists(Path.Combine(rig.Lib, "x")));
    }

    // --------------------------------------------------------------------------------------------------------- undo

    [Fact]
    public async Task Undo_MovesTheRenamedFolderBackAndMarksTheEntryReverted()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");
        var renamed = await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);

        var undo = await rig.Service.UndoAsync(renamed.ChangeEntryId!.Value, null, CancellationToken.None);

        Assert.True(undo.Success, undo.Message);
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "one.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "b")));
        var entry = await rig.Filing.Log!.GetAsync(renamed.ChangeEntryId.Value, CancellationToken.None);
        Assert.NotNull(entry!.RevertedUtc);
        Assert.Single(await rig.EntriesAsync(ChangeAction.Restore));
        var again = await rig.Service.UndoAsync(renamed.ChangeEntryId.Value, null, CancellationToken.None);
        Assert.Equal("already-reverted", again.Code);
    }

    [Fact]
    public async Task Undo_OfACopyRouteMoveGoesBackTheSameWay()
    {
        var io = new ForcedCopyIo();
        using var rig = new FolderRig(io);
        rig.Folder("a", "one.cbz");
        var moved = await rig.Service.MoveAsync(FolderRig.Down_("a"), FolderRig.Lib_(""), null, CancellationToken.None);
        Assert.True(moved.Copied);

        var undo = await rig.Service.UndoAsync(moved.ChangeEntryId!.Value, null, CancellationToken.None);

        Assert.True(undo.Success, undo.Message);
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "one.cbz")));
        Assert.False(Directory.Exists(Path.Combine(rig.Lib, "a")));
    }

    [Fact]
    public async Task Undo_NeverOverwritesAnOccupiedOldName()
    {
        using var rig = new FolderRig();
        rig.Folder("a", "one.cbz");
        var renamed = await rig.Service.RenameAsync(FolderRig.Down_("a"), "b", CancellationToken.None);
        rig.Folder("a", "new.cbz");

        var undo = await rig.Service.UndoAsync(renamed.ChangeEntryId!.Value, null, CancellationToken.None);

        Assert.Equal("target-exists", undo.Code);
        Assert.True(File.Exists(Path.Combine(rig.Down, "b", "one.cbz")));
        Assert.True(File.Exists(Path.Combine(rig.Down, "a", "new.cbz")));
        var entry = await rig.Filing.Log!.GetAsync(renamed.ChangeEntryId.Value, CancellationToken.None);
        Assert.Null(entry!.RevertedUtc);
    }

    [Fact]
    public async Task Undo_OfAnUnknownOrOtherEntryIsRefused()
    {
        using var rig = new FolderRig();

        var result = await rig.Service.UndoAsync(9999, null, CancellationToken.None);

        Assert.Equal("not-undoable", result.Code);
    }

    // -------------------------------------------------------------------------------------- remembered folder settings

    [Fact]
    public async Task Follower_ReKeysVolumeIdsAndSeriesTemplatesOfTheFolderAndItsSubFolders()
    {
        using var rig = new FolderRig();
        var paths = new AppPaths(rig.Filing.Base, rig.Filing.Base);
        paths.EnsureCreated();
        var database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        var volumes = new VolumeAssignmentStore(database, TimeProvider.System);
        var templates = new SeriesTemplateStore(database, TimeProvider.System);
        using var follower = new FolderSettingsFollower(rig.Filing.Events, rig.Filing.Policy, volumes, templates);
        rig.Folder("a/sub", "x.cbz");
        var id = Core.Identifiers.ComicVineIdParser.ParseList("4050-1234", Core.Identifiers.ComicVineIdKind.Volume).Ids;
        await volumes.SetAsync(VolumeAssignmentScope.Folder, "Down:/a", id, CancellationToken.None);
        await volumes.SetAsync(VolumeAssignmentScope.Folder, "Down:/a/sub", id, CancellationToken.None);
        await volumes.SetAsync(VolumeAssignmentScope.Folder, "Down:/ab", id, CancellationToken.None);
        await templates.SetAsync(VolumeAssignmentScope.Folder, "Down:/a", "{series} (Digital)", CancellationToken.None);

        var result = await rig.Service.RenameAsync(FolderRig.Down_("a"), "renamed", CancellationToken.None);
        await follower.WhenIdleAsync();

        Assert.True(result.Success, result.Message);
        Assert.Null(await volumes.GetAsync(VolumeAssignmentScope.Folder, "Down:/a", CancellationToken.None));
        Assert.NotNull(await volumes.GetAsync(VolumeAssignmentScope.Folder, "Down:/renamed", CancellationToken.None));
        Assert.NotNull(await volumes.GetAsync(VolumeAssignmentScope.Folder, "Down:/renamed/sub", CancellationToken.None));
        Assert.NotNull(await volumes.GetAsync(VolumeAssignmentScope.Folder, "Down:/ab", CancellationToken.None));
        Assert.Equal("{series} (Digital)", await templates.GetAsync(VolumeAssignmentScope.Folder, "Down:/renamed", CancellationToken.None));
        Assert.Null(await templates.GetAsync(VolumeAssignmentScope.Folder, "Down:/a", CancellationToken.None));
    }

    [Fact]
    public async Task Follower_IgnoresMovesOfFiles()
    {
        using var rig = new FolderRig();
        var paths = new AppPaths(rig.Filing.Base, rig.Filing.Base);
        paths.EnsureCreated();
        var database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        var volumes = new VolumeAssignmentStore(database, TimeProvider.System);
        using var follower = new FolderSettingsFollower(rig.Filing.Events, rig.Filing.Policy, volumes);
        var id = Core.Identifiers.ComicVineIdParser.ParseList("4050-1234", Core.Identifiers.ComicVineIdKind.Volume).Ids;
        await volumes.SetAsync(VolumeAssignmentScope.Folder, "Down:/a", id, CancellationToken.None);
        var file = Path.Combine(rig.Down, "f.cbz");
        File.WriteAllText(file, "x");

        rig.Filing.Events.Publish(new FileEvent(FileEventKind.Moved, Path.Combine(rig.Down, "a"), file));
        await follower.WhenIdleAsync();

        Assert.NotNull(await volumes.GetAsync(VolumeAssignmentScope.Folder, "Down:/a", CancellationToken.None));
    }

    private sealed class SyncProgress(List<BatchProgress>? sink) : IProgress<BatchProgress>
    {
        public Action<BatchProgress>? OnReport { get; init; }

        public void Report(BatchProgress value)
        {
            sink?.Add(value);
            OnReport?.Invoke(value);
        }
    }
}
