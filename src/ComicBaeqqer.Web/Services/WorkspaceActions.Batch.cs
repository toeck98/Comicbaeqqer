using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

// Offline selection actions: rename, convert, copy tags, parse filename, CBL transform, auto imprint, archive info, copy path
// (docs/spec/08-gui-main-window.md §1.15-§1.16, docs/plans/01-7zip-integration.md, docs/plans/02-dateiexplorer.md).
// Several files run as a job (IJobService); a single file edits the form only (nothing is written until "Speichern").
public sealed partial class WorkspaceActions
{
    /// <inheritdoc />
    public Task CopyTagsAsync() => GuardAsync("Tags kopieren", async () =>
    {
        var (paths, _) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync("Tags kopieren", "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        var source = Workspace.ReadFormats.ToList(); // copies (GM-06): the user's lists are never modified
        var registry = Services.GetService<IMetadataFormatRegistry>();
        var destination = Workspace.WriteFormats
            .Where(f => !source.Contains(f, StringComparer.OrdinalIgnoreCase)
                && (registry is null || !source.Any(s => FormatCopyHint.SharesEntry(registry, s, f)))) // Comic Rack / Comic Info XML share one file
            .ToList();
        if (destination.Count == 0)
        {
            await Ui.ShowMessageAsync("Tags kopieren", "Die Tags können nicht auf sich selbst kopiert werden. Lese- und Schreibformat müssen sich unterscheiden.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Tags kopieren", "Wenn Sie jetzt Tags kopieren, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => registry?.Find(id)?.ShortName ?? id));
        if (!await Ui.ConfirmAsync("Tags kopieren",
                $"Sollen die kombinierten (nach Überlagerungsreihenfolge) Tags von {Names(source)} wirklich nach {Names(destination)} in {paths.Count} Archiv(en) kopiert werden?{(registry is null ? "" : FormatCopyHint.Sentence(registry, source, destination))}").ConfigureAwait(false))
        {
            return;
        }

        var operation = Services.GetRequiredService<ICopyTagsOperation>();
        var copyContext = await ConfirmForeignCommentsAsync(Workspace.CreateContext(), paths, destination).ConfigureAwait(false);
        if (copyContext is null)
        {
            return;
        }

        var batch = new CopyTagsBatchOptions
        {
            Context = copyContext,
            Copy = new CopyTagsOptions { SourceFormats = source, DestinationFormats = destination },
        };
        await EnqueueAsync("Tags kopieren", BatchKind.CopyTags, paths, (list, progress, ct) => operation.RunAsync(list, batch, progress, ct)).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task RenameAsync() => GuardAsync("Umbenennen", async () =>
    {
        var (paths, _) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync("Umbenennen", "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Umbenennen", "Wenn Sie jetzt umbenennen, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var approved = await Dialogs.ShowRenamePreviewAsync(new RenamePreviewRequest(paths)).ConfigureAwait(false);
        if (approved is null)
        {
            return;
        }

        var operation = Services.GetRequiredService<IRenameOperation>();
        var batch = approved.Options with { ApprovedPreview = approved.Preview };
        await EnqueueAsync("Umbenennen", BatchKind.Rename, paths, (list, progress, ct) => operation.RunAsync(list, batch, progress, ct), pathsChange: true).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task ConvertAsync() => GuardAsync("Konvertieren", async () =>
    {
        var (paths, entries) = CollectSelectionPaths();
        var convertible = new List<string>();
        var readOnly = 0;
        var policy = Services.GetService<IFileAccessPolicy>();
        for (var i = 0; i < paths.Count; i++)
        {
            if (paths[i].EndsWith(".cbz", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(paths[i]))
            {
                continue;
            }

            convertible.Add(paths[i]);
            if (entries[i].Location is { } location && policy?.Resolve(location, FileAccessKind.Write) is { Allowed: false })
            {
                readOnly++;
            }
        }

        if (convertible.Count == 0)
        {
            await Ui.ShowMessageAsync("Als CBZ exportieren/konvertieren", "Es sind nur CBZ-Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Konvertieren", "Wenn Sie jetzt konvertieren, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var chosen = await Dialogs.ShowConvertAsync(new ConvertDialogRequest(convertible.Count, 0, readOnly)).ConfigureAwait(false);
        if (chosen is null)
        {
            return;
        }

        var operation = Services.GetRequiredService<IConvertOperation>();
        var batch = new ConvertBatchOptions { Context = Workspace.CreateContext(), Conversion = chosen.Options };
        await EnqueueAsync("Konvertieren", BatchKind.Convert, convertible, (list, progress, ct) => operation.RunAsync(list, batch, progress, ct), pathsChange: true).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task ParseFilenameAsync(bool splitWords = false) => GuardAsync("Dateiname parsen", async () =>
    {
        var settings = Services.GetRequiredService<ISettingsStore>().Current;
        var parser = Services.GetRequiredService<ComicBaeqqer.Core.FilenameParsing.IFilenameParser>();
        var options = settings.FilenameParsing.ToOptions(splitWords);
        if (Workspace.Selection.Count > 1)
        {
            var (paths, _) = CollectSelectionPaths();
            if (paths.Count == 0)
            {
                await Ui.ShowMessageAsync("Dateiname parsen", "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
                return;
            }

            if (!await Ui.ConfirmAsync("Dateiname parsen", $"Aus den Dateinamen von {paths.Count} Archiv(en) werden Metadaten abgeleitet und gespeichert. Fortfahren?").ConfigureAwait(false))
            {
                return;
            }

            var operation = Services.GetRequiredService<IParseFilenamesOperation>();
            var parseContext = await ConfirmForeignCommentsAsync(Workspace.CreateContext(), paths).ConfigureAwait(false);
            if (parseContext is null)
            {
                return;
            }

            var batch = new ParseFilenamesBatchOptions { Context = parseContext, Parser = options, PreferFilename = true };
            await EnqueueAsync("Dateiname parsen", BatchKind.ParseFilenames, paths, (list, progress, ct) => operation.RunAsync(list, batch, progress, ct)).ConfigureAwait(false);
            return;
        }

        if (Workspace.EditedMetadata is not { } form || Workspace.Current is not { } entry)
        {
            Ui.Notify("Keine Datei geladen.", NotificationLevel.Warning);
            return;
        }

        var parsed = parser.ExtractMetadata(entry.Name, options);
        var edited = form.Clone();
        edited.Overlay(parsed, MergeMode.Overlay, mergeLists: false); // non-empty parsed values overwrite the form values (spec 08 §1.16)
        Workspace.UpdateEditedMetadata(edited);
    });

    /// <inheritdoc />
    public Task ApplyCblTransformAsync() => GuardAsync("CBL-Transformation", async () =>
    {
        var settings = Services.GetRequiredService<ISettingsStore>().Current;
        var cbl = settings.MetadataOptions.ToCblOptions();
        if (cbl.IsNoOp)
        {
            await Ui.ShowMessageAsync("CBL-Transformation", "In den Einstellungen ist keine CBL-Umwandlung aktiviert.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (Workspace.Selection.Count > 1)
        {
            var (paths, _) = CollectSelectionPaths();
            if (paths.Count == 0)
            {
                await Ui.ShowMessageAsync("CBL-Transformation", "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
                return;
            }

            if (!await Ui.ConfirmAsync("CBL-Transformation", $"Die CBL-Umwandlung wird auf {paths.Count} Archiv(e) angewendet und gespeichert. Fortfahren?").ConfigureAwait(false))
            {
                return;
            }

            var operation = Services.GetRequiredService<IApplyCblOperation>();
            var cblContext = await ConfirmForeignCommentsAsync(Workspace.CreateContext(), paths).ConfigureAwait(false);
            if (cblContext is null)
            {
                return;
            }

            var batch = new ApplyCblBatchOptions { Context = cblContext, Cbl = cbl };
            await EnqueueAsync("CBL-Transformation", BatchKind.ApplyCbl, paths, (list, progress, ct) => operation.RunAsync(list, batch, progress, ct)).ConfigureAwait(false);
            return;
        }

        if (Workspace.EditedMetadata is not { } form)
        {
            Ui.Notify("Keine Datei geladen.", NotificationLevel.Warning);
            return;
        }

        Workspace.UpdateEditedMetadata(CblTransformer.Apply(form, cbl));
    });

    /// <inheritdoc />
    public Task AutoImprintAsync() => GuardAsync("Auto-Imprint", () =>
    {
        if (Workspace.EditedMetadata is not { } form)
        {
            Ui.Notify("Keine Datei geladen.", NotificationLevel.Warning);
            return Task.CompletedTask;
        }

        var edited = form.Clone();
        edited.FixPublisher(Services.GetRequiredService<IPublisherRegistry>());
        Workspace.UpdateEditedMetadata(edited);
        return Task.CompletedTask;
    });

    /// <inheritdoc />
    public Task RecalculateArchiveInfoAsync() => GuardAsync("Archivinformationen", async () =>
    {
        if (Workspace.EditedMetadata is not { } form || Workspace.Current is not { } entry || PathOf(entry) is not { } path)
        {
            Ui.Notify("Keine Datei geladen.", NotificationLevel.Warning);
            return;
        }

        var archives = Services.GetRequiredService<ISettingsStore>().Current.Archives;
        var info = new ArchiveInfoOptions
        {
            CalculatePageSizes = true, // GM-11: page sizes are always recalculated
            HashAlgorithm = archives.EnableEmbeddingHashes ? archives.PreferredHash : "", // the hash only when embedding is enabled
        };

        var edited = form.Clone();
        foreach (var page in edited.Pages)
        {
            page.ByteSize = null;
            page.Height = null;
            page.Width = null;
        }

        if (info.HashAlgorithm.Length > 0)
        {
            edited.OriginalHash = null;
        }

        var factory = Services.GetRequiredService<IComicArchiveFactory>();
        var applied = await Task.Run(async () =>
        {
            using var archive = factory.Open(path);
            return await archive.ApplyArchiveInfoAsync(edited, info, CancellationToken.None).ConfigureAwait(false);
        }).ConfigureAwait(false);
        Workspace.UpdateEditedMetadata(applied);
        Ui.Notify("Archivinformationen neu berechnet. Zum Übernehmen bitte speichern.", NotificationLevel.Info);
    });

    /// <inheritdoc />
    public Task CopyPathAsync() => GuardAsync("Pfad kopieren", async () =>
    {
        var text = string.Join('\n', Workspace.Selection.Select(e => e.Location?.ToString() ?? e.Name));
        if (text.Length == 0)
        {
            return;
        }

        var js = Services.GetService<IJSRuntime>();
        if (js is null)
        {
            Ui.Notify(text, NotificationLevel.Info);
            return;
        }

        try
        {
            await js.InvokeVoidAsync("navigator.clipboard.writeText", text).ConfigureAwait(false);
            Ui.Notify("Pfad in die Zwischenablage kopiert.", NotificationLevel.Success);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException)
        {
            Ui.Notify(text, NotificationLevel.Info);
        }
    });

    // Never lets an exception escape (circuit resilience): reports it as an error dialog instead.
    private async Task GuardAsync(string title, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // cancelled by the user
        }
        catch (Exception ex)
        {
            Log?.LogError(ex, "Action '{Title}' failed", title);
            await Ui.ShowErrorAsync(title + " fehlgeschlagen", ex.Message, ex.ToString()).ConfigureAwait(false);
        }
    }

    // Paths (and their entries) of the selectable files; missing/placeholder rows are skipped with a notice.
    private (List<string> Paths, List<FileEntry> Entries) CollectSelectionPaths()
    {
        var paths = new List<string>();
        var entries = new List<FileEntry>();
        var skipped = 0;
        foreach (var entry in Workspace.Selection)
        {
            if (entry.State is FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Placeholder || PathOf(entry) is not { } path)
            {
                skipped++;
                continue;
            }

            paths.Add(path);
            entries.Add(entry);
        }

        if (skipped > 0)
        {
            Ui.Notify($"{skipped} nicht verfügbare Datei(en) wurden übersprungen.", NotificationLevel.Warning);
        }

        return (paths, entries);
    }

    private async Task<bool> ConfirmDiscardFormAsync(string title, string message)
    {
        if (!Workspace.IsDirty)
        {
            return true;
        }

        var decision = await Ui.AskSaveDiscardCancelAsync(title, message).ConfigureAwait(false);
        return decision switch
        {
            DirtyDecision.Discard => true,
            DirtyDecision.Save => await SaveCoreAsync(askConfirmation: false).ConfigureAwait(false),
            _ => false,
        };
    }

    private async Task EnqueueAsync(string title, BatchKind kind, IReadOnlyList<string> paths,
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run, bool pathsChange = false)
    {
        var fileSet = Workspace.FileSet;
        var projectId = fileSet?.Kind == FileSetKind.Project ? fileSet.ProjectId : null;
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var job = Jobs.Enqueue(new JobRequest
        {
            Title = $"{title} ({paths.Count} {(paths.Count == 1 ? "Datei" : "Dateien")})",
            Kind = kind,
            Paths = paths,
            Run = run,
            Owner = owner,
            ProjectId = projectId,
        });

        Ui.Notify($"{title} gestartet (siehe Aufträge).", NotificationLevel.Info);
        WatchJob(job.Id, title, pathsChange);
    }

    private void WatchJob(Guid jobId, string title, bool pathsChange)
    {
        IDisposable? subscription = null;
        var done = 0;
        subscription = Jobs.Subscribe(snapshot =>
        {
            if (snapshot.Id != jobId || !snapshot.IsFinished || Interlocked.Exchange(ref done, 1) == 1)
            {
                return;
            }

            subscription?.Dispose();
            var files = snapshot.Result?.Files ?? snapshot.Results;
            var ok = files.Count(f => f.Status == OperationStatus.Success);
            var failed = files.Count(f => f.Status.IsFailure());
            Ui.Notify(snapshot.State == JobState.Failed
                    ? $"{title} fehlgeschlagen: {snapshot.Message}"
                    : snapshot.State == JobState.NeedsUserAction
                        ? $"{title}: Benutzeraktion nötig ({JobStateRules.OpenReviews(files)} brauchen eine Auswahl, siehe Aufträge)."
                        : $"{title} beendet: {ok} erfolgreich" + (failed > 0 ? $", {failed} fehlgeschlagen" : "") + ".",
                snapshot.State is JobState.Failed or JobState.NeedsUserAction || failed > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
            if (!pathsChange)
            {
                _ = ReloadQuietlyAsync();
            }
        });
        if (Jobs.Get(jobId) is { IsFinished: true })
        {
            subscription.Dispose();
        }
    }

    private async Task ReloadQuietlyAsync()
    {
        try
        {
            if (Workspace.Current is not null)
            {
                await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log?.LogDebug(ex, "Reload after job failed");
        }
    }
}
