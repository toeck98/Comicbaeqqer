using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

// Manual choices after an auto-tag run (plan 15 15.1, 15.3): the review dialog hands every choice over as a foreground job and moves on at
// once; the follow-up steps of the original run run for the chosen file under the original job id; the original job is updated when the
// write is done.
public sealed partial class WorkspaceActions
{
    /// <summary>What happens around one run of the review dialog (the writes outlive the dialog).</summary>
    private sealed class ReviewRun
    {
        public Lock Gate { get; } = new();

        public int Pending { get; set; }

        public int Written { get; set; }

        public bool Closed { get; set; }

        /// <summary>Paths whose result was already handed to <see cref="IJobService.UpdateResultsAsync"/> by their write.</summary>
        public HashSet<string> Updated { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Skipped { get; } = [];
    }

    /// <inheritdoc />
    public async Task ReviewAutoTagResultsAsync(Guid jobId)
    {
        var job = Jobs.Get(jobId);
        if (job is null || !job.IsFinished)
        {
            await Ui.ShowMessageAsync("Treffer prüfen", "Der Auftrag ist nicht mehr vorhanden oder noch nicht beendet.", Severity.Info).ConfigureAwait(false);
            return;
        }

        // the results keep their own path (GD-13): no lookup through the current UI selection
        var items = (job.Result?.Files ?? job.Results).OfType<AutoTagFileResult>().Where(r => r.Status.NeedsReview()).ToList();
        if (items.Count == 0)
        {
            await Ui.ShowMessageAsync("Treffer prüfen", "Es gibt keine Archive mit mehreren oder unsicheren Treffern.", Severity.Info).ConfigureAwait(false);
            return;
        }

        // "clear tags" / "auto imprint" come from the start dialog of the run, not from the settings (plan 15 13)
        var startOptions = job.StartOptions as AutoTagOptions;
        var run = new ReviewRun();
        var request = new AutoTagReviewRequest(items, startOptions?.ClearExistingTags, startOptions?.AutoImprint)
        {
            Write = choice => EnqueueReviewWrite(job, run, choice),
            Skipped = path =>
            {
                lock (run.Gate)
                {
                    run.Skipped.Add(path);
                }
            },
        };
        var reviewed = await Dialogs.ShowAutoTagReviewAsync(request).ConfigureAwait(false);
        int pending;
        string[] skippedByCallback;
        lock (run.Gate)
        {
            run.Closed = true;
            pending = run.Pending;
            skippedByCallback = [.. run.Skipped];
        }

        // written and deliberately skipped files are resolved: the job recomputes its state (all resolved = Succeeded, plan 15 15.1).
        // Writes that went through the foreground lane updated the job themselves, when they were done; only what the dialog reports on its own is added here.
        string[] updated;
        lock (run.Gate)
        {
            updated = [.. run.Updated];
        }

        var untracked = (reviewed?.Results ?? []).Where(r => !updated.Contains(r.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        var replaced = new List<FileResult>(untracked);
        foreach (var path in (reviewed?.SkippedPaths ?? []).Concat(skippedByCallback).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (replaced.All(r => !string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) && !updated.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                replaced.Add(new AutoTagFileResult(path, OperationStatus.Skipped, "Bei der Auswahl übersprungen.") { Detail = "review-skipped" });
            }
        }

        if (replaced.Count > 0)
        {
            var updatedJob = await Jobs.UpdateResultsAsync(jobId, replaced, CancellationToken.None).ConfigureAwait(false);
            if (updatedJob is not null)
            {
                var open = JobStateRules.OpenReviews(updatedJob.Result?.Files ?? updatedJob.Results);
                if (updatedJob.State == JobState.Succeeded)
                {
                    Ui.Notify("Alle Treffer sind erledigt; der Auftrag ist erfolgreich beendet.", NotificationLevel.Success);
                }
                else if (open > 0 && pending == 0)
                {
                    Ui.Notify($"Noch {open} Archiv(e) brauchen eine Auswahl.", NotificationLevel.Info);
                }
            }
        }

        if (untracked.Count > 0)
        {
            Ui.Notify($"Tags in {untracked.Count} Archiv(en) geschrieben.", NotificationLevel.Success);
            await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
        }

        if (pending > 0)
        {
            Ui.Notify($"{pending} Schreibvorgang/-vorgänge laufen im Hintergrund weiter (siehe Aufträge).", NotificationLevel.Info);
        }
    }

    /// <summary>Enqueues the write of one choice in the foreground lane and returns at once; the task completes when the file is written.</summary>
    private Task<FileResult> EnqueueReviewWrite(JobSnapshot job, ReviewRun run, AutoTagReviewChoice choice)
    {
        var path = choice.Item.Path;
        lock (run.Gate)
        {
            run.Pending++;
        }

        ForegroundWrite write;
        try
        {
            write = ForegroundJobs.EnqueueWrite(Jobs, $"Treffer übernehmen: {System.IO.Path.GetFileName(path)}", BatchKind.ApplyMatches, path, job.Owner, async (progress, ct) =>
            {
                var result = await RunReviewChoiceAsync(job, choice, progress, ct).ConfigureAwait(false);
                if (result.Status == OperationStatus.Success)
                {
                    // only when the write (and the follow-up steps) are done does the original job learn about the file
                    var stored = result is AutoTagFileResult auto ? auto with { Candidates = [] } : result;
                    await Jobs.UpdateResultsAsync(job.Id, [stored], CancellationToken.None).ConfigureAwait(false);
                    lock (run.Gate)
                    {
                        run.Updated.Add(path);
                    }
                }

                return result;
            });
        }
        catch
        {
            lock (run.Gate)
            {
                run.Pending--;
            }

            throw;
        }

        _ = write.Completion.ContinueWith(t => OnReviewWriteDoneAsync(run, path, t.Result), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        return write.Completion;
    }

    /// <summary>The write of the foreground lane: tags of the chosen match, then cover, rename, library and sorting of the original run (same job id).</summary>
    private async Task<FileResult> RunReviewChoiceAsync(JobSnapshot job, AutoTagReviewChoice choice, IProgress<BatchProgress> progress, CancellationToken ct)
    {
        var follow = job.FollowUp as AutoTagFollowUp;
        var tagging = Services.GetRequiredService<ITaggingService>();
        var baseContext = follow?.Context ?? Workspace.CreateContext();
        var name = System.IO.Path.GetFileName(choice.Item.Path);
        var rate = new CallbackProgress<RateLimitWait>(w => progress.Report(new BatchProgress { RateLimit = w }));

        // every write lands in the change log under the id of the original job: one undo covers tags, cover, rename, filing and sorting
        using var logScope = ChangeLogContext.Push(new ChangeLogScope { JobId = job.Id, User = job.Owner.Length > 0 ? job.Owner : null });

        async Task<BatchResult> Tag(IReadOnlyList<string> paths, IProgress<BatchProgress> p, CancellationToken c)
        {
            var started = DateTimeOffset.UtcNow;
            var result = await AutoTagReviewWriter.ApplyAsync(
                tagging,
                conversion => conversion is null ? baseContext : baseContext with { AllowConversion = true, ConversionTarget = conversion.Target, DeleteOriginalAfterConversion = conversion.DeleteOriginal },
                () =>
                {
                    var app = Services.GetService<ISettingsStore>()?.Current.Archives;
                    return Dialogs.ShowConversionConfirmAsync(new ConversionConfirmRequest([name], app?.ConversionTargetFormat ?? Core.Archives.ConversionTargetFormat.Cbz, app?.DeleteOriginalAfterConversion ?? false));
                },
                choice,
                rate,
                c).ConfigureAwait(false);
            return new BatchResult
            {
                Kind = BatchKind.AutoTag,
                Files = [result],
                Outcome = result.Status == OperationStatus.Success ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
                StartedUtc = started,
                FinishedUtc = DateTimeOffset.UtcNow,
            };
        }

        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> chain = Tag;
        if (follow is not null)
        {
            chain = WithSortStep(
                LibraryStep(WithRenameStep(WithCoverStep(chain, follow.Cover), follow.Context, follow.Rename), follow.Context, job.Id, follow.MoveToLibrary, follow.GeneralChoice),
                follow.Context, job.Id, follow.SortIntoFolders);
        }

        var batch = await chain([choice.Item.Path], progress, ct).ConfigureAwait(false);
        return batch.Files.Count > 0 ? batch.Files[0] : FileResult.Fail(choice.Item.Path, OperationStatus.WriteFailed, "The write returned no result");
    }

    // After one write: error toast, reload of the shown file, and the summary toast when it was the last open write of a closed dialog.
    private async Task OnReviewWriteDoneAsync(ReviewRun run, string path, FileResult result)
    {
        try
        {
            var ok = result.Status == OperationStatus.Success;
            bool last;
            int written;
            lock (run.Gate)
            {
                run.Pending--;
                if (ok)
                {
                    run.Written++;
                }

                last = run.Closed && run.Pending == 0;
                written = run.Written;
            }

            var name = System.IO.Path.GetFileName(path);
            if (!ok)
            {
                Ui.Notify($"Tags für '{name}' konnten nicht geschrieben werden: {MessageText.HidePath(result.Message, path) ?? result.Status.ToString()}", NotificationLevel.Error);
            }
            else if (Workspace.Current is { } current && (PathOf(current) is { } shown && (string.Equals(shown, path, StringComparison.OrdinalIgnoreCase) || string.Equals(shown, result.NewPath, StringComparison.OrdinalIgnoreCase))))
            {
                if (Workspace.IsDirty)
                {
                    Ui.Notify($"'{name}' wurde geändert, das Formular hat ungespeicherte Änderungen: bitte „Neu laden“ wählen.", NotificationLevel.Info);
                }
                else
                {
                    await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }

            if (last && written > 0)
            {
                Ui.Notify($"Tags in {written} Archiv(en) geschrieben.", NotificationLevel.Success);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogWarning(ex, "Could not finish the notification of the write to {Path}", path);
        }
    }
}
