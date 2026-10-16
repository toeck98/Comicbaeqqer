using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.BulkEdit;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

/// <summary>Review R4: 12 real CBZ files, counter + find/replace edits, byte-exact undo, missing files, renames.</summary>
public sealed class BulkEditEndToEndTests
{
    private const int Count = 12;

    private static (BulkEditSpec Spec, List<BulkEditTarget> Targets, string[] Paths, byte[]?[] Originals) Build(BulkEditFixture f)
    {
        var paths = new string[Count];
        var originals = new byte[]?[Count];
        for (var i = 0; i < Count; i++)
        {
            // every second file carries foreign elements that only a byte-exact restore preserves
            var extra = i % 2 == 0 ? "  <Notes>keep-me-" + i + "</Notes>\r\n" : "";
            paths[i] = f.Zip($"Comic {i + 1:00}.cbz", "Old Series", (i + 1).ToString(), "Old Title " + i, extra);
            originals[i] = f.RawTags(paths[i]);
        }

        var spec = new BulkEditSpec
        {
            Edits =
            [
                new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = "Issue {n:03} of {total}" },
                new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "Old", Replace = "New" },
            ],
        };
        return (spec, paths.Select(p => new BulkEditTarget(p)).ToList(), paths, originals);
    }

    [Fact]
    public async Task ApplyWritesEveryFileAndUndoRestoresTheOriginalsByteExact()
    {
        using var f = new BulkEditFixture();
        var (spec, targets, paths, originals) = Build(f);

        var preview = await f.Service.PreviewAsync(targets, spec, f.Context(), CancellationToken.None);
        Assert.Empty(preview.SpecErrors);
        Assert.Equal(Count, preview.Rows.Count);

        var job = Guid.NewGuid();
        var result = await f.Service.ApplyAsync(job, targets, spec, [], f.Context(), null, CancellationToken.None);
        Assert.Equal(Count, result.Count(OperationStatus.Success));

        for (var i = 0; i < Count; i++)
        {
            var md = await f.ReadAsync(paths[i]);
            Assert.Equal($"Issue {i + 1:000} of {Count}", md.Title);
            Assert.Equal("New Series", md.Series);
            Assert.Equal((i + 1).ToString(), md.Issue);
        }

        Assert.True(f.Journal.CanUndo(job));
        var undo = await f.Journal.UndoAsync(job, _ => Task.FromResult(true), null, CancellationToken.None);
        Assert.Equal(Count, undo.Results.Count(r => r.Status == OperationStatus.Success));
        for (var i = 0; i < Count; i++)
        {
            Assert.Equal(originals[i], f.RawTags(paths[i]));
        }
    }

    [Fact]
    public async Task FilesDeletedBeforeApplyFailAloneAndTheRestIsStillUndoable()
    {
        using var f = new BulkEditFixture();
        var (spec, targets, paths, originals) = Build(f);
        File.Delete(paths[4]);

        var job = Guid.NewGuid();
        var result = await f.Service.ApplyAsync(job, targets, spec, [], f.Context(), null, CancellationToken.None);

        Assert.Equal(Count - 1, result.Count(OperationStatus.Success));
        Assert.DoesNotContain(result.Files, r => r.Path == paths[4] && r.Status == OperationStatus.Success);
        await f.Journal.UndoAsync(job, _ => Task.FromResult(true), null, CancellationToken.None);
        for (var i = 0; i < Count; i++)
        {
            if (i != 4)
            {
                Assert.Equal(originals[i], f.RawTags(paths[i]));
            }
        }
    }

    [Fact]
    public async Task RenamedFilesAreRestoredAtTheirNewPath()
    {
        using var f = new BulkEditFixture();
        var (spec, targets, paths, originals) = Build(f);
        var job = Guid.NewGuid();
        await f.Service.ApplyAsync(job, targets, spec, [], f.Context(), null, CancellationToken.None);

        var moved = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            moved[i] = f.P($"renamed {i:00}.cbz");
            File.Move(paths[i], moved[i]);
            f.Events.Publish(new FileEvent(FileEventKind.Moved, paths[i], moved[i]));
        }

        var undo = await f.Journal.UndoAsync(job, _ => Task.FromResult(true), null, CancellationToken.None);
        Assert.Equal(Count, undo.Results.Count(r => r.Status == OperationStatus.Success));
        for (var i = 0; i < Count; i++)
        {
            Assert.Equal(originals[i], f.RawTags(moved[i]));
        }
    }

    [Fact]
    public async Task TwoSessionsEditingTheSameArchivesNeverCorruptThem()
    {
        using var f = new BulkEditFixture();
        var (specA, targets, paths, _) = Build(f);
        var specB = BulkEditFixture.Set(MetadataField.Title, "B {n}");

        var a = f.Service.ApplyAsync(Guid.NewGuid(), targets, specA, [], f.Context(), null, CancellationToken.None);
        var b = f.Service.ApplyAsync(Guid.NewGuid(), targets, specB, [], f.Context(), null, CancellationToken.None);
        var results = await Task.WhenAll(a, b);

        // optimistic concurrency: a loser fails cleanly with "modified since it was loaded" and writes nothing
        foreach (var r in results)
        {
            Assert.All(r.Files.Where(x => x.Status != OperationStatus.Success), x => Assert.Contains("modified since", x.Message ?? ""));
        }

        Assert.True(results.Sum(r => r.Count(OperationStatus.Success)) >= Count);
        for (var i = 0; i < Count; i++)
        {
            var title = (await f.ReadAsync(paths[i])).Title;
            Assert.True(title == $"Issue {i + 1:000} of {Count}" || title == $"B {i + 1}", title);
            using var archive = f.Factory.Open(paths[i]);
            Assert.NotNull(await archive.ReadRawTagBytesAsync(f.FormatId, CancellationToken.None));
        }
    }
}
