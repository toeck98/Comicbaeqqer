using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Web.Components.Jobs;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Plan 15 (12): adapters of the image cleanup and the duplicate removal to the general job list.</summary>
public sealed class ImageJobsTests
{
    [Theory]
    [InlineData(CleanupOutcome.Removed, OperationStatus.Success)]
    [InlineData(CleanupOutcome.NoMatch, OperationStatus.Skipped)]
    [InlineData(CleanupOutcome.Marked, OperationStatus.Skipped)]
    [InlineData(CleanupOutcome.CoverProtected, OperationStatus.Unsupported)]
    [InlineData(CleanupOutcome.TooFewPages, OperationStatus.Unsupported)]
    [InlineData(CleanupOutcome.NeedsConversion, OperationStatus.Unsupported)]
    [InlineData(CleanupOutcome.ReadOnly, OperationStatus.Unsupported)]
    [InlineData(CleanupOutcome.Failed, OperationStatus.WriteFailed)]
    [InlineData(CleanupOutcome.Cancelled, OperationStatus.Cancelled)]
    public void CleanupOutcomesMapToJobStatuses(CleanupOutcome outcome, OperationStatus expected) =>
        Assert.Equal(expected, ImageJobs.ToFileResult(new CleanupFileResult("/a.cbz", outcome, [], "m")).Status);

    [Fact]
    public void ACleanupWithOnlyRemovedAndUntouchedFilesIsSucceeded()
    {
        var result = new CleanupResult(Guid.NewGuid(), [new CleanupFileResult("/a.cbz", CleanupOutcome.Removed, [], ""), new CleanupFileResult("/b.cbz", CleanupOutcome.NoMatch, [], "")], false);

        var batch = ImageJobs.ToBatchResult(result);

        Assert.Equal(BatchKind.ImageCleanup, batch.Kind);
        Assert.Equal(BatchOutcome.Succeeded, batch.Outcome);
        Assert.Equal(2, batch.Files.Count);
    }

    [Fact]
    public void ACancelledCleanupIsCancelledAndABlockedFileIsAProblem()
    {
        Assert.Equal(BatchOutcome.Cancelled, ImageJobs.ToBatchResult(new CleanupResult(Guid.NewGuid(), [], true)).Outcome);
        Assert.Equal(BatchOutcome.CompletedWithErrors, ImageJobs.ToBatchResult(new CleanupResult(Guid.NewGuid(), [new CleanupFileResult("/a.cbz", CleanupOutcome.CoverProtected, [], "")], false)).Outcome);
    }

    [Fact]
    public void ProgressOfAFinishedFileCountsAsCompleted()
    {
        var running = ImageJobs.ToBatchProgress(new CleanupProgress(0, 3, "/a.cbz"));
        var finished = ImageJobs.ToBatchProgress(new CleanupProgress(1, 3, "/a.cbz", new CleanupFileResult("/a.cbz", CleanupOutcome.Removed, [], "")));

        Assert.Null(running.Completed);
        Assert.Equal(1, running.Index);
        Assert.Equal(3, running.Total);
        Assert.Equal(OperationStatus.Success, finished.Completed!.Status);
    }

    [Fact]
    public void DuplicateRemovalKeepsTheFileResultsAndTheKind()
    {
        var files = new[] { new FileResult("/a.cbz", OperationStatus.Success) { Detail = "trashed" }, new FileResult("/b.cbz", OperationStatus.Skipped, "kept") };

        var batch = ImageJobs.ToBatchResult(new DuplicateRemovalResult(Guid.NewGuid(), files, false));

        Assert.Equal(BatchKind.RemoveDuplicates, batch.Kind);
        Assert.Equal(BatchOutcome.Succeeded, batch.Outcome);
        Assert.Equal(files, batch.Files);
        Assert.Equal(BatchOutcome.CompletedWithErrors, ImageJobs.ToBatchResult(new DuplicateRemovalResult(Guid.NewGuid(), [FileResult.Fail("/c.cbz", OperationStatus.WriteFailed, "x")], false)).Outcome);
    }

    [Fact]
    public void TheNewKindsHaveGermanLabels()
    {
        Assert.Equal("Bildbereinigung", JobsText.KindLabel(BatchKind.ImageCleanup));
        Assert.Equal("Dubletten entfernen", JobsText.KindLabel(BatchKind.RemoveDuplicates));
    }
}
