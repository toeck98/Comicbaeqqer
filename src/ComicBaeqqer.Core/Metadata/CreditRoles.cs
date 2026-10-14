namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Role synonym lists (all lowercase, compared after case folding) – docs/spec/01-metadata-and-tags.md §2.9.
/// Note the overlaps: "artist" maps to penciller AND inker; "painting" to penciller, inker AND colorist.
/// Translator is new for ComicInfo 2.1 (B-25, #805). Complete data class.
/// </summary>
public static class CreditRoles
{
    /// <summary>Canonical role names written by the editor / ComicInfo element names.</summary>
    public const string Writer = "Writer";

    /// <summary>Penciller.</summary>
    public const string Penciller = "Penciller";

    /// <summary>Inker.</summary>
    public const string Inker = "Inker";

    /// <summary>Colorist.</summary>
    public const string Colorist = "Colorist";

    /// <summary>Letterer.</summary>
    public const string Letterer = "Letterer";

    /// <summary>Cover artist (ComicInfo element <c>CoverArtist</c>; role string "Cover" as read by ComicTagger).</summary>
    public const string Cover = "Cover";

    /// <summary>Editor.</summary>
    public const string Editor = "Editor";

    /// <summary>Translator (ComicInfo 2.1).</summary>
    public const string Translator = "Translator";

    /// <summary>Writer synonyms.</summary>
    public static readonly IReadOnlyList<string> WriterSynonyms = ["writer", "plotter", "scripter", "script"];

    /// <summary>Penciller synonyms.</summary>
    public static readonly IReadOnlyList<string> PencillerSynonyms = ["artist", "penciller", "penciler", "breakdowns", "pencils", "painting"];

    /// <summary>Inker synonyms.</summary>
    public static readonly IReadOnlyList<string> InkerSynonyms = ["inker", "artist", "finishes", "inks", "painting"];

    /// <summary>Colorist synonyms.</summary>
    public static readonly IReadOnlyList<string> ColoristSynonyms = ["colorist", "colourist", "colorer", "colourer", "colors", "painting"];

    /// <summary>Letterer synonyms.</summary>
    public static readonly IReadOnlyList<string> LettererSynonyms = ["letterer", "letters"];

    /// <summary>Cover synonyms.</summary>
    public static readonly IReadOnlyList<string> CoverSynonyms = ["cover", "covers", "coverartist", "cover artist"];

    /// <summary>Editor synonyms.</summary>
    public static readonly IReadOnlyList<string> EditorSynonyms = ["editor", "edits", "editing"];

    /// <summary>Translator synonyms.</summary>
    public static readonly IReadOnlyList<string> TranslatorSynonyms = ["translator", "translation"];

    /// <summary>Roles offered in the credit editor drop-down (spec 08 §7), in this order.</summary>
    public static readonly IReadOnlyList<string> EditorChoices = [Writer, Penciller, Inker, Colorist, Letterer, Cover, Editor, Translator, "Artist", "Plotter", "Scripter", "Other"];

    /// <summary>Standard credit roles of the renamer (<c>STANDARD_CREDIT_ROLES</c>, spec 07 §1.2).</summary>
    public static readonly IReadOnlyList<string> RenamerStandardRoles = ["writer", "penciller", "inker", "colorist", "letterer", "cover artist", "editor", "translator"];
}
