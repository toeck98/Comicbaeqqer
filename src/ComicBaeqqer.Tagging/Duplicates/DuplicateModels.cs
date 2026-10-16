using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>Detection levels of the duplicate finder (docs/plans/07 section 7.11); individually switchable.</summary>
[Flags]
public enum DuplicateLevel
{
    None = 0,

    /// <summary>Level 1: byte identical files (same file hash).</summary>
    IdenticalFile = 1,

    /// <summary>Level 2: all pages have the same hashes in the same order (other container, other compression, other name).</summary>
    SamePages = 2,

    /// <summary>Level 3: same issue (same Comic Vine id, or same series + number + year), also for different scans.</summary>
    SameIssue = 4,

    /// <summary>Level 4: cover hash distance below a threshold (slow, only on request).</summary>
    SameCover = 8,
}

/// <summary>Configurable weights of the "keep" recommendation (0 disables a criterion).</summary>
public sealed record DuplicateWeights
{
    public double Pages { get; init; } = 4;

    public double Resolution { get; init; } = 3;

    public double TagQuality { get; init; } = 3;

    public double WritableFormat { get; init; } = 2;

    public double Size { get; init; } = 1;

    public double IssueId { get; init; } = 1;

    public double Newer { get; init; } = 0.5;
}

/// <summary>Why a member was recommended (the UI translates these codes).</summary>
public enum DuplicateReason
{
    MorePages,

    HigherResolution,

    BetterTags,

    WritableFormat,

    LargerFile,

    HasIssueId,

    Newer,
}

/// <summary>Search options.</summary>
public sealed record DuplicateOptions
{
    /// <summary>Enabled levels; the (slow) cover level is off by default.</summary>
    public DuplicateLevel Levels { get; init; } = DuplicateLevel.IdenticalFile | DuplicateLevel.SamePages | DuplicateLevel.SameIssue;

    /// <summary>Maximum Hamming distance (per hash: average, difference and perceptual hash) of two cover hashes for level 4.</summary>
    public int CoverDistance { get; init; } = 4;

    /// <summary>Parallel file reads (hashing, fingerprints); throttled, the search is CPU and IO heavy.</summary>
    public int MaxParallelism { get; init; } = 2;

    /// <summary>Weights of the recommendation.</summary>
    public DuplicateWeights Weights { get; init; } = new();

    /// <summary>Show groups whose pairs were all marked "not a duplicate" (for the ignore list management).</summary>
    public bool IncludeIgnored { get; init; }
}

/// <summary>Fields shown side by side; used to highlight differences.</summary>
public enum DuplicateField
{
    Folder,

    Name,

    Format,

    Size,

    Pages,

    Resolution,

    TagQuality,

    Modified,

    ReadOnly,
}

/// <summary>One file of a duplicate group with everything the side by side view shows.</summary>
public sealed record DuplicateMember
{
    public required FileLocation Location { get; init; }

    public required string FullPath { get; init; }

    public ArchiveFormat Format { get; init; }

    public string FormatName { get; init; } = "";

    public long SizeBytes { get; init; }

    public int? PageCount { get; init; }

    /// <summary>Size of the first page (the cover); null when it could not be read.</summary>
    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary>Share of filled tag fields, 0..1.</summary>
    public double TagCompleteness { get; init; }

    public bool HasIssueId { get; init; }

    public DateTimeOffset ModifiedUtc { get; init; }

    /// <summary>True when the file cannot be written or removed (read-only share, read-only archive format, ...).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>True when the file lies in a root where it can be moved to the trash.</summary>
    public bool CanRemove { get; init; }

    public string? Series { get; init; }

    public string? Issue { get; init; }

    public int? Year { get; init; }

    public double Score { get; init; }

    public bool Recommended { get; init; }

    public IReadOnlyList<DuplicateReason> Reasons { get; init; } = [];

    public long Pixels => Width is { } w && Height is { } h ? (long)w * h : 0;

    public string Folder => Location.Parent?.RelativePath ?? "";
}

/// <summary>A group of duplicate files with the evidence that joined them.</summary>
public sealed record DuplicateGroup
{
    /// <summary>Stable key (hash of the sorted member paths) used by the UI and the ignore list.</summary>
    public required string Key { get; init; }

    public required IReadOnlyList<DuplicateMember> Members { get; init; }

    /// <summary>Levels that linked members of this group.</summary>
    public DuplicateLevel Levels { get; init; }

    /// <summary>Certainty 0..1: the weakest link inside the group.</summary>
    public double Confidence { get; init; }

    /// <summary>Fields whose values differ between members (highlighted in the UI).</summary>
    public IReadOnlySet<DuplicateField> Differences { get; init; } = new HashSet<DuplicateField>();

    public DuplicateMember? Recommended => Members.FirstOrDefault(m => m.Recommended);
}

/// <summary>Progress of a search; <see cref="Groups"/> carries the groups found so far (progressive results).</summary>
public sealed record DuplicateProgress(string Phase, int Done, int Total, IReadOnlyList<DuplicateGroup>? Groups = null);

/// <summary>Result of a search; partial (<see cref="Cancelled"/>) when the search was cancelled.</summary>
public sealed record DuplicateSearchResult(IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<FileResult> Failures, int FilesExamined, bool Cancelled);

/// <summary>A pair marked "not a duplicate".</summary>
public sealed record DuplicateIgnore(long Id, FileLocation A, FileLocation B, DateTimeOffset CreatedUtc, string User);

/// <summary>Planned removal of one file.</summary>
public sealed record DuplicateRemovalItem(string Path, bool Allowed, string? Reason, long SizeBytes);

/// <summary>Preview of "keep one, move the others to the trash" for the confirmation dialog.</summary>
public sealed record DuplicateRemovalPlan(string KeepPath, IReadOnlyList<DuplicateRemovalItem> Items, long TrashBytes, bool TrashFits, string? Problem)
{
    public bool CanExecute => Problem is null && TrashFits && Items.Any(i => i.Allowed);
}

/// <summary>One value taken over from a removed file into the kept file.</summary>
public sealed record TagTakeOverSelection(MetadataField Field, string SourcePath);

/// <summary>A source of a missing value.</summary>
public sealed record TagTakeOverCandidate(string SourcePath, string Value);

/// <summary>One field that is empty in the kept file but filled in removed files (preview, selectable per field).</summary>
public sealed record TagTakeOverField(MetadataField Field, string Label, IReadOnlyList<TagTakeOverCandidate> Candidates)
{
    /// <summary>The first candidate; the default selection.</summary>
    public TagTakeOverCandidate Default => Candidates[0];
}

/// <summary>Preview of the tags that can be taken over.</summary>
public sealed record TagTakeOverPreview(string KeepPath, IReadOnlyList<TagTakeOverField> Fields, IReadOnlyList<FileResult> Failures);

/// <summary>Request of one group: keep a file, move the others to the trash, optionally take over tags first.</summary>
public sealed record DuplicateRemovalRequest(string KeepPath, IReadOnlyList<string> RemovePaths, IReadOnlyList<TagTakeOverSelection>? TagTakeOver = null);

/// <summary>Result of a removal job (one change log job id, one result per file).</summary>
public sealed record DuplicateRemovalResult(Guid JobId, IReadOnlyList<FileResult> Files, bool Cancelled)
{
    public int Removed => Files.Count(f => f.Status == OperationStatus.Success && f.Detail == "trashed");
}
