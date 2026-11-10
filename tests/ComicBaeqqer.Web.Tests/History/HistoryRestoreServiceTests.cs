using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ComicBaeqqer.Web.Tests.History;

/// <summary>Shared host + helpers of the history tests (real change log, real archives).</summary>
public abstract class HistoryHostBase : HostTestBase, IAsyncLifetime
{
    private WebApplicationFactory<Program>? _factory;

    protected WebApplicationFactory<Program> Factory => _factory ??= CreateFactory();

    protected IChangeLog Log => Factory.Services.GetRequiredService<IChangeLog>();

    protected IComicArchiveFactory Archives => Factory.Services.GetRequiredService<IComicArchiveFactory>();

    protected HistoryRestoreService Service => Factory.Services.GetRequiredService<HistoryRestoreService>();

    protected string Comic(string name = "a.cbz") => TestArchives.CreateCbz(Path.Combine(RootDirectory, name), 2);

    protected async Task SaveAsync(string path, Action<GenericMetadata> change)
    {
        var md = new GenericMetadata();
        using (var read = Archives.Open(path))
        {
            if (read.HasTags("cr"))
            {
                md = (await read.ReadTagsAsync("cr", Ct)).Metadata;
            }
        }

        change(md);
        var result = await Log.RecordTagWriteAsync(Archives, path, ChangeAction.SaveTags, ["cr"], async () =>
        {
            using var archive = Archives.Open(path);
            return await archive.WriteTagsAsync(md, ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false }, Ct);
        }, Ct);
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    protected async Task<GenericMetadata> ReadAsync(string path)
    {
        using var archive = Archives.Open(path);
        return (await archive.ReadTagsAsync("cr", Ct)).Metadata;
    }

    protected async Task<IReadOnlyList<ChangeLogEntry>> EntriesAsync(string path) =>
        [.. (await Log.QueryAsync(new ChangeLogQuery { FilePath = path, OldestFirst = true }, Ct))];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }
}

/// <summary>Plan 07 7.1 restore (E2): whole versions, single fields, conflicts, missing/moved files, trash, restore is logged.</summary>
public sealed class HistoryRestoreServiceTests : HistoryHostBase
{
    [Fact]
    public void ServicesFormerlyCreatedByHandAreRegisteredInTheContainer()
    {
        // plan 15 15.7 item 16: no Create(IServiceProvider) workaround any more
        Assert.Same(Service, Factory.Services.GetRequiredService<HistoryRestoreService>());
        var tagAndRename = Factory.Services.GetRequiredService<ComicBaeqqer.Tagging.Services.ITagAndRenameService>();
        Assert.Same(tagAndRename, Factory.Services.GetRequiredService<ComicBaeqqer.Tagging.Services.ITagAndRenameService>());
    }

    [Fact]
    public async Task SingleFieldRestoreOnlyTouchesThatFieldAndIsLogged()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Series = "Saga"; m.Publisher = "Image"; });
        await SaveAsync(path, m => { m.Publisher = "Marvel"; m.Title = "Neu"; });
        var entries = await EntriesAsync(path);

        var request = new RestoreRequest { EntryIds = [entries[1].Id], Fields = ["Publisher"] };
        var preview = await Service.PreviewAsync(request, Ct);
        var line = Assert.Single(Assert.Single(preview.Files).Lines);
        Assert.Equal(("Marvel", "Image"), (line.Current, line.Then));
        Assert.Equal(0, line.LaterChanges);

        var outcome = await Service.ApplyAsync(request, null, false, Ct);

        Assert.Equal(1, outcome.Succeeded);
        var md = await ReadAsync(path);
        Assert.Equal("Image", md.Publisher);
        Assert.Equal("Neu", md.Title);
        Assert.Equal("Saga", md.Series);
        var restore = (await EntriesAsync(path)).Last();
        Assert.Equal(ChangeAction.Restore, restore.Action);
        Assert.Contains(await Log.GetFieldsAsync(restore.Id, Ct), f => f is { Field: "Publisher", Before: "Marvel", After: "Image" });
    }

    [Fact]
    public async Task ARestoreCanBeRestoredAgain()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Publisher = "Image");
        await SaveAsync(path, m => m.Publisher = "Marvel");
        var first = await EntriesAsync(path);
        await Service.ApplyAsync(new RestoreRequest { EntryIds = [first[1].Id], Fields = ["Publisher"] }, null, false, Ct);
        var restore = (await EntriesAsync(path)).Last();

        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = [restore.Id] }, null, true, Ct);

        Assert.Equal(1, outcome.Succeeded);
        Assert.Equal("Marvel", (await ReadAsync(path)).Publisher);
    }

    [Fact]
    public async Task FieldChangedAgainLaterIsReportedAsConflict()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Publisher = "A");
        await SaveAsync(path, m => m.Publisher = "B");
        await SaveAsync(path, m => m.Publisher = "C");
        await SaveAsync(path, m => m.Title = "other");
        var entries = await EntriesAsync(path);

        var preview = await Service.PreviewAsync(new RestoreRequest { EntryIds = [entries[1].Id], Fields = ["Publisher", "Title"] }, Ct);

        var lines = Assert.Single(preview.Files).Lines;
        var publisher = Assert.Single(lines, l => l.Field == "Publisher");
        Assert.Equal(1, publisher.LaterChanges);
        Assert.Equal("C", publisher.Current);
        Assert.Equal("A", publisher.Then);
        Assert.Contains("noch einmal geändert", publisher.ConflictText);
        Assert.Contains("aktueller Wert: C", publisher.ConflictText);
        // Title was not changed by entry 1, so it is not part of the restore at all
        Assert.DoesNotContain(lines, l => l.Field == "Title");
    }

    [Fact]
    public async Task UncheckedLinesAreNotRestored()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Publisher = "A"; m.Title = "T1"; });
        await SaveAsync(path, m => { m.Publisher = "B"; m.Title = "T2"; });
        var entries = await EntriesAsync(path);
        var excluded = new HashSet<string> { HistoryRestoreService.LineKey(path, "Title") };

        await Service.ApplyAsync(new RestoreRequest { EntryIds = [entries[1].Id], Fields = ["Publisher", "Title"] }, excluded, false, Ct);

        var md = await ReadAsync(path);
        Assert.Equal("A", md.Publisher);
        Assert.Equal("T2", md.Title);
    }

    [Fact]
    public async Task OneFieldOfManyFilesIsRestoredAtOnce()
    {
        var a = Comic("a.cbz");
        var b = Comic("b.cbz");
        await SaveAsync(a, m => { m.Publisher = "Old A"; m.Series = "S"; });
        await SaveAsync(b, m => { m.Publisher = "Old B"; m.Series = "S"; });
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job }))
        {
            await SaveAsync(a, m => { m.Publisher = "New"; m.Series = "T"; });
            await SaveAsync(b, m => { m.Publisher = "New"; m.Series = "T"; });
        }

        var ids = (await Log.QueryAsync(new ChangeLogQuery { JobId = job }, Ct)).Select(e => e.Id).ToList();
        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = ids, Fields = ["Publisher"] }, null, false, Ct);

        Assert.Equal(2, outcome.Succeeded);
        var mdA = await ReadAsync(a);
        var mdB = await ReadAsync(b);
        Assert.Equal(("Old A", "T"), (mdA.Publisher, mdA.Series));
        Assert.Equal(("Old B", "T"), (mdB.Publisher, mdB.Series));
    }

    [Fact]
    public async Task WholeVersionRestoreWritesTheOriginalAndMarksEntriesReverted()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Series = "Saga"; m.Publisher = "Image"; });
        await SaveAsync(path, m => { m.Series = "Other"; m.Publisher = "Marvel"; });
        var entries = await EntriesAsync(path);

        var preview = await Service.PreviewAsync(new RestoreRequest { EntryIds = [entries[1].Id] }, Ct);
        Assert.False(Assert.Single(preview.Files).ChangedSince);
        Assert.Contains(preview.Files[0].Lines, l => l is { Field: "Series", Current: "Other", Then: "Saga" });

        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = [entries[1].Id] }, null, false, Ct);

        Assert.Equal(1, outcome.Succeeded);
        var md = await ReadAsync(path);
        Assert.Equal(("Saga", "Image"), (md.Series, md.Publisher));
        Assert.NotNull((await Log.GetAsync(entries[1].Id, Ct))!.RevertedUtc);
    }

    [Fact]
    public async Task WholeVersionRestoreOfALaterChangedFileNeedsForce()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Series = "A");
        await SaveAsync(path, m => m.Series = "B");
        await SaveAsync(path, m => m.Series = "C");
        var entries = await EntriesAsync(path);
        var request = new RestoreRequest { EntryIds = [entries[1].Id] };

        Assert.True((await Service.PreviewAsync(request, Ct)).Files[0].ChangedSince);
        var skipped = await Service.ApplyAsync(request, null, false, Ct);
        Assert.Equal("changed-since", Assert.Single(skipped.Results).Detail);
        Assert.Equal("C", (await ReadAsync(path)).Series);

        var forced = await Service.ApplyAsync(request, null, true, Ct);

        Assert.Equal(1, forced.Succeeded);
        Assert.Equal("A", (await ReadAsync(path)).Series);
    }

    [Fact]
    public async Task WholeVersionRestoreOfAFirstSaveRemovesTheTagsAgain()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Series = "A");
        var entry = Assert.Single(await EntriesAsync(path));

        await Service.ApplyAsync(new RestoreRequest { EntryIds = [entry.Id] }, null, false, Ct);

        using var archive = Archives.Open(path);
        Assert.False(archive.HasTags("cr"));
    }

    [Fact]
    public async Task DeletedFilesAreReportedAsGone()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Series = "A");
        var entry = Assert.Single(await EntriesAsync(path));
        File.Delete(path);

        var preview = await Service.PreviewAsync(new RestoreRequest { EntryIds = [entry.Id] }, Ct);
        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = [entry.Id] }, null, false, Ct);

        Assert.Equal("Datei nicht mehr vorhanden", Assert.Single(preview.Files).Problem);
        Assert.False(preview.HasWork);
        Assert.Equal(OperationStatus.Skipped, Assert.Single(outcome.Results).Status);
    }

    [Fact]
    public async Task MovedFilesAreFoundThroughThePathHistory()
    {
        var path = Comic("old.cbz");
        await SaveAsync(path, m => m.Publisher = "A");
        await SaveAsync(path, m => m.Publisher = "B");
        var entries = await EntriesAsync(path);
        var moved = Path.Combine(RootDirectory, "new.cbz");
        File.Move(path, moved);
        Factory.Services.GetRequiredService<IFileEventBus>().Publish(new FileEvent(FileEventKind.Moved, path, moved));

        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = [entries[1].Id], Fields = ["Publisher"] }, null, false, Ct);

        Assert.Equal(1, outcome.Succeeded);
        Assert.Equal("A", (await ReadAsync(moved)).Publisher);
    }

    [Fact]
    public async Task FilesOutsideTheSharesAreNotRestored()
    {
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.SaveTags, PathBefore = Outside, Formats = ["cr"], FormatId = "cr", FieldsBefore = new Dictionary<string, string?>() }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = Outside, FieldsAfter = new Dictionary<string, string?> { ["Series"] = "A" } }, Ct);

        var preview = await Service.PreviewAsync(new RestoreRequest { EntryIds = [handle.Id] }, Ct);

        Assert.NotNull(Assert.Single(preview.Files).Problem);
        Assert.False(preview.HasWork);
    }

    [Fact]
    public async Task TrashOriginalsAreRestoredNextToTheFileAndNeverOverwrite()
    {
        var path = Comic("conv.cbz");
        var original = Path.Combine(BaseDirectory, "src.cbr");
        File.WriteAllText(original, "RAR-CONTENT");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Convert, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashFile, null, "conv.cbr", SourcePath: original)] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);

        var trash = Assert.Single(await Service.GetTrashAsync(handle.Id, Ct));
        var first = await Service.RestoreTrashAsync(trash, Ct);
        var second = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.Equal(Path.Combine(RootDirectory, "conv.cbr"), first.NewPath);
        Assert.Equal("RAR-CONTENT", File.ReadAllText(first.NewPath!));
        Assert.Equal(Path.Combine(RootDirectory, "conv (wiederhergestellt).cbr"), second.NewPath);
        Assert.Contains(await Log.QueryAsync(new ChangeLogQuery { Actions = [ChangeAction.Restore] }, Ct), e => e.State == ChangeState.Done);
    }

    [Fact]
    public async Task TrashImagesOfAMissingArchiveGoIntoAFolderBesideIt()
    {
        var path = Comic("x.cbz");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.RemoveImages, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashImage, null, "003.png", Bytes: TestArchives.Page(7))] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);

        File.Delete(path); // plan 15 H1: only when the archive is gone the folder fallback applies
        var trash = Assert.Single(await Service.GetTrashAsync(handle.Id, Ct));
        var result = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(Path.Combine(RootDirectory, "x (Papierkorb)", "003.png"), result.NewPath);
        Assert.Equal(TestArchives.Page(7), File.ReadAllBytes(result.NewPath!));
    }

    [Fact]
    public void LabelsFallBackToTheFieldName()
    {
        Assert.Equal(MetadataFieldInfo.Get(MetadataField.Publisher).Label, HistoryRestoreService.LabelOf("Publisher"));
        Assert.Equal("Unbekannt", HistoryRestoreService.LabelOf("Unbekannt"));
    }
}
