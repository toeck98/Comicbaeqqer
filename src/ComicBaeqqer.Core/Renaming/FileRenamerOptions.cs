namespace ComicBaeqqer.Core.Renaming;

/// <summary>File name sanitising platform (pathvalidate platform, spec 07 §1.6/§1.9).</summary>
public enum RenamePlatform
{
    /// <summary>The server's OS rules (setting strict_filenames = false).</summary>
    Auto,

    /// <summary>Valid on every OS (Windows rules + Linux rules; setting strict_filenames = true). "Strict".</summary>
    Universal,

    /// <summary>Windows rules (tests).</summary>
    Windows,

    /// <summary>Linux/POSIX rules (tests).</summary>
    Linux,

    /// <summary>macOS rules (tests).</summary>
    MacOS,
}

/// <summary>One character replacement (Python <c>Replacement(find, replce, strict_only)</c>, spec 07 §1.3). Empty <see cref="Find"/> = no-op.</summary>
/// <param name="Find">Text to find (ordinal, replace all).</param>
/// <param name="Replace">Replacement text.</param>
/// <param name="StrictOnly">Only applied on strict platforms (Windows/Universal).</param>
public sealed record Replacement(string Find, string Replace, bool StrictOnly);

/// <summary>Replacement tables (spec 07 §1.3). Applied in list order, only with smart cleanup.</summary>
public sealed record Replacements
{
    /// <summary>Applied to literal template text.</summary>
    public IReadOnlyList<Replacement> LiteralText { get; init; } = [];

    /// <summary>Applied to formatted field values.</summary>
    public IReadOnlyList<Replacement> FormatValue { get; init; } = [];

    /// <summary><c>DEFAULT_REPLACEMENTS</c> (spec 07 §1.3; the dead "//" entry kept for fidelity).</summary>
    public static Replacements Default { get; } = new()
    {
        LiteralText =
        [
            new(": ", " - ", true),
            new(":", "-", true),
        ],
        FormatValue =
        [
            new(": ", " - ", true),
            new(":", "-", true),
            new("/", "-", false),
            new("//", "--", false),
            new("\\", "-", true),
        ],
    };
}

/// <summary>Renamer options (settings group "File Rename", spec 07 §7.3.9 + port additions).</summary>
public sealed record FileRenamerOptions
{
    /// <summary>Template, default <c>"{series} #{issue} ({year})"</c>.</summary>
    public string Template { get; init; } = "{series} #{issue} ({year})";

    /// <summary>Zero padding of {issue} (0..10).</summary>
    public int IssueZeroPadding { get; init; } = 3;

    /// <summary>Smart cleanup of dangling literal text/punctuation (spec 07 §1.7).</summary>
    public bool SmartCleanup { get; init; } = true;

    /// <summary>Keep directory components of the template (move into sub folders).</summary>
    public bool Move { get; init; }

    /// <summary>Keep the original file name, only move into the templated directory.</summary>
    public bool MoveOnly { get; init; }

    /// <summary>Sanitising platform.</summary>
    public RenamePlatform Platform { get; init; } = RenamePlatform.Auto;

    /// <summary>Replacement tables.</summary>
    public Replacements Replacements { get; init; } = Replacements.Default;

    /// <summary>Culture for {month_name}/{month_abbr} ("" = invariant/English).</summary>
    public string Culture { get; init; } = "";
}
