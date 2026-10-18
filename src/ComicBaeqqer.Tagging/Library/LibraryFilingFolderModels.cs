using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>Filing mode (plan 11 11.3).</summary>
public enum FilingMode
{
    /// <summary>Every file is filed on its own by the filing template (optionally into a series folder).</summary>
    Files,

    /// <summary>The whole source folder with all its content is taken along.</summary>
    WholeFolder,
}

/// <summary>What happens with the source when a whole folder is filed.</summary>
public enum FolderTransfer
{
    /// <summary>Move (cross volume: copy, verify, remove the source).</summary>
    Move,

    /// <summary>Copy with size and checksum verification; the source stays.</summary>
    Copy,
}

/// <summary>Options of the filing mode (plan 11 11.3); part of <see cref="FilingRequest"/>. The defaults are the behaviour before plan 11.</summary>
public sealed record LibraryFilingOptions
{
    /// <summary>The mode.</summary>
    public FilingMode Mode { get; init; } = FilingMode.Files;

    /// <summary>Mode <see cref="FilingMode.Files"/>: file into a series folder of the target folder (created when missing, an existing one is merged case-insensitively). Only applies when the filing template has no folder part.</summary>
    public bool CreateSeriesFolder { get; init; }

    /// <summary>Template of the series folder (same variables as the rename template).</summary>
    public string SeriesFolderTemplate { get; init; } = "{series}";

    /// <summary>Mode <see cref="FilingMode.WholeFolder"/>: move or copy.</summary>
    public FolderTransfer FolderTransfer { get; init; } = FolderTransfer.Move;

    /// <summary>Mode <see cref="FilingMode.WholeFolder"/>: name the folder in the library by <see cref="SeriesFolderTemplate"/> (default: keep the name).</summary>
    public bool RenameFolderByTemplate { get; init; }

    /// <summary>Mode <see cref="FilingMode.WholeFolder"/>: patterns (<c>*</c>, <c>?</c>) of entries that are not taken along (default none).</summary>
    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];

    /// <summary>
    /// Mode <see cref="FilingMode.WholeFolder"/>: source folders for which the user chose "only the selected files": they are filed as
    /// single files. Folders of the files (and the folders passed in <see cref="SourceFolders"/>) that are not listed here are taken along whole.
    /// </summary>
    public IReadOnlyList<string> OnlySelectedFolders { get; init; } = [];

    /// <summary>Mode <see cref="FilingMode.WholeFolder"/>: the source folders; null/empty = the folders of the paths of the request.</summary>
    public IReadOnlyList<string>? SourceFolders { get; init; }

    /// <summary>Answers to similar-folder suggestions: proposed (new) folder (full path) to the existing folder (full path) to use instead. No entry = create the new folder.</summary>
    public IReadOnlyDictionary<string, string>? SimilarChoices { get; init; }

    /// <summary>Options from the settings with the mode of the entry point.</summary>
    public static LibraryFilingOptions FromSettings(LibrarySettings library, bool folderEntry)
    {
        ArgumentNullException.ThrowIfNull(library);
        var mode = FilingModeIds.Normalize(folderEntry ? library.DefaultModeForFolder : library.DefaultModeForFiles, folderEntry ? FilingModeIds.Folder : FilingModeIds.Files);
        return new LibraryFilingOptions
        {
            Mode = mode == FilingModeIds.Folder ? FilingMode.WholeFolder : FilingMode.Files,
            CreateSeriesFolder = library.CreateSeriesFolder,
            SeriesFolderTemplate = string.IsNullOrWhiteSpace(library.SeriesFolderTemplate) ? "{series}" : library.SeriesFolderTemplate,
            FolderTransfer = FolderTransferIds.Normalize(library.FolderTransfer) == FolderTransferIds.Copy ? FolderTransfer.Copy : FolderTransfer.Move,
            RenameFolderByTemplate = library.RenameFolderByTemplate,
            ExcludePatterns = [.. library.ExcludePatterns ?? []],
        };
    }
}

/// <summary>Kind of an entry of a folder plan.</summary>
public enum FolderEntryKind
{
    /// <summary>A comic archive.</summary>
    Comic,

    /// <summary>An image (cover ...).</summary>
    Image,

    /// <summary>A text or data file (.txt, .nfo, .json, .xml ...).</summary>
    Text,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>Codes of <see cref="FolderEntry.SkipCode"/> and <see cref="FolderSkipped.Code"/>.</summary>
public static class FolderSkipCodes
{
    /// <summary>Matches an exclude pattern.</summary>
    public const string Excluded = "excluded";

    /// <summary>A symbolic link / reparse point: never followed.</summary>
    public const string Link = "link";

    /// <summary>The folder or file cannot be read (access denied ...).</summary>
    public const string Unreadable = "unreadable";

    /// <summary>The name or path cannot be used at the target (device name, too long, ...).</summary>
    public const string BadTarget = "bad-target";
}

/// <summary>One file of a folder plan.</summary>
public sealed record FolderEntry
{
    /// <summary>Absolute source path.</summary>
    public required string Source { get; init; }

    /// <summary>Path relative to the source folder, '/' separated.</summary>
    public required string Relative { get; init; }

    /// <summary>Kind.</summary>
    public FolderEntryKind Kind { get; init; } = FolderEntryKind.Other;

    /// <summary>Size in bytes.</summary>
    public long Size { get; init; }

    /// <summary>True when the entry is taken along (excluded, skipped and not ready entries start deselected).</summary>
    public bool Selected { get; init; }

    /// <summary>Why the entry is not taken along from the start (one of <see cref="FolderSkipCodes"/>), null otherwise.</summary>
    public string? SkipCode { get; init; }

    /// <summary>English text of the skip reason or error.</summary>
    public string? Error { get; init; }

    /// <summary>Absolute target path, null if it cannot be determined.</summary>
    public string? Target { get; init; }

    /// <summary>State of the target.</summary>
    public FilingConflict Conflict { get; init; }

    /// <summary>Chosen resolution when <see cref="Conflict"/> is not None (default skip).</summary>
    public FilingResolution Resolution { get; init; } = FilingResolution.Skip;

    /// <summary>Comics: all required fields are present (other kinds: always true).</summary>
    public bool Ready { get; init; } = true;

    /// <summary>Comics: required fields that are missing.</summary>
    public IReadOnlyList<string> MissingFields { get; init; } = [];

    /// <summary>True when the entry can be executed at all.</summary>
    public bool CanRun => SkipCode is null && Error is null && Target is not null;
}

/// <summary>A sub folder (or file) that is not taken along, with the reason.</summary>
/// <param name="Relative">Path relative to the source folder.</param>
/// <param name="Code">One of <see cref="FolderSkipCodes"/>.</param>
/// <param name="Message">English text.</param>
public sealed record FolderSkipped(string Relative, string Code, string Message);

/// <summary>The plan for one source folder that is taken along whole (plan 11 11.3).</summary>
public sealed record FolderPlan
{
    /// <summary>Absolute source folder.</summary>
    public required string Source { get; init; }

    /// <summary>True when the folder is taken along at all (a folder with an error or without any selected entry is not).</summary>
    public bool Selected { get; init; } = true;

    /// <summary>Library category (see LibraryCategories); empty when undecided.</summary>
    public string Category { get; init; } = LibraryCategories.Comic;

    /// <summary>True when no library could be determined (the user must choose one).</summary>
    public bool Undecided { get; init; }

    /// <summary>Where the category came from.</summary>
    public LibrarySource CategorySource { get; init; } = LibrarySource.Field;

    /// <summary>Series name of the folder (representative comic), empty if unknown.</summary>
    public string Series { get; init; } = "";

    /// <summary>Absolute target folder in the library (null if it cannot be determined, see <see cref="Error"/>).</summary>
    public string? Target { get; init; }

    /// <summary>The target folder already exists: the content is merged.</summary>
    public bool TargetExists { get; init; }

    /// <summary>Move or copy.</summary>
    public FolderTransfer Transfer { get; init; } = FolderTransfer.Move;

    /// <summary>All files of the folder tree.</summary>
    public IReadOnlyList<FolderEntry> Entries { get; init; } = [];

    /// <summary>Sub folders (relative, '/' separated, parents before children) that are recreated in the target.</summary>
    public IReadOnlyList<string> SubFolders { get; init; } = [];

    /// <summary>Sub folders that are not taken along (links, unreadable, excluded).</summary>
    public IReadOnlyList<FolderSkipped> SkippedFolders { get; init; } = [];

    /// <summary>Warnings (field contradicts folder, name too long ...).</summary>
    public IReadOnlyList<FilingWarning> Warnings { get; init; } = [];

    /// <summary>Why the folder cannot be filed (English); null if it can.</summary>
    public string? Error { get; init; }

    /// <summary>Number of comics NOT in the selection of the user but in the folder (offer "only the selected files" / "whole folder").</summary>
    public int ExtraFiles { get; init; }

    /// <summary>Size of the files that are not part of the selection of the user (see <see cref="ExtraFiles"/>).</summary>
    public long ExtraBytes { get; init; }

    /// <summary>True when the folder can be executed at all.</summary>
    public bool CanRun => Error is null && Target is not null && !Undecided;

    /// <summary>Entries that will be taken along.</summary>
    public IEnumerable<FolderEntry> SelectedEntries => Selected && CanRun ? Entries.Where(e => e.Selected && e.CanRun) : [];

    /// <summary>Number of comics in the folder tree.</summary>
    public int ComicCount => Entries.Count(e => e.Kind == FolderEntryKind.Comic);

    /// <summary>Comics that are not ready.</summary>
    public int NotReadyComics => Entries.Count(e => e.Kind == FolderEntryKind.Comic && !e.Ready);

    /// <summary>Comics that stay behind (not selected).</summary>
    public int ComicsLeftBehind => Entries.Count(e => e.Kind == FolderEntryKind.Comic && !e.Selected);

    /// <summary>Number of other files of a kind.</summary>
    public int Count(FolderEntryKind kind) => Entries.Count(e => e.Kind == kind);

    /// <summary>Total size of all entries in bytes.</summary>
    public long TotalBytes => Entries.Sum(e => e.Size);

    /// <summary>Size of the selected entries in bytes.</summary>
    public long SelectedBytes => SelectedEntries.Sum(e => e.Size);
}

/// <summary>An existing folder next to the proposed series folder that looks similar (never used automatically).</summary>
/// <param name="Proposed">The folder that would be created (full path).</param>
/// <param name="Existing">Similar existing folders (full paths).</param>
/// <param name="Chosen">The existing folder the user chose to use instead (null = create the new one).</param>
/// <param name="Files">Number of files / folders that would go into it.</param>
public sealed record SimilarFolderSuggestion(string Proposed, IReadOnlyList<string> Existing, string? Chosen, int Files);

/// <summary>Per folder result of a run with whole folders.</summary>
/// <param name="Source">Source folder.</param>
/// <param name="Target">Target folder.</param>
/// <param name="Transfer">Move or copy.</param>
/// <param name="Done">Files moved or copied.</param>
/// <param name="Skipped">Files skipped (conflicts, duplicates, not selected).</param>
/// <param name="Failed">Files that failed.</param>
/// <param name="LeftBehind">Files that still are in the source folder (move) or stay (copy: all).</param>
/// <param name="SourceRemoved">The emptied source folder was removed.</param>
/// <param name="Bytes">Bytes transferred.</param>
public sealed record FolderRunSummary(string Source, string Target, FolderTransfer Transfer, int Done, int Skipped, int Failed, int LeftBehind, bool SourceRemoved, long Bytes);
