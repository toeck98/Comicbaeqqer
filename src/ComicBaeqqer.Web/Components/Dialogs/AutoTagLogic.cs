using System.Text;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>Values of the auto-tag start dialog (spec 09 §6.1 and plan 05 "Suchbereich").</summary>
public sealed record AutoTagDialogValues
{
    /// <summary>"Save on low confidence match".</summary>
    public bool SaveOnLowConfidence { get; init; }

    /// <summary>"Don't use publication year in identification process".</summary>
    public bool DontUseYear { get; init; }

    /// <summary>"If no issue number, assume 1".</summary>
    public bool AssumeIssueOne { get; init; }

    /// <summary>"Ignore leading (sequence) numbers in filename".</summary>
    public bool IgnoreLeadingNumbers { get; init; }

    /// <summary>"Auto Imprint".</summary>
    public bool AutoImprint { get; init; }

    /// <summary>"Clear existing tags when downloading metadata" (initialised from the setting and honoured, GD-20).</summary>
    public bool ClearExisting { get; init; }

    /// <summary>"Split words in filenames" (experimental).</summary>
    public bool SplitWords { get; init; }

    /// <summary>"Specify series search for all selected archives".</summary>
    public bool SpecifySearch { get; init; }

    /// <summary>Series search string (only used when <see cref="SpecifySearch"/> is set and non-blank, GD-21).</summary>
    public string SearchString { get; init; } = "";

    /// <summary>Name match threshold 1-100 (Auto-Identify).</summary>
    public int Threshold { get; init; } = 91;

    /// <summary>Search scope (plan 05).</summary>
    public IdentificationScope Scope { get; init; } = IdentificationScope.Auto;

    /// <summary>"Nummer genügt": skip the cover check when exactly one issue number matches.</summary>
    public bool NumberSuffices { get; init; }

    /// <summary>"Cover mit allen Heften des Volumes vergleichen" when no issue number is known.</summary>
    public bool CompareAllCovers { get; init; }

    /// <summary>Volumes for the whole selection (scope FixedVolumes).</summary>
    public IReadOnlyList<ComicVineId> VolumeIds { get; init; } = [];

    /// <summary>Series name template (plan 09 section 9.2); null = settings value, empty = unchanged name.</summary>
    public string? SeriesNameTemplate { get; init; }

    /// <summary>Remembered per-folder series name templates (keyed by the folder location text).</summary>
    public IReadOnlyDictionary<string, string> FolderSeriesNameTemplates { get; init; } = new Dictionary<string, string>();

    /// <summary>Templates whose addition is stripped from series names before searching.</summary>
    public IReadOnlyList<string> SeriesNameStripTemplates { get; init; } = [];

    /// <summary>Volumes per folder (scope FixedVolumes), keyed by the folder location text.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ComicVineId>> FolderVolumeIds { get; init; } = new Dictionary<string, IReadOnlyList<ComicVineId>>();
}

/// <summary>Builds the immutable per-job options from the dialog values (spec 09 §6.2, §6.3 "Port requirements", plan 05).</summary>
public static class AutoTagOptionsBuilder
{
    /// <summary>Builds the options; the live settings are only read, never changed.</summary>
    public static AutoTagOptions Build(AppSettings settings, AutoTagDialogValues values)
    {
        var search = values.SpecifySearch ? values.SearchString.Trim() : "";
        var fixedScope = values.Scope == IdentificationScope.FixedVolumes;
        return new AutoTagOptions
        {
            SaveOnLowConfidence = values.SaveOnLowConfidence,
            ClearExistingTags = values.ClearExisting,
            AutoImprint = values.AutoImprint,
            SplitWords = values.SplitWords,
            Hints = new IdentificationHints
            {
                SeriesOverride = search.Length == 0 ? null : search, // GD-21: only when checked, trimmed; empty means no override
                UseYear = !values.DontUseYear,
                AssumeIssueOne = values.AssumeIssueOne,
                IgnoreLeadingNumbers = values.IgnoreLeadingNumbers,
            },
            SeriesMatchIdentifyThreshold = Math.Clamp(values.Threshold, 1, 100),
            UseFilename = settings.AutoTag.ParseFilenameWhenNoTags ? FilenameUse.WhenNoTags : FilenameUse.Never,
            PreferFilename = settings.AutoTag.PreferFilename,
            UseQuickTag = settings.AutoTag.UseQuickTag,
            Scope = values.Scope,
            VolumeIds = fixedScope ? [.. values.VolumeIds.Select(v => v.Id)] : [],
            FolderVolumeIds = fixedScope
                ? values.FolderVolumeIds.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => (IReadOnlyList<string>)[.. p.Value.Select(v => v.Id)])
                : new Dictionary<string, IReadOnlyList<string>>(),
            SeriesNameTemplate = values.SeriesNameTemplate,
            FolderSeriesNameTemplates = values.FolderSeriesNameTemplates,
            SeriesNameStripTemplates = values.SeriesNameStripTemplates,
            RequireCoverConfirmation = !values.NumberSuffices,
            CompareAllCoversWhenNoNumber = values.CompareAllCovers,
        };
    }

    /// <summary>
    /// Copy of the settings with the four values that become the defaults for the next run (spec 09 §5.5.1); auto imprint, split
    /// words, threshold and search string are NOT persisted.
    /// </summary>
    public static AppSettings WithPersistedDefaults(AppSettings settings, AutoTagOptions options)
    {
        var copy = settings.Clone();
        copy.AutoTag.SaveOnLowConfidence = options.SaveOnLowConfidence;
        copy.AutoTag.UseYearWhenIdentifying = options.Hints.UseYear;
        copy.AutoTag.AssumeIssueOne = options.Hints.AssumeIssueOne;
        copy.AutoTag.IgnoreLeadingNumbersInFilename = options.Hints.IgnoreLeadingNumbers;
        return copy;
    }
}

/// <summary>Scope keys of the remembered volume assignments (plan 05, IVolumeAssignmentStore).</summary>
public static class VolumeScopeKeys
{
    /// <summary>Folder key: the location text <c>Root:/relative/path</c> (the same form TaggingService.FolderVolumeIds uses).</summary>
    public static string Folder(Core.FileSystem.FileLocation folder) => folder.ToString();

    /// <summary>Project key.</summary>
    public static string Project(Guid projectId) => projectId.ToString("D");
}

/// <summary>Scope keys of the remembered series name templates are the same as <see cref="VolumeScopeKeys"/>.</summary>
public static class SeriesTemplatePersistence
{
    /// <summary>Stores the template of this run for the project (project view) or the current folder (explorer); blank deletes it.</summary>
    public static Task RememberAsync(Tagging.Services.ISeriesTemplateStore store, AutoTagOptions options, Core.FileSystem.FileLocation? currentFolder, Guid? projectId, CancellationToken cancellationToken)
    {
        if (projectId is { } project)
        {
            return store.SetAsync(Tagging.Volumes.VolumeAssignmentScope.Project, VolumeScopeKeys.Project(project), options.SeriesNameTemplate, cancellationToken);
        }

        return currentFolder is null
            ? Task.CompletedTask
            : store.SetAsync(Tagging.Volumes.VolumeAssignmentScope.Folder, VolumeScopeKeys.Folder(currentFolder), options.SeriesNameTemplate, cancellationToken);
    }
}

/// <summary>Counts of a finished auto-tag batch (spec 09 §5.6; GD-13, GD-14, GD-15).</summary>
public sealed record AutoTagSummary(int Success, int MultipleMatches, int LowConfidence, int NoMatch, int FetchFailed, int ReadFailed, int WriteFailed, int Skipped, int Cancelled, int Total)
{
    /// <summary>Number of results that can be reviewed manually.</summary>
    public int NeedsReview => MultipleMatches + LowConfidence;

    /// <summary>Counts the results by status.</summary>
    public static AutoTagSummary From(IEnumerable<FileResult> results)
    {
        var list = results.ToList();
        int Count(params OperationStatus[] statuses) => list.Count(r => statuses.Contains(r.Status));
        return new AutoTagSummary(
            Count(OperationStatus.Success),
            Count(OperationStatus.MultipleMatches),
            Count(OperationStatus.LowConfidence),
            Count(OperationStatus.NoMatch),
            Count(OperationStatus.FetchFailed, OperationStatus.RateLimited),
            Count(OperationStatus.ReadFailed),
            Count(OperationStatus.WriteFailed),
            Count(OperationStatus.Skipped, OperationStatus.Unsupported),
            Count(OperationStatus.Cancelled),
            list.Count);
    }

    /// <summary>German summary text; categories with zero entries are left out.</summary>
    public string ToText(string formatNames)
    {
        var text = new StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Tags ({formatNames}) wurden erfolgreich in {Success} Archiv(en) geschrieben.");
        void Line(string label, int count)
        {
            if (count > 0)
            {
                text.Append('\n').Append(label).Append(": ").Append(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        Line("Archive mit mehreren Treffern", MultipleMatches);
        Line("Archive mit einem oder mehreren Treffern geringer Übereinstimmung", LowConfidence);
        Line("Archive ohne Treffer", NoMatch);
        Line("Archive mit Abruffehlern", FetchFailed);
        Line("Archive mit Lesefehlern", ReadFailed);
        Line("Archive mit Schreibfehlern", WriteFailed);
        Line("Übersprungen (nicht beschreibbar oder nicht unterstützt)", Skipped);
        Line("Nicht verarbeitet (abgebrochen)", Cancelled);
        return text.ToString();
    }
}

/// <summary>Stores the volume assignments the user asked to remember (plan 05 "Gemerkte Zuordnungen").</summary>
public static class AutoTagPersistence
{
    /// <summary>
    /// Per-folder table entries are stored per folder; the volumes for the whole selection go to the project (project view) or to the
    /// current folder (explorer). Existing assignments are overwritten.
    /// </summary>
    public static async Task RememberVolumesAsync(Tagging.Volumes.IVolumeAssignmentStore store, AutoTagOptions options, Core.FileSystem.FileLocation? currentFolder, Guid? projectId, CancellationToken cancellationToken)
    {
        static IReadOnlyList<ComicVineId> ToIds(IEnumerable<string> ids) => [.. ids.Select(id => new ComicVineId(ComicVineIdKind.Volume, id))];

        foreach (var (folderKey, ids) in options.FolderVolumeIds)
        {
            if (ids.Count > 0)
            {
                await store.SetAsync(Tagging.Volumes.VolumeAssignmentScope.Folder, folderKey, ToIds(ids), cancellationToken).ConfigureAwait(false);
            }
        }

        if (options.VolumeIds.Count == 0)
        {
            return;
        }

        if (projectId is { } project)
        {
            await store.SetAsync(Tagging.Volumes.VolumeAssignmentScope.Project, VolumeScopeKeys.Project(project), ToIds(options.VolumeIds), cancellationToken).ConfigureAwait(false);
        }
        else if (currentFolder is not null)
        {
            await store.SetAsync(Tagging.Volumes.VolumeAssignmentScope.Folder, VolumeScopeKeys.Folder(currentFolder), ToIds(options.VolumeIds), cancellationToken).ConfigureAwait(false);
        }
    }
}
