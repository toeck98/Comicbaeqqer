using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Cbl;

/// <summary>"CBL transform" switches (settings group Metadata Options, spec 07 §7.3.8; all default false).</summary>
public sealed record CblOptions
{
    /// <summary>Promote a lone writer/artist credit to primary; a lone penciller additionally becomes "Artist" (primary).</summary>
    public bool AssumeLoneCreditIsPrimary { get; init; }

    /// <summary>Copy characters to Tags.</summary>
    public bool CopyCharactersToTags { get; init; }

    /// <summary>Copy teams to Tags.</summary>
    public bool CopyTeamsToTags { get; init; }

    /// <summary>Copy locations to Tags.</summary>
    public bool CopyLocationsToTags { get; init; }

    /// <summary>Copy story arcs to Tags.</summary>
    public bool CopyStoryArcsToTags { get; init; }

    /// <summary>Append Notes to the description (comments).</summary>
    public bool CopyNotesToComments { get; init; }

    /// <summary>Append web links to the description.</summary>
    public bool CopyWebLinkToComments { get; init; }

    /// <summary>True if no switch is on.</summary>
    public bool IsNoOp => !(AssumeLoneCreditIsPrimary || CopyCharactersToTags || CopyTeamsToTags || CopyLocationsToTags || CopyStoryArcsToTags || CopyNotesToComments || CopyWebLinkToComments);
}

/// <summary>
/// CBL transformer (spec 07 §2) as a pure function: deep-copies first, never mutates the input. Fixes C-2 (penciller keeps
/// its original primary flag), C-3 (idempotent: separators only appended together with text; containment checks on trimmed
/// whole lines, also for web links). Applied exactly once (C-1). Vectors: cli-cbl-transform.json (<c>expected_fixed</c>
/// where present, else <c>expected_original</c>). Module core-templates-renamer.
/// </summary>
public static class CblTransformer
{
    /// <summary>Returns a transformed copy of <paramref name="metadata"/>.</summary>
    public static GenericMetadata Apply(GenericMetadata metadata, CblOptions options) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §2, C-1, C-2, C-3");
}
