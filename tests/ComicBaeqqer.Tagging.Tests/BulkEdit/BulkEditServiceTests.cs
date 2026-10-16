using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Services;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

public sealed class BulkEditServiceTests
{
    private static BulkEditTarget T(string path) => new(path);

    [Fact]
    public async Task PreviewEqualsWhatIsWritten()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "Alpha", "1"), f.Zip("b.cbz", "Alpha", "2"), f.Zip("c.cbz", "Alpha", "3") };
        var spec = BulkEditFixture.Set(MetadataField.Title, "{series} #{n:03} of {total}");
        var targets = paths.Select(T).ToList();

        var preview = await f.Service.PreviewAsync(targets, spec, f.Context(), CancellationToken.None);
        Assert.Empty(preview.SpecErrors);
        Assert.Empty(preview.Blocked);
        Assert.Equal(3, preview.Inputs.Count);
        Assert.Equal(3, preview.Rows.Count);
        Assert.Equal("Alpha #002 of 3", preview.Rows.Single(r => r.Path == paths[1]).Result.Title);

        var result = await f.Service.ApplyAsync(Guid.NewGuid(), targets, spec, [], f.Context(), null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
        Assert.Equal(BatchKind.BulkEdit, result.Kind);
        Assert.Equal(3, result.Count(OperationStatus.Success));
        foreach (var row in preview.Rows)
        {
            Assert.Equal(row.Result.Title, (await f.ReadAsync(row.Path)).Title);
        }
    }

    [Fact]
    public async Task PreviewDoesNotWriteAndKeepsTheFileUntouched()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "Alpha", "1");
        var before = File.ReadAllBytes(path);
        await f.Service.PreviewAsync([T(path)], BulkEditFixture.Set(MetadataField.Title, "x"), f.Context(), CancellationToken.None);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task PreviewInputsCanBeReEvaluatedInMemory()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1"), f.Zip("b.cbz", "S", "2") };
        var spec = BulkEditFixture.Set(MetadataField.Title, "{n}");
        var preview = await f.Service.PreviewAsync(paths.Select(T).ToList(), spec, f.Context(), CancellationToken.None);
        spec.Counter.Start = 10;
        var again = BulkEditEvaluator.Evaluate(preview.Inputs, spec);
        Assert.Equal(["10", "11"], again.Select(r => r.Result.Title));
    }

    [Fact]
    public async Task InputsCarryFilenameParserResultsAndLocation()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("My Series.cbz", "Alpha", "1");
        var preview = await f.Service.PreviewAsync([T(path)], BulkEditFixture.Set(MetadataField.Title, "{fn.series}/{fn.issue}/{share}"), f.Context(), CancellationToken.None);
        Assert.Equal("My Series/9/Lib", preview.Rows.Single().Result.Title);
        Assert.Equal("Lib", preview.Inputs.Single().Location!.RootName);
    }

    [Fact]
    public async Task VariablesReferToTheStateBeforeTheEdit()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "Alpha", "1", "Old");
        var spec = new BulkEditSpec
        {
            Edits =
            [
                new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.Set, Value = "Beta" },
                new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = "{series}-{title}" },
            ],
        };
        await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], spec, [], f.Context(), null, CancellationToken.None);
        var md = await f.ReadAsync(path);
        Assert.Equal("Beta", md.Series);
        Assert.Equal("Alpha-Old", md.Title);
    }

    [Fact]
    public async Task BlockedFilesAreListedWithReasonAndNotNumbered()
    {
        using var f = new BulkEditFixture();
        var good = f.Zip("a.cbz", "S", "1");
        var readOnly = f.BuildZip(Path.Combine(f.ReadOnlyRoot, "ro.cbz"));
        var missing = f.P("missing.cbz");
        var garbage = f.P("garbage.cbz");
        File.WriteAllText(garbage, "this is not an archive");
        var good2 = f.Zip("z.cbz", "S", "2");
        var targets = new[] { good, readOnly, missing, garbage, good2 }.Select(T).ToList();

        var preview = await f.Service.PreviewAsync(targets, BulkEditFixture.Set(MetadataField.Title, "{n}"), f.Context(), CancellationToken.None);

        Assert.Contains(readOnly, preview.Blocked.Keys);
        Assert.Contains(missing, preview.Blocked.Keys);
        Assert.Contains(garbage, preview.Blocked.Keys);
        Assert.DoesNotContain(good, preview.Blocked.Keys);
        Assert.Equal(["1", "2"], preview.Rows.Select(r => r.Result.Title));
        Assert.Contains("read-only", preview.Blocked[readOnly], StringComparison.OrdinalIgnoreCase);

        var result = await f.Service.ApplyAsync(Guid.NewGuid(), targets, BulkEditFixture.Set(MetadataField.Title, "{n}"), [], f.Context(), null, CancellationToken.None);
        Assert.Equal(2, result.Count(OperationStatus.Success));
        Assert.Equal(3, result.Files.Count(r => r.Status != OperationStatus.Success));
        Assert.All(result.Files.Where(r => r.Status != OperationStatus.Success), r => Assert.Contains(r.Path, r.Message ?? ""));
    }

    [Fact]
    public async Task SpecErrorsBlockEverythingAndNothingIsWritten()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1");
        var before = File.ReadAllBytes(path);
        var spec = BulkEditFixture.Set(MetadataField.Title, "{serie}"); // SRC-06: unknown variable is an error

        var preview = await f.Service.PreviewAsync([T(path)], spec, f.Context(), CancellationToken.None);
        Assert.NotEmpty(preview.SpecErrors.Concat(preview.Rows.SelectMany(r => r.Errors)));

        var result = await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], spec, [], f.Context(), null, CancellationToken.None);
        Assert.NotEqual(BatchOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, result.Count(OperationStatus.Success));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task InvalidRowsAreSkippedAndTheRestIsWritten()
    {
        using var f = new BulkEditFixture();
        var bad = f.Zip("a.cbz", "S", "x1"); // issue "x1" is not a number -> Year invalid (SRC-16)
        var good = f.Zip("b.cbz", "S", "2020");
        var spec = BulkEditFixture.Set(MetadataField.Year, "{issue}");
        var result = await f.Service.ApplyAsync(Guid.NewGuid(), [T(bad), T(good)], spec, [], f.Context(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, result.Files.Single(r => r.Path == bad).Status);
        Assert.Equal(OperationStatus.Success, result.Files.Single(r => r.Path == good).Status);
        Assert.Equal(2020, (await f.ReadAsync(good)).Year);
        Assert.Null((await f.ReadAsync(bad)).Year);
    }

    [Fact]
    public async Task ExcludedFilesAreNotWrittenButStillCountForTheCounter()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1"), f.Zip("b.cbz", "S", "2"), f.Zip("c.cbz", "S", "3") };
        var spec = BulkEditFixture.Set(MetadataField.Title, "n{n}");
        var result = await f.Service.ApplyAsync(Guid.NewGuid(), paths.Select(T).ToList(), spec, [paths[1]], f.Context(), null, CancellationToken.None);

        Assert.Equal("excluded", result.Files.Single(r => r.Path == paths[1]).Detail);
        Assert.Equal("n1", (await f.ReadAsync(paths[0])).Title);
        Assert.Null((await f.ReadAsync(paths[1])).Title);
        Assert.Equal("n3", (await f.ReadAsync(paths[2])).Title);
    }

    [Fact]
    public async Task UnchangedFilesAreNotRewritten()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Same");
        var before = FileVersion.Of(path);
        var result = await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], BulkEditFixture.Set(MetadataField.Title, "Same"), [], f.Context(), null, CancellationToken.None);
        Assert.Equal("unchanged", result.Files.Single().Detail);
        Assert.Equal(before, FileVersion.Of(path));
    }

    [Fact]
    public async Task DryRunWritesNothingAndRecordsNoJournal()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1");
        var before = File.ReadAllBytes(path);
        var job = Guid.NewGuid();
        var result = await f.Service.ApplyAsync(job, [T(path)], BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(dryRun: true), null, CancellationToken.None);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(f.Journal.CanUndo(job));
        Assert.Equal(OperationStatus.Skipped, result.Files.Single().Status);
    }

    [Fact]
    public async Task ProgressIsReportedPerFile()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1"), f.Zip("b.cbz", "S", "2") };
        var reports = new List<BatchProgress>();
        await f.Service.ApplyAsync(Guid.NewGuid(), paths.Select(T).ToList(), BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(), new SyncProgress(reports.Add), CancellationToken.None);
        var completed = reports.Where(r => r.Completed is not null).ToList();
        Assert.Equal(2, completed.Count);
        Assert.Equal(2, completed[^1].Index);
        Assert.All(completed, r => Assert.Equal(2, r.Total));
    }

    [Fact]
    public async Task CancellationStopsTheBatchAndMarksTheRest()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1"), f.Zip("b.cbz", "S", "2"), f.Zip("c.cbz", "S", "3") };
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.Completed is { Status: OperationStatus.Success })
            {
                cts.Cancel();
            }
        });
        var result = await f.Service.ApplyAsync(Guid.NewGuid(), paths.Select(T).ToList(), BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(), progress, cts.Token);

        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
        Assert.Equal(1, result.Count(OperationStatus.Success));
        Assert.Equal(2, result.Count(OperationStatus.Cancelled));
        Assert.Equal("x", (await f.ReadAsync(paths[0])).Title);
        Assert.Null((await f.ReadAsync(paths[2])).Title);
    }

    [Fact]
    public async Task OneFailingFileDoesNotStopTheRest()
    {
        using var f = new BulkEditFixture();
        var first = f.Zip("a.cbz", "S", "1");
        var second = f.Zip("b.cbz", "S", "2");
        var tagging = Substitute.For<ITaggingService>();
        tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(ci => new LocalMetadataResult { Path = ci.Arg<string>(), Metadata = new GenericMetadata { Series = "S" } });
        tagging.SaveMetadataAsync(first, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(FileResult.Fail(first, OperationStatus.WriteFailed, "disk full"));
        tagging.SaveMetadataAsync(second, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(FileResult.Ok(second));
        var service = new BulkEditService(tagging, f.Parser, f.Factory, f.Policy, f.Journal);

        var result = await service.ApplyAsync(Guid.NewGuid(), [T(first), T(second)], BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(), null, CancellationToken.None);

        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
        Assert.Equal(OperationStatus.WriteFailed, result.Files.Single(r => r.Path == first).Status);
        Assert.Equal(OperationStatus.Success, result.Files.Single(r => r.Path == second).Status);
        Assert.Equal([first], result.FailedPaths);
    }

    [Fact]
    public async Task JournalIsWrittenBeforeTheFileIsWritten()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1");
        var original = f.RawTags(path);
        var job = Guid.NewGuid();
        var journalExistedAtWrite = false;
        var binMatchedAtWrite = false;
        var tagging = Substitute.For<ITaggingService>();
        tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(ci => new LocalMetadataResult { Path = ci.Arg<string>(), Metadata = new GenericMetadata { Series = "S" } });
        tagging.SaveMetadataAsync(path, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(_ =>
            {
                journalExistedAtWrite = f.Journal.CanUndo(job);
                var bin = Directory.GetFiles(Path.Combine(f.Paths.UndoDirectory, job.ToString("D")), "*.bin");
                binMatchedAtWrite = bin.Length == 1 && File.ReadAllBytes(bin[0]).AsSpan().SequenceEqual(original);
                return FileResult.Ok(path);
            });
        var service = new BulkEditService(tagging, f.Parser, f.Factory, f.Policy, f.Journal);
        await service.ApplyAsync(job, [T(path)], BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(), null, CancellationToken.None);
        Assert.True(journalExistedAtWrite);
        Assert.True(binMatchedAtWrite);
    }

    [Fact]
    public async Task ExplicitValuesWinOverExistingTags()
    {
        // KI-REQ-01: the bulk value replaces what is in the file, and untouched fields stay.
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "Keep", "5", "Old title");
        await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], BulkEditFixture.Set(MetadataField.Title, "New title"), [], f.Context(), null, CancellationToken.None);
        var md = await f.ReadAsync(path);
        Assert.Equal("New title", md.Title);
        Assert.Equal("Keep", md.Series);
        Assert.Equal("5", md.Issue);
    }

    [Fact]
    public async Task ClearedFieldsAreRemovedFromTheFile()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "5", "Gone");
        var spec = new BulkEditSpec { Edits = [new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Clear }] };
        await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], spec, [], f.Context(), null, CancellationToken.None);
        Assert.Null((await f.ReadAsync(path)).Title);
    }

    [Fact]
    public async Task DuplicatePathsInTheRequestAreProcessedOnce()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1");
        var result = await f.Service.ApplyAsync(Guid.NewGuid(), [T(path), T(path)], BulkEditFixture.Set(MetadataField.Title, "x"), [], f.Context(), null, CancellationToken.None);
        Assert.Single(result.Files);
    }

    private sealed class SyncProgress(Action<BatchProgress> action) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => action(value);
    }
}
