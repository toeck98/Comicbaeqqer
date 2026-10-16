namespace ComicBaeqqer.Core.Filtering;

/// <summary>One credit (person + role) of a <see cref="FilterItem"/>.</summary>
/// <param name="Person">Person.</param>
/// <param name="Role">Role.</param>
public sealed record FilterCredit(string Person, string Role);

/// <summary>
/// The values of one file a <see cref="FilterExpression"/> is evaluated against (a flattened view of an index row; built from
/// the metadata index by module tagging-data). Null / empty values mean "not set".
/// </summary>
public sealed record FilterItem
{
    private static readonly IReadOnlyList<string> NoStrings = [];

    /// <summary>Series.</summary>
    public string? Series { get; init; }

    /// <summary>Issue number (numeric part).</summary>
    public double? Number { get; init; }

    /// <summary>Title.</summary>
    public string? Title { get; init; }

    /// <summary>Year.</summary>
    public int? Year { get; init; }

    /// <summary>Month (1-12).</summary>
    public int? Month { get; init; }

    /// <summary>Publisher.</summary>
    public string? Publisher { get; init; }

    /// <summary>Imprint.</summary>
    public string? Imprint { get; init; }

    /// <summary>Genres.</summary>
    public IReadOnlyList<string> Genres { get; init; } = NoStrings;

    /// <summary>Tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = NoStrings;

    /// <summary>Characters.</summary>
    public IReadOnlyList<string> Characters { get; init; } = NoStrings;

    /// <summary>Teams.</summary>
    public IReadOnlyList<string> Teams { get; init; } = NoStrings;

    /// <summary>Locations.</summary>
    public IReadOnlyList<string> Locations { get; init; } = NoStrings;

    /// <summary>Story arcs.</summary>
    public IReadOnlyList<string> StoryArcs { get; init; } = NoStrings;

    /// <summary>Credits.</summary>
    public IReadOnlyList<FilterCredit> Credits { get; init; } = [];

    /// <summary>Language.</summary>
    public string? Language { get; init; }

    /// <summary>Age rating.</summary>
    public string? AgeRating { get; init; }

    /// <summary>Comic format.</summary>
    public string? Format { get; init; }

    /// <summary>Page count.</summary>
    public int? PageCount { get; init; }

    /// <summary>File size in bytes.</summary>
    public long? FileSize { get; init; }

    /// <summary>Archive format name.</summary>
    public string? ArchiveFormat { get; init; }

    /// <summary>Has any metadata format.</summary>
    public bool HasComicInfo { get; init; }

    /// <summary>Has a source (Comic Vine) issue id.</summary>
    public bool HasSourceId { get; init; }

    /// <summary>Root name.</summary>
    public string? Root { get; init; }

    /// <summary>Root-relative path with '/'.</summary>
    public string? Path { get; init; }

    /// <summary>Last modified (UTC).</summary>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>Added (UTC).</summary>
    public DateTimeOffset? Added { get; init; }

    /// <summary>Status of the last action (OperationStatus name), if known.</summary>
    public string? LastStatus { get; init; }

    /// <summary>Read error text (null = readable).</summary>
    public string? ReadError { get; init; }

    /// <summary>Read-only (needs conversion to write).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Extension does not match the content.</summary>
    public bool ExtensionMismatch { get; init; }

    /// <summary>A page has type FrontCover.</summary>
    public bool HasFrontCover { get; init; }

    /// <summary>File name (last path segment).</summary>
    public string? FileName => Path is null ? null : Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>Extension without dot, lower case (null when there is none).</summary>
    public string? Extension
    {
        get
        {
            var name = FileName;
            var dot = name?.LastIndexOf('.') ?? -1;
            return name is null || dot < 0 || dot == name.Length - 1 ? null : name[(dot + 1)..].ToLowerInvariant();
        }
    }
}
