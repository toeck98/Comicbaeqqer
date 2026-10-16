using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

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
    public static GenericMetadata Apply(GenericMetadata metadata, CblOptions options)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);
        var md = metadata.Clone();

        if (options.AssumeLoneCreditIsPrimary)
        {
            FindLone(md, ["writer"], out var writer, out _);
            if (writer is not null)
            {
                writer.Primary = true;
            }

            FindLone(md, ["artist"], out var artist, out var artistCount);
            if (artist is not null)
            {
                artist.Primary = true;
            }
            else if (artistCount == 0)
            {
                FindLone(md, ["penciler", "penciller"], out var penciller, out _);
                if (penciller is not null)
                {
                    // C-2: the penciller keeps its original primary flag; only the "Artist" credit is added.
                    md.AddCredit(penciller.Person, "Artist", true);
                }
            }
        }

        if (options.CopyCharactersToTags)
        {
            md.Tags.AddRange(md.Characters.ToList());
        }

        if (options.CopyTeamsToTags)
        {
            md.Tags.AddRange(md.Teams.ToList());
        }

        if (options.CopyLocationsToTags)
        {
            md.Tags.AddRange(md.Locations.ToList());
        }

        if (options.CopyStoryArcsToTags)
        {
            md.Tags.AddRange(md.StoryArcs.ToList());
        }

        if (options.CopyNotesToComments && md.Notes is not null)
        {
            AppendNotes(md);
        }

        if (options.CopyWebLinkToComments)
        {
            foreach (var link in md.WebLinks)
            {
                AppendLine(md, link.Raw);
            }
        }

        return md;
    }

    /// <summary>Finds the single credit of the given roles (null if none or more than one) and counts matches (capped at 2).</summary>
    private static void FindLone(GenericMetadata md, string[] roles, out Credit? lone, out int count)
    {
        lone = null;
        count = 0;
        foreach (var c in md.Credits)
        {
            if (Array.IndexOf(roles, UnicodeText.CaseFold(c.Role)) >= 0)
            {
                count++;
                lone = c;
            }

            if (count > 1)
            {
                lone = null;
                break;
            }
        }
    }

    private static void AppendNotes(GenericMetadata md)
    {
        var notes = md.Notes!;
        if (md.Description is null)
        {
            md.Description = notes;
            return;
        }

        // C-3: the separator is only appended together with text; containment is checked on trimmed text.
        if (notes.Trim().Length == 0 || md.Description.Contains(notes.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        md.Description += "\n\n" + notes;
    }

    private static void AppendLine(GenericMetadata md, string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            return;
        }

        // Whole-line containment (https://x/1 is not contained in a line holding https://x/12).
        if (md.Description is not null && md.Description.Split('\n').Any(l => l.Trim() == url))
        {
            return;
        }

        md.Description = md.Description is null ? url : md.Description + "\n\n" + url;
    }
}
