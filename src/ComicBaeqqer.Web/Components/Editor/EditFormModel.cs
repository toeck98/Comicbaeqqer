using System.Globalization;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>
/// Strongly typed form model of the metadata editor (docs/spec/08-gui-main-window.md §1.6 "Port design"): one property per
/// widget, strings for text inputs. <see cref="FromMetadata"/> / <see cref="ToMetadata"/> implement the conversion tables;
/// ToMetadata starts from a clone of the previous metadata so every field without a widget survives (GM-04), never changes
/// the previous instance and never throws on user input (invalid text is reported by <see cref="ParseErrors"/> /
/// <see cref="MetadataValidator"/>). Text areas hold raw strings and are never interpreted as markup (GM-14).
/// </summary>
public sealed class EditFormModel
{
    private static readonly char[] Comma = [','];
    private static readonly char[] CommaOrLine = [',', '\n', '\r'];
    private static readonly char[] Line = ['\n', '\r'];

    /// <summary>Series.</summary>
    public string Series { get; set; } = "";

    /// <summary>Issue number (normalised with IssueString on conversion).</summary>
    public string Issue { get; set; } = "";

    /// <summary>Title.</summary>
    public string Title { get; set; } = "";

    /// <summary>Publisher.</summary>
    public string Publisher { get; set; } = "";

    /// <summary>Imprint.</summary>
    public string Imprint { get; set; } = "";

    /// <summary>Publication day.</summary>
    public string Day { get; set; } = "";

    /// <summary>Publication month.</summary>
    public string Month { get; set; } = "";

    /// <summary>Publication year.</summary>
    public string Year { get; set; } = "";

    /// <summary>Issue count.</summary>
    public string IssueCount { get; set; } = "";

    /// <summary>Volume.</summary>
    public string Volume { get; set; } = "";

    /// <summary>Volume count.</summary>
    public string VolumeCount { get; set; } = "";

    /// <summary>Alternate series.</summary>
    public string AlternateSeries { get; set; } = "";

    /// <summary>Alternate number: free text like the issue number, GM-09.</summary>
    public string AlternateNumber { get; set; } = "";

    /// <summary>Alternate count.</summary>
    public string AlternateCount { get; set; } = "";

    /// <summary>Genres, comma separated.</summary>
    public string Genres { get; set; } = "";

    /// <summary>Story arcs, comma separated.</summary>
    public string StoryArcs { get; set; } = "";

    /// <summary>Story arc numbers, comma separated (parallel to the arcs).</summary>
    public string StoryArcNumbers { get; set; } = "";

    /// <summary>Series groups, comma separated.</summary>
    public string SeriesGroups { get; set; } = "";

    /// <summary>ISO language code (unknown stored values are kept as they are, GM-03).</summary>
    public string Language { get; set; } = "";

    /// <summary>Country (name, as stored by ComicRack).</summary>
    public string Country { get; set; } = "";

    /// <summary>Format (free text).</summary>
    public string Format { get; set; } = "";

    /// <summary>Manga value: "", "Yes", "YesAndRightToLeft", "No" (or a preserved foreign value).</summary>
    public string Manga { get; set; } = "";

    /// <summary>Black and white (tri-state).</summary>
    public bool? BlackAndWhite { get; set; }

    /// <summary>Age rating (free text).</summary>
    public string MaturityRating { get; set; } = "";

    /// <summary>Critical rating text (0 to 5, '.' or ',').</summary>
    public string CriticalRating { get; set; } = "";

    /// <summary>GTIN/ISBN.</summary>
    public string Gtin { get; set; } = "";

    /// <summary>Scan information.</summary>
    public string ScanInfo { get; set; } = "";

    /// <summary>Raw text of the web links (one list entry each).</summary>
    public List<string> WebLinks { get; set; } = [];

    /// <summary>Summary.</summary>
    public string Description { get; set; } = "";

    /// <summary>Notes.</summary>
    public string Notes { get; set; } = "";

    /// <summary>Review.</summary>
    public string Review { get; set; } = "";

    /// <summary>Main character or team.</summary>
    public string MainCharacterOrTeam { get; set; } = "";

    /// <summary>Characters, one per line.</summary>
    public string Characters { get; set; } = "";

    /// <summary>Teams, one per line.</summary>
    public string Teams { get; set; } = "";

    /// <summary>Locations, one per line.</summary>
    public string Locations { get; set; } = "";

    /// <summary>Tags, comma or line separated (GM-16).</summary>
    public string Tags { get; set; } = "";

    /// <summary>Credits (own copies; operations work on object references, GM-05).</summary>
    public List<Credit> Credits { get; set; } = [];

    /// <summary>Builds the form from metadata (values are displayed as they are; nothing is lost, GM-03).</summary>
    public static EditFormModel FromMetadata(GenericMetadata md)
    {
        ArgumentNullException.ThrowIfNull(md);
        return new EditFormModel
        {
            Series = md.Series ?? "",
            Issue = md.Issue ?? "",
            Title = md.Title ?? "",
            Publisher = md.Publisher ?? "",
            Imprint = md.Imprint ?? "",
            Day = Num(md.Day),
            Month = Num(md.Month),
            Year = Num(md.Year),
            IssueCount = Num(md.IssueCount),
            Volume = Num(md.Volume),
            VolumeCount = Num(md.VolumeCount),
            AlternateSeries = md.AlternateSeries ?? "",
            AlternateNumber = md.AlternateNumber ?? "",
            AlternateCount = Num(md.AlternateCount),
            Genres = string.Join(", ", md.Genres),
            StoryArcs = string.Join(", ", md.StoryArcs),
            StoryArcNumbers = string.Join(", ", md.StoryArcNumbers),
            SeriesGroups = string.Join(", ", md.SeriesGroups),
            Language = EditorOptions.NormalizeLanguage(md.Language),
            Country = EditorOptions.NormalizeCountry(md.Country),
            Format = md.Format ?? "",
            Manga = md.Manga ?? "",
            BlackAndWhite = md.BlackAndWhite,
            MaturityRating = md.MaturityRating ?? "",
            CriticalRating = md.CriticalRating is { } r && r != 0m ? r.ToString(CultureInfo.InvariantCulture) : "",
            Gtin = md.Gtin ?? "",
            ScanInfo = md.ScanInfo ?? "",
            WebLinks = [.. md.WebLinks.Select(w => w.Raw)],
            Description = md.Description ?? "",
            Notes = md.Notes ?? "",
            Review = md.Review ?? "",
            MainCharacterOrTeam = md.MainCharacterOrTeam ?? "",
            Characters = string.Join('\n', md.Characters),
            Teams = string.Join('\n', md.Teams),
            Locations = string.Join('\n', md.Locations),
            Tags = string.Join(", ", md.Tags),
            Credits = [.. md.Credits.Select(c => c.Clone())],
        };
    }

    /// <summary>
    /// Builds metadata from the form: a clone of <paramref name="previous"/> (or an empty model) with every widget field
    /// overwritten (pages, ids, hashes, aliases, price ... are carried over, GM-04). Never throws.
    /// </summary>
    public GenericMetadata ToMetadata(GenericMetadata? previous)
    {
        var md = previous?.Clone() ?? new GenericMetadata();
        md.Series = Xlate(Series);
        md.Issue = IssueString.Normalize(Issue);
        md.Title = Xlate(Title);
        md.Publisher = Xlate(Publisher);
        md.Imprint = Xlate(Imprint);
        md.Day = ParseInt(Day);
        md.Month = ParseInt(Month);
        md.Year = ParseInt(Year);
        md.IssueCount = ParseInt(IssueCount);
        md.Volume = ParseInt(Volume);
        md.VolumeCount = ParseInt(VolumeCount);
        md.AlternateSeries = Xlate(AlternateSeries);
        md.AlternateNumber = IssueString.Normalize(AlternateNumber); // GM-09: text, not an integer
        md.AlternateCount = ParseInt(AlternateCount);
        md.Genres = new OrderedStringSet(Split(Genres, Comma));
        md.StoryArcs = [.. Split(StoryArcs, Comma)];
        md.StoryArcNumbers = [.. Split(StoryArcNumbers, Comma)];
        md.SeriesGroups = [.. Split(SeriesGroups, Comma)];
        md.Language = Xlate(Language);
        md.Country = Xlate(Country);
        md.Format = Xlate(Format);
        md.Manga = Xlate(Manga);
        md.BlackAndWhite = BlackAndWhite;
        md.MaturityRating = Xlate(MaturityRating);
        md.CriticalRating = ParseRating(CriticalRating) is { } rating && rating != 0m ? rating : null; // 0 cannot be stored
        md.Gtin = Xlate(Gtin);
        md.ScanInfo = Xlate(ScanInfo);
        md.WebLinks = [.. WebLinks.Select(t => WebLink.TryParse(t)).OfType<WebLink>()];
        md.Description = Xlate(Description);
        md.Notes = Xlate(Notes);
        md.Review = Xlate(Review);
        md.MainCharacterOrTeam = Xlate(MainCharacterOrTeam);
        md.Characters = new OrderedStringSet(Split(Characters, Line));
        md.Teams = new OrderedStringSet(Split(Teams, Line));
        md.Locations = new OrderedStringSet(Split(Locations, Line));
        md.Tags = new OrderedStringSet(Split(Tags, CommaOrLine));
        md.Credits = [.. Credits.Select(c => c.Clone())];
        return md;
    }

    /// <summary>Text that cannot be turned into the field's type (reported as errors, never thrown).</summary>
    public IReadOnlyList<FormIssue> ParseErrors()
    {
        var issues = new List<FormIssue>();
        Int(issues, MetadataField.Day, "Tag", Day);
        Int(issues, MetadataField.Month, "Monat", Month);
        Int(issues, MetadataField.Year, "Jahr", Year);
        Int(issues, MetadataField.IssueCount, "Anzahl Ausgaben", IssueCount);
        Int(issues, MetadataField.Volume, "Band", Volume);
        Int(issues, MetadataField.VolumeCount, "Anzahl Bände", VolumeCount);
        Int(issues, MetadataField.AlternateCount, "Alternative Anzahl", AlternateCount);
        if (!string.IsNullOrWhiteSpace(CriticalRating) && ParseRating(CriticalRating) is null)
        {
            issues.Add(new FormIssue(MetadataField.CriticalRating, "Bewertung: Zahl von 0 bis 5 erwartet.", true));
        }

        return issues;
    }

    /// <summary>All findings for saving: parse errors plus the metadata rules (<see cref="MetadataValidator"/>).</summary>
    public IReadOnlyList<FormIssue> Validate(GenericMetadata? previous)
    {
        var issues = new List<FormIssue>(ParseErrors());
        var md = ToMetadata(previous);
        foreach (var issue in MetadataValidator.Validate(md))
        {
            if (!issues.Any(i => i.Field == issue.Field && i.IsError))
            {
                issues.Add(issue);
            }
        }

        return issues;
    }

    /// <summary>Python <c>xlate</c>: null/whitespace -> null, else trimmed.</summary>
    internal static string? Xlate(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Lenient integer parse (xlate_int: decimals truncate toward zero); null for empty/invalid text.</summary>
    internal static int? ParseInt(string? text)
    {
        var t = Xlate(text);
        if (t is null)
        {
            return null;
        }

        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            return i;
        }

        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && Math.Abs(d) < int.MaxValue ? (int)Math.Truncate(d) : null;
    }

    /// <summary>Rating parse accepting '.' and ',' as decimal separator; null for empty/invalid text.</summary>
    internal static decimal? ParseRating(string? text)
    {
        var t = Xlate(text)?.Replace(',', '.');
        return t is not null && decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>Python <c>split</c>: trimmed non-empty parts in order.</summary>
    internal static IEnumerable<string> Split(string? text, char[] separators) =>
        (text ?? "").Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Num(int? value) => value is null or 0 ? "" : value.Value.ToString(CultureInfo.InvariantCulture);

    private static void Int(List<FormIssue> issues, MetadataField field, string label, string text)
    {
        if (!string.IsNullOrWhiteSpace(text) && ParseInt(text) is null)
        {
            issues.Add(new FormIssue(field, $"{label}: ganze Zahl erwartet.", true));
        }
    }
}
