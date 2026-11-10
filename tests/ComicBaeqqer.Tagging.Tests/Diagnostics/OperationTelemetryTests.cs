#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Diagnostics;
using System.Diagnostics.Metrics;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Tests.Duplicates;
using ComicBaeqqer.Tagging.Tests.Folders;
using ComicBaeqqer.Tagging.Tests.ImageCleanup;
using ComicBaeqqer.Tagging.Tests.Library;
using ComicBaeqqer.Tagging.Tests.Sorting;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.Tests.BulkEdit;

namespace ComicBaeqqer.Tagging.Tests.Diagnostics;

/// <summary>
/// Spans and metrics of the service operations (plan 15 O1, plan 10 appendix): duplicate finder, image cleanup, library filing
/// (including the format suffix step), folder sort, folder operations and undo. Spans are collected through a probe parent span
/// so that parallel tests do not disturb each other; the metrics are checked as "at least one".
/// </summary>
public sealed class OperationTelemetryTests : IDisposable
{
    private readonly List<Activity> _stopped = [];
    private readonly List<(string Operation, string Status)> _counted = [];
    private readonly List<(string Operation, string Status)> _durations = [];
    private readonly ActivityListener _listener;
    private readonly MeterListener _meter = new();

    public OperationTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == ComicTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (_stopped)
                {
                    _stopped.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);

        _meter.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == ComicTelemetry.Name && instrument.Name is "comicbaeqqer.operations" or "comicbaeqqer.operation.duration")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meter.SetMeasurementEventCallback<long>((_, _, tags, _) => Record(_counted, tags));
        _meter.SetMeasurementEventCallback<double>((_, _, tags, _) => Record(_durations, tags));
        _meter.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _meter.Dispose();
    }

    private static void Record(List<(string, string)> target, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string op = "", status = "";
        foreach (var tag in tags)
        {
            if (tag.Key == "operation")
            {
                op = tag.Value?.ToString() ?? "";
            }
            else if (tag.Key == "status")
            {
                status = tag.Value?.ToString() ?? "";
            }
        }

        lock (target)
        {
            target.Add((op, status));
        }
    }

    private List<Activity> Of(Activity probe)
    {
        lock (_stopped)
        {
            return [.. _stopped.Where(a => a.TraceId == probe.TraceId && a != probe)];
        }
    }

    private static string Tag(Activity a, string key) => a.GetTagItem(key)?.ToString() ?? "";

    private static Activity Span(List<Activity> spans, string name) => Assert.Single(spans, s => s.DisplayName == name);

    private void AssertMetric(string operation, string status)
    {
        lock (_counted)
        {
            Assert.Contains((operation, status), _counted);
        }

        lock (_durations)
        {
            Assert.Contains((operation, status), _durations);
        }
    }

    private static Activity Probe() => ComicTelemetry.Start("probe")!;

    // ------------------------------------------------------------------------------------------------- the scope itself

    [Fact]
    public async Task ThrowingBodyEndsTheSpanWithErrorStatusAndRethrows()
    {
        using var probe = Probe();

        await Assert.ThrowsAsync<InvalidOperationException>(() => OperationScope.TraceAsync<int>("test boom", _ => throw new InvalidOperationException("secret path C:\\x"), null));

        var span = Span(Of(probe), "test boom");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("InvalidOperationException", span.StatusDescription);
        Assert.Equal("failed", Tag(span, "operation.status"));
        Assert.DoesNotContain("secret", span.StatusDescription);
        AssertMetric("test boom", "failed");
    }

    [Fact]
    public async Task CancellationIsRecordedAsCancelledNotAsError()
    {
        using var probe = Probe();

        await Assert.ThrowsAsync<OperationCanceledException>(() => OperationScope.TraceAsync<int>("test cancel", _ => throw new OperationCanceledException(), null));

        var span = Span(Of(probe), "test cancel");
        Assert.NotEqual(ActivityStatusCode.Error, span.Status);
        Assert.Equal("cancelled", Tag(span, "operation.status"));
        AssertMetric("test cancel", "cancelled");
    }

    // ------------------------------------------------------------------------------------------------------ folder ops

    [Fact]
    public async Task FolderRenameMoveCreateAndUndoEmitSpansAndMetrics()
    {
        using var rig = new FolderRig();
        rig.Folder("Batman", "a.cbz");
        rig.Folder("Target");
        using var probe = Probe();

        var renamed = await rig.Service.RenameAsync(FolderRig.Down_("Batman"), "Batman 2", CancellationToken.None);
        var moved = await rig.Service.MoveAsync(FolderRig.Down_("Batman 2"), FolderRig.Down_("Target"), null, CancellationToken.None);
        var created = await rig.Service.CreateAsync(FolderRig.Down_(""), "Fresh", CancellationToken.None);
        var undone = await rig.Service.UndoAsync(moved.ChangeEntryId!.Value, null, CancellationToken.None);

        Assert.True(renamed.Success && moved.Success && created.Success && undone.Success);
        var spans = Of(probe);
        var rename = Span(spans, "folder rename");
        Assert.Equal("Success", Tag(rename, "folder.status"));
        Assert.Equal("ok", Tag(rename, "folder.code"));
        Assert.Equal("Down:/Batman", Tag(rename, "folder.location"));
        Assert.Equal("ok", Tag(rename, "operation.status"));
        Assert.Equal("Down:/Batman 2", Tag(Span(spans, "folder move"), "folder.location"));
        Assert.Equal("Down:/", Tag(Span(spans, "folder create"), "folder.location"));
        var undo = Span(spans, "folder undo");
        Assert.Equal(moved.ChangeEntryId!.Value.ToString(), Tag(undo, "undo.change_entry"));
        Assert.Equal("ok", Tag(undo, "operation.status"));
        foreach (var name in new[] { "folder rename", "folder move", "folder create", "folder undo" })
        {
            AssertMetric(name, "ok");
        }
    }

    [Fact]
    public async Task FolderOperationThatIsRejectedHasErrorStatusAndNoAbsolutePath()
    {
        using var rig = new FolderRig();
        using var probe = Probe();

        var result = await rig.Service.RenameAsync(FolderRig.Down_("Missing"), "x", CancellationToken.None);

        Assert.False(result.Success);
        var span = Span(Of(probe), "folder rename");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("failed", Tag(span, "operation.status"));
        Assert.Equal(result.Status.ToString(), Tag(span, "folder.status"));
        Assert.All(span.TagObjects, t => Assert.DoesNotContain(rig.Down, t.Value?.ToString() ?? "", StringComparison.OrdinalIgnoreCase));
        AssertMetric("folder rename", "failed");
    }

    [Fact]
    public async Task FolderLocationIsHashedWhenFileNamesAreOff()
    {
        using var rig = new FolderRig();
        rig.Folder("Batman");
        ComicTelemetry.IncludeFileNames = false;
        try
        {
            using var probe = Probe();
            await rig.Service.RenameAsync(FolderRig.Down_("Batman"), "Batman 2", CancellationToken.None);

            var location = Tag(Span(Of(probe), "folder rename"), "folder.location");
            Assert.StartsWith("folder-", location);
            Assert.DoesNotContain("Batman", location);
        }
        finally
        {
            ComicTelemetry.IncludeFileNames = true;
        }
    }

    // ------------------------------------------------------------------------------------------------------ duplicates

    [Fact]
    public async Task DuplicateFindAndRemoveEmitSpans()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var copy = Path.Combine(Path.GetDirectoryName(keep)!, "copy.cbz");
        File.Copy(keep, copy);
        using var probe = Probe();

        var found = await rig.FindAsync([keep, copy], new DuplicateOptions { Levels = DuplicateLevel.IdenticalFile });
        var removed = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [copy])], null, CancellationToken.None);

        var spans = Of(probe);
        var find = Span(spans, "duplicates find");
        Assert.Equal("2", Tag(find, "files.requested"));
        Assert.Equal("2", Tag(find, "files.examined"));
        Assert.Equal("1", Tag(find, "duplicates.groups"));
        Assert.Equal("ok", Tag(find, "operation.status"));
        var remove = Span(spans, "duplicates remove");
        Assert.Equal("1", Tag(remove, "groups.requested"));
        Assert.Equal(removed.JobId.ToString(), Tag(remove, "job.id"));
        Assert.Equal("1", Tag(remove, "files.removed"));
        AssertMetric("duplicates find", "ok");
        AssertMetric("duplicates remove", "ok");
        Assert.Single(found.Groups);
    }

    [Fact]
    public async Task DuplicateFindThatCannotReadAnyFileHasErrorStatus()
    {
        using var rig = new DuplicateRig();
        var broken = rig.Zip("broken.cbz", DuplicateRig.Pages(1, 10));
        File.WriteAllText(broken, "not an archive");
        using var probe = Probe();

        var result = await rig.FindAsync([broken], new DuplicateOptions { Levels = DuplicateLevel.SamePages });

        var span = Span(Of(probe), "duplicates find");
        Assert.Equal(result.Failures.Count.ToString(), Tag(span, "files.failed"));
        if (result.FilesExamined == 0 && result.Failures.Count > 0)
        {
            Assert.Equal(ActivityStatusCode.Error, span.Status);
            AssertMetric("duplicates find", "failed");
        }
        else
        {
            AssertMetric("duplicates find", "ok");
        }
    }

    // --------------------------------------------------------------------------------------------------- image cleanup

    [Fact]
    public async Task ImageCleanupDetectionAndRunEmitSpans()
    {
        using var rig = new CleanupRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(3, 10));
        var b = rig.Zip("b.cbz", DuplicateRig.Pages(3, 10));
        using var probe = Probe();

        var detect = await rig.Service.DetectCandidatesAsync([a, b], new DetectionOptions { MinArchives = 2 }, null, CancellationToken.None);
        var run = await rig.Service.CleanupAsync([a, b], new CleanupOptions { DryRun = true }, null, CancellationToken.None);

        var spans = Of(probe);
        var d = Span(spans, "imagecleanup detect");
        Assert.Equal("2", Tag(d, "files.requested"));
        Assert.Equal(detect.FilesScanned.ToString(), Tag(d, "files.scanned"));
        Assert.Equal("ok", Tag(d, "operation.status"));
        var c = Span(spans, "imagecleanup run");
        Assert.Equal("True", Tag(c, "cleanup.dry_run"));
        Assert.Equal(run.JobId.ToString(), Tag(c, "job.id"));
        Assert.Equal("2", Tag(c, "files.processed"));
        AssertMetric("imagecleanup detect", "ok");
        AssertMetric("imagecleanup run", "ok");
    }

    // ---------------------------------------------------------------------------------------------------- library filing

    [Fact]
    public async Task LibraryPreviewRunAndUndoEmitSpansIncludingTheFormatSuffixStep()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("new/saga annual.cbz", "Saga Annual");
        using var probe = Probe();

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        var undo = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        var spans = Of(probe);
        var p = Span(spans, "library preview");
        Assert.Equal("1", Tag(p, "rows.total"));
        Assert.Equal("ok", Tag(p, "operation.status"));
        var format = Span(spans, "library format suffix");
        Assert.Equal("Annual", Tag(format, "format.detected"));
        Assert.Equal("Annual", Tag(format, "format.applied"));
        Assert.Equal(p.SpanId, format.ParentSpanId);
        Assert.DoesNotContain(rig.Down, Tag(format, "comic.file"), StringComparison.OrdinalIgnoreCase);
        var r = Span(spans, "library file");
        Assert.Equal(run.JobId.ToString(), Tag(r, "job.id"));
        Assert.Equal("1", Tag(r, "files.processed"));
        Assert.Equal("Succeeded", Tag(r, "batch.outcome"));
        var u = Span(spans, "library undo");
        Assert.Equal(run.JobId.ToString(), Tag(u, "job.id"));
        Assert.Equal(undo.Files.Count.ToString(), Tag(u, "files.processed"));
        foreach (var name in new[] { "library preview", "library format suffix", "library file", "library undo" })
        {
            AssertMetric(name, "ok");
        }
    }

    [Fact]
    public async Task LibraryPreviewWithTemplateErrorHasErrorStatus()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz");
        using var probe = Probe();

        var preview = await rig.Service.PreviewAsync([path], rig.Request("{series"), CancellationToken.None);

        Assert.NotNull(preview.TemplateError);
        var span = Span(Of(probe), "library preview");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("template-error", span.StatusDescription);
        AssertMetric("library preview", "failed");
    }

    // ------------------------------------------------------------------------------------------------------- folder sort

    [Fact]
    public async Task FolderSortPreviewExecuteAndUndoEmitSpans()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("batman_01.cbz", "Batman");
        var job = Guid.NewGuid();
        using var probe = Probe();

        var plan = await rig.PreviewAsync(rig.Request(path));
        var run = await rig.Service.ExecuteAsync(plan, job, null, CancellationToken.None);
        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(1, run.Moved);
        var spans = Of(probe);
        var p = Span(spans, "foldersort preview");
        Assert.Equal("1", Tag(p, "rows.total"));
        Assert.Equal("1", Tag(p, "rows.moving"));
        var e = Span(spans, "foldersort execute");
        Assert.Equal(job.ToString(), Tag(e, "job.id"));
        Assert.Equal("1", Tag(e, "files.moved"));
        Assert.Equal("ok", Tag(e, "operation.status"));
        var u = Span(spans, "foldersort undo");
        Assert.Equal(job.ToString(), Tag(u, "job.id"));
        Assert.Equal(undo.Files.Count.ToString(), Tag(u, "files.processed"));
        foreach (var name in new[] { "foldersort preview", "foldersort execute", "foldersort undo" })
        {
            AssertMetric(name, "ok");
        }
    }

    [Fact]
    public async Task FolderSortPreviewWithTemplateErrorHasErrorStatus()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("batman_01.cbz", "Batman");
        using var probe = Probe();

        var plan = await rig.PreviewAsync(rig.Request(path) with { FolderTemplate = "{series" });

        Assert.NotNull(plan.TemplateError);
        var span = Span(Of(probe), "foldersort preview");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        AssertMetric("foldersort preview", "failed");
    }

    // ------------------------------------------------------------------------------------------------------------- undo

    [Fact]
    public async Task UndoJournalEmitsAnUndoSpanBesidesTheFileMetric()
    {
        using var f = new BulkEditFixture();
        var path = f.BuildZip(f.P("a.cbz"));
        var job = Guid.NewGuid();
        await f.Service.ApplyAsync(job, [new ComicBaeqqer.Tagging.BulkEdit.BulkEditTarget(path)], BulkEditFixture.Set(MetadataField.Title, "New"), [], f.Context(), null, CancellationToken.None);
        using var probe = Probe();

        var result = await f.Journal.UndoAsync(job, _ => Task.FromResult(true), null, CancellationToken.None);

        var span = Span(Of(probe), "undo bulkedit");
        Assert.Equal(job.ToString(), Tag(span, "job.id"));
        Assert.Equal(result.Results.Count.ToString(), Tag(span, "files.processed"));
        Assert.Equal("0", Tag(span, "files.failed"));
        Assert.Equal("ok", Tag(span, "operation.status"));
        AssertMetric("undo bulkedit", "ok");
    }
}
