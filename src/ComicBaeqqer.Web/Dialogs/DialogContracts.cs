using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Web.Dialogs;

/// <summary>
/// Request/result types of the typed dialogs (FROZEN shared contract). Every dialog component has
/// <c>[CascadingParameter] IMudDialogInstance MudDialog</c> and <c>[Parameter] TRequest Request</c> and closes with
/// <c>MudDialog.Close(DialogResult.Ok(result))</c> or <c>MudDialog.Cancel()</c>. Opened only through IDialogLauncher.
/// </summary>
/// <param name="SeriesName">Series name to search (trimmed, non-empty unless a volume/issue id is entered in the dialog).</param>
/// <param name="IssueNumber">Issue number from the form (may be empty unless AutoIdentify).</param>
/// <param name="Year">Year from the form.</param>
/// <param name="IssueCount">Issue count from the form.</param>
/// <param name="Literal">Literal search.</param>
/// <param name="AutoIdentify">Start "Auto-Identify" immediately (spec 09 §1.10).</param>
/// <param name="ArchivePath">Current comic (cover comparison / auto-identify), null if none.</param>
/// <param name="CurrentMetadata">Copy of the form metadata (search terms only).</param>
public sealed record OnlineSearchRequest(string SeriesName, string? IssueNumber, int? Year, int? IssueCount, bool Literal, bool AutoIdentify, string? ArchivePath, GenericMetadata? CurrentMetadata)
{
    /// <summary>
    /// "Volume suchen …" from the auto-tag dialog (plan 05): the flow ends after the series (volume) is chosen; the result has
    /// <see cref="OnlineSearchResult.IssueId"/> = null and IssueNumber = "". Default false (normal series -> issue flow).
    /// </summary>
    public bool SeriesOnly { get; init; }
}

/// <summary>Chosen online issue (spec 09 §1 flow result {seriesId, issueId, issueNumber}).</summary>
/// <param name="SourceId">Source id.</param>
/// <param name="SeriesId">Series id.</param>
/// <param name="IssueId">Issue id (GD-05: always set when an issue was chosen).</param>
/// <param name="IssueNumber">Issue number.</param>
public sealed record OnlineSearchResult(string SourceId, string SeriesId, string? IssueId, string IssueNumber)
{
    /// <summary>As match reference for ITaggingService.</summary>
    public OnlineMatchRef ToMatchRef() => new(SourceId, IssueId, SeriesId, IssueNumber);
}

/// <summary>Issue selection request (spec 09 §2).</summary>
/// <param name="SourceId">Source id.</param>
/// <param name="Series">Series.</param>
/// <param name="IssueNumber">Number to preselect (gui-dialogs-issue-preselect.json).</param>
/// <param name="ArchivePath">Archive the issue is chosen for (plan 15 15.4 (9)): enables the cover comparison in the dialog; null = no comparison.</param>
public sealed record IssueSelectionRequest(string SourceId, ComicSeries Series, string? IssueNumber, string? ArchivePath = null);

/// <summary>Issue selection result.</summary>
/// <param name="IssueId">Issue id.</param>
/// <param name="IssueNumber">Issue number.</param>
public sealed record IssueSelectionResult(string IssueId, string IssueNumber);

/// <summary>Match selection request (spec 09 §3).</summary>
/// <param name="ArchivePath">Comic (cover on the left).</param>
/// <param name="Candidates">Candidates.</param>
public sealed record MatchSelectionRequest(string? ArchivePath, IReadOnlyList<IssueResult> Candidates);

/// <summary>Auto-tag start dialog request (spec 09 §6, plan 05 "Suchbereich").</summary>
/// <param name="FileCount">Number of selected files.</param>
/// <param name="WriteFormatNames">Names of the write formats (message text).</param>
/// <param name="Folders">Distinct folders of the selection (per-folder volume table, plan 05).</param>
/// <param name="CurrentFolder">Explorer folder ("Für diesen Ordner merken"), null in projects.</param>
/// <param name="ProjectId">Project ("Für dieses Projekt merken"), null in the explorer.</param>
/// <param name="HasGeneralFiles">True if the selection holds files of general download folders or outside every download folder (plan 11 11.1): with the library switch on, the dialog then asks "Bibliothek für allgemeine Dateien".</param>
public sealed record AutoTagStartRequest(int FileCount, string WriteFormatNames, IReadOnlyList<FileLocation> Folders, FileLocation? CurrentFolder, Guid? ProjectId, bool HasGeneralFiles = false);

/// <summary>Auto-tag start dialog result.</summary>
/// <param name="Options">Per-file options incl. scope and volume ids.</param>
/// <param name="RememberVolumes">Store the volume ids for the folder/project (IVolumeAssignmentStore).</param>
/// <param name="RememberSeriesTemplate">Store the series name template (<c>Options.SeriesNameTemplate</c>) for the folder/project (ISeriesTemplateStore).</param>
/// <param name="MoveToLibrary">Switch "Nach Auto-Tag in Bibliothek verschieben" (plan 09 9.1): file the successfully tagged, ready files into the library.</param>
/// <param name="GeneralChoice">Choice for general files for this run only (plan 11 11.1; "comic", "manga", "field" or "" = do not move them).</param>
/// <param name="SortIntoFolders">Switch "Nach Auto-Tag in Ordner einsortieren" (plan 14 14.3): sort the successfully tagged files that were not filed into the library into folders by their tags.</param>
/// <param name="RemoveFromList">Switch "Archive nach Erfolg aus Liste entfernen" (plan 15 13): successfully tagged archives disappear from the file list (the files stay on disk).</param>
public sealed record AutoTagStartResult(AutoTagOptions Options, bool RememberVolumes, bool RememberSeriesTemplate = false, bool MoveToLibrary = false, string GeneralChoice = "", bool SortIntoFolders = false, bool RemoveFromList = false);

/// <summary>Auto-tag review request (spec 09 §9): results with LowConfidence / MultipleMatches.</summary>
/// <param name="Items">Results to review (path kept in each result).</param>
/// <param name="ClearTags">"Clear existing tags" of the auto-tag run these results come from (start dialog, plan 15 13); null = take the setting.</param>
/// <param name="AutoImprint">"Auto imprint" of the auto-tag run; null = take the setting.</param>
public sealed record AutoTagReviewRequest(IReadOnlyList<AutoTagFileResult> Items, bool? ClearTags = null, bool? AutoImprint = null)
{
    /// <summary>
    /// Hands a choice to the caller, which writes it in the foreground lane (plan 15 15.3). Returns at once; the task completes with the
    /// result of the write (never waits for the dialog). Null = the dialog writes the choice itself (headless/tests).
    /// </summary>
    public Func<AutoTagReviewChoice, Task<FileResult>>? Write { get; init; }

    /// <summary>Called when the user deliberately skips a file (counts as resolved, plan 15 15.1); null = nobody listens.</summary>
    public Action<string>? Skipped { get; init; }
}

/// <summary>One choice of the review dialog: the candidate the user picked for a file.</summary>
/// <param name="Item">The reviewed result (path, source id, series name template).</param>
/// <param name="Match">The chosen issue.</param>
/// <param name="ClearTags">"Clear existing tags" as set in the dialog.</param>
/// <param name="AutoImprint">"Auto imprint" as set in the dialog.</param>
public sealed record AutoTagReviewChoice(AutoTagFileResult Item, OnlineMatchRef Match, bool ClearTags, bool AutoImprint);

/// <summary>Auto-tag review result.</summary>
/// <param name="Results">Results of the matches written in the dialog (only verified writes are Success, GD-29).</param>
/// <param name="SkippedPaths">Paths the user deliberately skipped in the dialog (count as resolved, plan 15 15.1); null = none.</param>
public sealed record AutoTagReviewResult(IReadOnlyList<AutoTagFileResult> Results, IReadOnlyList<string>? SkippedPaths = null);

/// <summary>Rename preview request (spec 09 §10).</summary>
/// <param name="Paths">Selected files.</param>
public sealed record RenamePreviewRequest(IReadOnlyList<string> Paths);

/// <summary>Rename preview dialog result: the approved preview (executed exactly, GD-30).</summary>
/// <param name="Preview">Approved preview.</param>
/// <param name="Options">Options used for the preview.</param>
public sealed record RenamePreviewResult(RenamePreview Preview, RenameBatchOptions Options);

/// <summary>Convert/export dialog request (spec 08 §8, plan 01).</summary>
/// <param name="Count">Number of selected files that will be converted.</param>
/// <param name="WrongExtensionCount">Files already in the target format but with a wrong extension (#820).</param>
/// <param name="ReadOnlyRootCount">Files in read-only roots (target folder must be chosen).</param>
public sealed record ConvertDialogRequest(int Count, int WrongExtensionCount, int ReadOnlyRootCount);

/// <summary>Convert/export dialog result.</summary>
/// <param name="Options">Converter options (target format, conflict policy, delete original, target folder).</param>
public sealed record ConvertDialogResult(ArchiveConversionOptions Options);

/// <summary>"Datei konvertieren?" when tags must be written into RAR/CBR (plan 01 "Schreiben in CBR").</summary>
/// <param name="FileNames">Affected file names.</param>
/// <param name="DefaultTarget">Default target format (settings).</param>
/// <param name="DeleteOriginalDefault">Default of "Original löschen" (settings).</param>
public sealed record ConversionConfirmRequest(IReadOnlyList<string> FileNames, ConversionTargetFormat DefaultTarget, bool DeleteOriginalDefault);

/// <summary>Confirmed conversion.</summary>
/// <param name="Target">Target format.</param>
/// <param name="DeleteOriginal">Delete the original after verification.</param>
public sealed record ConversionConfirmResult(ConversionTargetFormat Target, bool DeleteOriginal);

/// <summary>Credit editor request (spec 08 §7).</summary>
/// <param name="Title">"Neue Mitwirkende" / "Mitwirkende bearbeiten".</param>
/// <param name="Credit">Credit to edit (copy) or null for a new one.</param>
/// <param name="WriteFormats">Selected write formats (role support hint).</param>
public sealed record CreditEditorRequest(string Title, Credit? Credit, IReadOnlyList<string> WriteFormats);

/// <summary>Target folder picker request (plan 02: only for target folders – export, move on rename).</summary>
/// <param name="Title">Dialog title.</param>
/// <param name="StartFolder">Start folder, null = first root.</param>
/// <param name="RequireWritable">Only writable roots selectable.</param>
public sealed record FolderPickerRequest(string Title, FileLocation? StartFolder, bool RequireWritable);

/// <summary>Folder picker result.</summary>
/// <param name="Folder">Chosen folder.</param>
public sealed record FolderPickerResult(FileLocation Folder);

/// <summary>"Zu Projekt hinzufügen …" request (plan 03).</summary>
/// <param name="FileCount">Number of selected files (folders are expanded by the caller).</param>
public sealed record AddToProjectRequest(int FileCount);

/// <summary>Chosen (or newly created) target project.</summary>
/// <param name="ProjectId">Project.</param>
/// <param name="SetAsActiveTarget">Use as active target for Ctrl+P.</param>
public sealed record AddToProjectResult(Guid ProjectId, bool SetAsActiveTarget);

/// <summary>"Leseliste importieren …" request (plan 03, last feature).</summary>
/// <param name="DefaultRootNames">Roots searched by default (all).</param>
public sealed record ImportReadingListRequest(IReadOnlyList<string> DefaultRootNames);

/// <summary>Created project.</summary>
/// <param name="ProjectId">Project created from the reading list.</param>
public sealed record ImportReadingListResult(Guid ProjectId);

/// <summary>Bulk edit preview request (plan 04 "Vorschau").</summary>
/// <param name="Files">Files in list order.</param>
/// <param name="Spec">Spec from the bulk editor.</param>
/// <param name="Context">Tagging context (formats, settings snapshot, conversion permission).</param>
public sealed record BulkEditPreviewRequest(IReadOnlyList<BulkEditTarget> Files, BulkEditSpec Spec, TaggingContext Context);

/// <summary>Approved bulk edit.</summary>
/// <param name="Spec">Spec (counter order possibly changed in the preview).</param>
/// <param name="Files">Files in the (possibly re-sorted) order.</param>
/// <param name="ExcludedPaths">Files unchecked in the preview.</param>
public sealed record BulkEditPreviewResult(BulkEditSpec Spec, IReadOnlyList<BulkEditTarget> Files, IReadOnlyCollection<string> ExcludedPaths);
