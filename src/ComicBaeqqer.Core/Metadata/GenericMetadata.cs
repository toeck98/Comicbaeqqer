using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// The lingua franca metadata model (Python <c>GenericMetadata</c>, docs/spec/01-metadata-and-tags.md §2.9) extended by
/// all ComicInfo 2.1 fields (Tags, GTIN, StoryArcNumber, MainCharacterOrTeam, Review, Translator credits; spec 01 §6.9,
/// spec 10 §2.2 #805/#761/#261/#621). Every tag format, metadata source, the filename parser and the UI produce/consume it.
/// <para>
/// Pass-by-value rule (docs/ARCHITECTURE.md, SRC-01/05/13/28): no service mutates a caller's instance – services
/// <see cref="Clone"/> first. Mutating methods on this class (<see cref="Overlay"/>, <see cref="ApplyDefaultPageList"/>,
/// <see cref="AddCredit(Credit)"/>, <see cref="FixPublisher"/>) only mutate <c>this</c> and never alias objects of
/// another instance (B-11).
/// </para>
/// <para>Strings: <c>null</c> = unset; <c>""</c> is treated as empty everywhere. Collections are never null.</para>
/// Field behaviour is implemented by module core-metadata.
/// </summary>
public sealed class GenericMetadata
{
    /// <summary>Which source produced the data (not written to ComicInfo).</summary>
    public MetadataOrigin? DataOrigin { get; set; }

    /// <summary>Source issue id (e.g. Comic Vine issue id). Not written to ComicInfo (reconstructed from Notes "[Issue ID n]" or the Web link, #233).</summary>
    public string? IssueId { get; set; }

    /// <summary>Source series id. Not written to ComicInfo.</summary>
    public string? SeriesId { get; set; }

    /// <summary>Hash of the archive before the first tagging; ComicInfo ScanInformation token <c>sum:&lt;name&gt;:&lt;hash&gt;</c>.</summary>
    public FileHash? OriginalHash { get; set; }

    /// <summary>ComicInfo <c>Series</c>.</summary>
    public string? Series { get; set; }

    /// <summary>Alternative series names (source data).</summary>
    public OrderedStringSet SeriesAliases { get; set; } = new();

    /// <summary>ComicInfo <c>Number</c> – a STRING (e.g. "1", "½", "1.MU"); normalise with <see cref="IssueString"/>.</summary>
    public string? Issue { get; set; }

    /// <summary>ComicInfo <c>Count</c>.</summary>
    public int? IssueCount { get; set; }

    /// <summary>ComicInfo <c>Title</c>.</summary>
    public string? Title { get; set; }

    /// <summary>Alternative titles (source data).</summary>
    public OrderedStringSet TitleAliases { get; set; } = new();

    /// <summary>ComicInfo <c>Volume</c>.</summary>
    public int? Volume { get; set; }

    /// <summary>Number of volumes (not in ComicInfo).</summary>
    public int? VolumeCount { get; set; }

    /// <summary>ComicInfo <c>Genre</c> (comma separated in XML).</summary>
    public OrderedStringSet Genres { get; set; } = new();

    /// <summary>ComicInfo <c>Summary</c>. Plain text (HTML from sources is converted by HtmlDescriptionCleaner, KI-REQ-14).</summary>
    public string? Description { get; set; }

    /// <summary>ComicInfo <c>Notes</c> (contains the "Tagged with ComicBaeqqer ..." note, SRC-18).</summary>
    public string? Notes { get; set; }

    /// <summary>ComicInfo <c>AlternateSeries</c>.</summary>
    public string? AlternateSeries { get; set; }

    /// <summary>ComicInfo <c>AlternateNumber</c> (string, normalised with IssueString like <see cref="Issue"/>, GM-09).</summary>
    public string? AlternateNumber { get; set; }

    /// <summary>ComicInfo <c>AlternateCount</c>.</summary>
    public int? AlternateCount { get; set; }

    /// <summary>ComicInfo <c>StoryArc</c> (ordered list, comma separated in XML).</summary>
    public List<string> StoryArcs { get; set; } = [];

    /// <summary>ComicInfo 2.1 <c>StoryArcNumber</c> – comma list parallel to <see cref="StoryArcs"/> (#261).</summary>
    public List<string> StoryArcNumbers { get; set; } = [];

    /// <summary>ComicInfo <c>SeriesGroup</c> (ordered list).</summary>
    public List<string> SeriesGroups { get; set; } = [];

    /// <summary>ComicInfo 2.1 <c>GTIN</c> (ISBN/EAN/UPC; validate with GtinValidator).</summary>
    public string? Gtin { get; set; }

    /// <summary>ComicInfo <c>Publisher</c>.</summary>
    public string? Publisher { get; set; }

    /// <summary>ComicInfo <c>Imprint</c>.</summary>
    public string? Imprint { get; set; }

    /// <summary>ComicInfo <c>Day</c> (1..31; 0/-1 read as null).</summary>
    public int? Day { get; set; }

    /// <summary>ComicInfo <c>Month</c> (1..12).</summary>
    public int? Month { get; set; }

    /// <summary>ComicInfo <c>Year</c>.</summary>
    public int? Year { get; set; }

    /// <summary>ComicInfo <c>LanguageISO</c> – ISO 639 code as found (alpha-2 preferred; never silently cleared, U-19/GM-03).</summary>
    public string? Language { get; set; }

    /// <summary>Country (ISO 3166 alpha-2 preferred; not in ComicInfo).</summary>
    public string? Country { get; set; }

    /// <summary>ComicInfo <c>Web</c> (space separated in XML).</summary>
    public List<WebLink> WebLinks { get; set; } = [];

    /// <summary>ComicInfo <c>Format</c>.</summary>
    public string? Format { get; set; }

    /// <summary>ComicInfo <c>Manga</c> raw string (canonical spelling when recognised, see <see cref="MangaType"/>).</summary>
    public string? Manga { get; set; }

    /// <summary>ComicInfo <c>BlackAndWhite</c> tri-state: null = Unknown, false = "No", true = "Yes" (B-20).</summary>
    public bool? BlackAndWhite { get; set; }

    /// <summary>ComicInfo <c>AgeRating</c> raw string (canonical spelling when recognised, see <see cref="AgeRating"/>).</summary>
    public string? MaturityRating { get; set; }

    /// <summary>ComicInfo <c>CommunityRating</c> 0..5, one fraction digit (B-19).</summary>
    public decimal? CriticalRating { get; set; }

    /// <summary>ComicInfo <c>Review</c>.</summary>
    public string? Review { get; set; }

    /// <summary>ComicInfo <c>MainCharacterOrTeam</c>.</summary>
    public string? MainCharacterOrTeam { get; set; }

    /// <summary>ComicInfo <c>ScanInformation</c> without the <c>sum:</c> token (whitespace preserved, B-21).</summary>
    public string? ScanInfo { get; set; }

    /// <summary>ComicInfo 2.1 <c>Tags</c> ("other tags", comma separated, #805).</summary>
    public OrderedStringSet Tags { get; set; } = new();

    /// <summary>ComicInfo <c>Pages</c>.</summary>
    public List<PageInfo> Pages { get; set; } = [];

    /// <summary>ComicInfo <c>PageCount</c> (set from the archive on write).</summary>
    public int? PageCount { get; set; }

    /// <summary>ComicInfo <c>Characters</c>.</summary>
    public OrderedStringSet Characters { get; set; } = new();

    /// <summary>ComicInfo <c>Teams</c>.</summary>
    public OrderedStringSet Teams { get; set; } = new();

    /// <summary>ComicInfo <c>Locations</c>.</summary>
    public OrderedStringSet Locations { get; set; } = new();

    /// <summary>Credits (Writer, Penciller, Inker, Colorist, Letterer, CoverArtist, Editor, Translator in ComicInfo).</summary>
    public List<Credit> Credits { get; set; } = [];

    /// <summary>Price (CoMet only, not in ComicInfo).</summary>
    public decimal? Price { get; set; }

    /// <summary>CoMet only.</summary>
    public string? IsVersionOf { get; set; }

    /// <summary>CoMet only.</summary>
    public string? Rights { get; set; }

    /// <summary>CoMet only.</summary>
    public string? Identifier { get; set; }

    /// <summary>CoMet only.</summary>
    public string? LastMark { get; set; }

    /// <summary>Cover image URL/hash from the source (never written to tags).</summary>
    public ImageHash? CoverImage { get; set; }

    /// <summary>Alternate cover URLs/hashes from the source (never written to tags).</summary>
    public List<ImageHash> AlternateImages { get; set; } = [];

    /// <summary>
    /// True iff every field is "falsy": null, "", 0, 0.0, false or an empty collection (spec 01 §3.1; vectors
    /// metadata-is-empty.json). Record types (<see cref="DataOrigin"/>, <see cref="OriginalHash"/>, <see cref="CoverImage"/>)
    /// count as non-empty whenever set. Computed; there is no setter (B-09). Note: "file has tags" is tracked separately
    /// from "metadata is empty" by the archive layer.
    /// </summary>
    public bool IsEmpty =>
        DataOrigin is null && Str(IssueId) && Str(SeriesId) && (OriginalHash is null || (OriginalHash.Name.Length == 0 && OriginalHash.Hash.Length == 0)) && Str(Series) && SeriesAliases.Count == 0 &&
        Str(Issue) && Num(IssueCount) && Str(Title) && TitleAliases.Count == 0 && Num(Volume) && Num(VolumeCount) &&
        Genres.Count == 0 && Str(Description) && Str(Notes) && Str(AlternateSeries) && Str(AlternateNumber) && Num(AlternateCount) &&
        StoryArcs.Count == 0 && StoryArcNumbers.Count == 0 && SeriesGroups.Count == 0 && Str(Gtin) && Str(Publisher) && Str(Imprint) &&
        Num(Day) && Num(Month) && Num(Year) && Str(Language) && Str(Country) && WebLinks.Count == 0 && Str(Format) && Str(Manga) &&
        BlackAndWhite != true && Str(MaturityRating) && (CriticalRating ?? 0m) == 0m && Str(Review) && Str(MainCharacterOrTeam) &&
        Str(ScanInfo) && Tags.Count == 0 && Pages.Count == 0 && Num(PageCount) && Characters.Count == 0 && Teams.Count == 0 &&
        Locations.Count == 0 && Credits.Count == 0 && (Price ?? 0m) == 0m && Str(IsVersionOf) && Str(Rights) && Str(Identifier) &&
        Str(LastMark) && CoverImage is null && AlternateImages.Count == 0;

    /// <summary>Full deep copy: new collections, cloned <see cref="Credit"/> and <see cref="PageInfo"/> objects (spec 01 §3.2).</summary>
    public GenericMetadata Clone() => new()
    {
        DataOrigin = DataOrigin,
        IssueId = IssueId,
        SeriesId = SeriesId,
        OriginalHash = OriginalHash,
        Series = Series,
        SeriesAliases = SeriesAliases.Clone(),
        Issue = Issue,
        IssueCount = IssueCount,
        Title = Title,
        TitleAliases = TitleAliases.Clone(),
        Volume = Volume,
        VolumeCount = VolumeCount,
        Genres = Genres.Clone(),
        Description = Description,
        Notes = Notes,
        AlternateSeries = AlternateSeries,
        AlternateNumber = AlternateNumber,
        AlternateCount = AlternateCount,
        StoryArcs = [.. StoryArcs],
        StoryArcNumbers = [.. StoryArcNumbers],
        SeriesGroups = [.. SeriesGroups],
        Gtin = Gtin,
        Publisher = Publisher,
        Imprint = Imprint,
        Day = Day,
        Month = Month,
        Year = Year,
        Language = Language,
        Country = Country,
        WebLinks = [.. WebLinks],
        Format = Format,
        Manga = Manga,
        BlackAndWhite = BlackAndWhite,
        MaturityRating = MaturityRating,
        CriticalRating = CriticalRating,
        Review = Review,
        MainCharacterOrTeam = MainCharacterOrTeam,
        ScanInfo = ScanInfo,
        Tags = Tags.Clone(),
        Pages = Pages.ConvertAll(p => p.Clone()),
        PageCount = PageCount,
        Characters = Characters.Clone(),
        Teams = Teams.Clone(),
        Locations = Locations.Clone(),
        Credits = Credits.ConvertAll(c => c.Clone()),
        Price = Price,
        IsVersionOf = IsVersionOf,
        Rights = Rights,
        Identifier = Identifier,
        LastMark = LastMark,
        CoverImage = CoverImage,
        AlternateImages = [.. AlternateImages],
    };

    /// <summary>
    /// THE merge algorithm (spec 01 §3.5, vectors metadata-overlay.json, metadata-merge-attribute.json, metadata-merge-lists.json).
    /// Mutates <c>this</c>; values taken from <paramref name="newMetadata"/> are deep-copied (B-11).
    /// <list type="bullet">
    /// <item>Overlay: scalar new wins unless null/"" ; 0 and false DO overwrite. Collections: new replaces old if non-empty (or list-merge when <paramref name="mergeLists"/>).</item>
    /// <item>AddMissing: old kept unless null/""/empty. With <paramref name="mergeLists"/>: old items first in original order, then new-only items, old spelling wins (fixed B-12, column <c>add_missing_port</c>).</item>
    /// <item>List merge key: NormFold(item.ToString()) (Credit: "Role: Person [lang]").</item>
    /// <item><see cref="Pages"/> are never list-merged. Credits are always re-normalised through <see cref="AddCredit(Credit)"/>.</item>
    /// <item><paramref name="removeFields"/> (the <c>REMOVE</c> sentinel replacement): those fields are cleared regardless of mode.</item>
    /// </list>
    /// </summary>
    public void Overlay(GenericMetadata newMetadata, MergeMode mode = MergeMode.Overlay, bool mergeLists = false, IReadOnlySet<MetadataField>? removeFields = null)
    {
        ArgumentNullException.ThrowIfNull(newMetadata);
        var source = ReferenceEquals(newMetadata, this) ? Clone() : newMetadata;
        foreach (var ops in MetadataFieldOps.All)
        {
            if (removeFields is not null && removeFields.Contains(ops.Field))
            {
                ops.Clear(this);
            }
            else
            {
                ops.Merge(this, source, mode, mergeLists);
            }
        }
    }

    /// <summary>
    /// Applies the archive's sorted image list (spec 01 §3.6): merges existing pages by archive index, sets filenames,
    /// marks display position 0 as FrontCover when no FrontCover exists. Fixes: empty list without pages does not throw (B-05);
    /// page entries beyond the image list are dropped and reported via the return value (B-06).
    /// </summary>
    /// <param name="pageNames">Natural-sorted image entry names of the archive.</param>
    /// <returns>Warnings (e.g. "ComicInfo lists 30 pages, archive has 24 images; 6 entries dropped").</returns>
    public IReadOnlyList<string> ApplyDefaultPageList(IReadOnlyList<string> pageNames)
    {
        ArgumentNullException.ThrowIfNull(pageNames);
        var warnings = new List<string>();
        var byIndex = new Dictionary<int, PageInfo>();
        var dropped = 0;
        foreach (var page in Pages)
        {
            if (page.ArchiveIndex < 0 || page.ArchiveIndex >= pageNames.Count)
            {
                dropped++;
                continue;
            }

            byIndex[page.ArchiveIndex] = page; // later duplicates win
        }

        var result = new List<PageInfo>(pageNames.Count);
        for (var i = 0; i < pageNames.Count; i++)
        {
            if (!byIndex.TryGetValue(i, out var page))
            {
                page = new PageInfo { ArchiveIndex = i, DisplayIndex = i };
            }

            page.Filename = pageNames[i];
            result.Add(page);
        }

        if (dropped > 0)
        {
            warnings.Add(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"ComicInfo lists {Pages.Count} pages, archive has {pageNames.Count} images; {dropped} entries dropped"));
        }

        Pages = result;
        PageCount = result.Count;
        if (result.Count > 0 && !result.Any(IsFrontCover))
        {
            var first = GetArchivePageIndex(0);
            result[first >= 0 && first < result.Count ? first : 0].Type = PageType.FrontCover;
        }

        return warnings;
    }

    /// <summary>True if the page type contains FrontCover, also as one token of a space separated multi-value ("FrontCover Story").</summary>
    private static bool IsFrontCover(PageInfo page) =>
        page.Type.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(t => string.Equals(t, PageType.FrontCover, StringComparison.Ordinal));

    /// <summary>Archive index of the page at reading position <paramref name="displayIndex"/>; 0 if out of range or negative (spec 01 §3.7).</summary>
    public int GetArchivePageIndex(int displayIndex)
    {
        if (displayIndex < 0 || displayIndex >= Pages.Count)
        {
            return 0;
        }

        return Pages.OrderBy(p => p.DisplayIndex).ElementAt(displayIndex).ArchiveIndex; // OrderBy is stable
    }

    /// <summary>Archive indices of all FrontCover pages (list order); <c>[0]</c> without pages; else <c>[GetArchivePageIndex(0)]</c> (spec 01 §3.7).</summary>
    public IReadOnlyList<int> GetCoverPageIndexList()
    {
        if (Pages.Count == 0)
        {
            return [0];
        }

        var list = Pages.Where(IsFrontCover).Select(p => p.ArchiveIndex).ToList();
        if (list.Count == 0)
        {
            list.Add(GetArchivePageIndex(0));
        }

        return list;
    }

    /// <summary>
    /// Adds a credit (the object is cloned). Empty person ("" exactly) is ignored. If a credit with the same
    /// (NormFold(person), NormFold(role)) exists, only <c>Primary |= credit.Primary</c> is applied (B-08 fixed: uses the
    /// credit's own flag). Vectors: metadata-credits.json (kind add_credit). Returns true if a new entry was appended.
    /// </summary>
    public bool AddCredit(Credit credit)
    {
        ArgumentNullException.ThrowIfNull(credit);
        if (credit.Person.Length == 0)
        {
            return false;
        }

        var person = UnicodeText.NormFold(credit.Person);
        var role = UnicodeText.NormFold(credit.Role);
        foreach (var c in Credits)
        {
            if (UnicodeText.NormFold(c.Person) == person && UnicodeText.NormFold(c.Role) == role)
            {
                c.Primary |= credit.Primary; // B-08: the credit's own flag
                return false;
            }
        }

        Credits.Add(credit.Clone());
        return true;
    }

    /// <summary>Convenience overload of <see cref="AddCredit(Credit)"/>.</summary>
    public bool AddCredit(string person, string role, bool primary = false, string language = "") =>
        AddCredit(new Credit(person, role, primary, language));

    /// <summary>
    /// Last credit flagged primary for the role, else the first credit with that role; role compared with full case
    /// folding only (no synonyms, no trimming) – spec 01 §3.9, used by the renamer.
    /// </summary>
    public Credit? GetPrimaryCredit(string role)
    {
        ArgumentNullException.ThrowIfNull(role);
        var wanted = UnicodeText.CaseFold(role);
        Credit? primary = null;
        foreach (var credit in Credits)
        {
            if (UnicodeText.CaseFold(credit.Role) != wanted)
            {
                continue;
            }

            if (primary is null || credit.Primary)
            {
                primary = credit;
            }
        }

        return primary;
    }

    /// <summary>
    /// Auto-imprint (spec 01 §3.11): canonicalises <see cref="Publisher"/> and fills/canonicalises <see cref="Imprint"/> via
    /// <paramref name="publishers"/>. Fix B-17: compare full normalised names (equality), not substrings.
    /// </summary>
    public void FixPublisher(IPublisherRegistry publishers)
    {
        ArgumentNullException.ThrowIfNull(publishers);
        if (Publisher is null)
        {
            return;
        }

        var imprint = Imprint ?? "";
        var (foundImprint, publisher) = publishers.GetPublisher(Publisher);
        Publisher = publisher;

        // B-17: full (case-folded) equality instead of the original substring test.
        if (UnicodeText.CaseFold(imprint) == UnicodeText.CaseFold(publisher))
        {
            imprint = "";
        }

        if (imprint.Length == 0)
        {
            imprint = foundImprint ?? "";
        }
        else if (!string.IsNullOrEmpty(foundImprint) && UnicodeText.CaseFold(imprint) == UnicodeText.CaseFold(foundImprint))
        {
            imprint = foundImprint; // canonical casing
        }

        Imprint = imprint;
    }

    /// <summary>
    /// Structural value equality of all fields (collections in order, credits/pages with full equality). Used for dirty
    /// tracking in the editor (spec 08 §1.7) and in tests.
    /// </summary>
    public bool ValueEquals(GenericMetadata other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return MetadataFieldOps.All.All(ops => ops.Equal(this, other));
    }

    /// <summary>
    /// Multi-line "tag: value" listing used for the "show metadata" report (spec 01 §3.10, vector metadata-str.json;
    /// the port prints lists as "a, b" instead of Python reprs and sorts nothing). "No metadata" when empty.
    /// </summary>
    public string ToDisplayString()
    {
        if (IsEmpty)
        {
            return "No metadata";
        }

        var lines = new List<(string Tag, string Value)>();
        void Text(string tag, string? v)
        {
            if (!string.IsNullOrEmpty(v))
            {
                lines.Add((tag, v));
            }
        }

        void Int(string tag, int? v)
        {
            if (v is not null)
            {
                lines.Add((tag, v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        void Dec(string tag, decimal? v)
        {
            if (v is not null)
            {
                var text = v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                lines.Add((tag, text.Contains('.', StringComparison.Ordinal) ? text : text + ".0"));
            }
        }

        void Many(string tag, IEnumerable<string> v)
        {
            var items = v.ToList();
            if (items.Count > 0)
            {
                lines.Add((tag, string.Join(", ", items)));
            }
        }

        Text("data_origin", DataOrigin?.ToString());
        Text("series", Series);
        if (OriginalHash is not null && (OriginalHash.Name.Length > 0 || OriginalHash.Hash.Length > 0))
        {
            lines.Add(("original_hash", OriginalHash.ToString()));
        }

        Many("series_aliases", SeriesAliases);
        Text("issue", Issue);
        Int("issue_count", IssueCount);
        Text("title", Title);
        Many("title_aliases", TitleAliases);
        Text("publisher", Publisher);
        Int("year", Year);
        Int("month", Month);
        Int("day", Day);
        Int("volume", Volume);
        Int("volume_count", VolumeCount);
        Many("genres", Genres);
        Text("language", Language);
        Text("country", Country);
        Dec("critical_rating", CriticalRating);
        Text("alternate_series", AlternateSeries);
        Text("alternate_number", AlternateNumber);
        Int("alternate_count", AlternateCount);
        Text("imprint", Imprint);
        Many("web_links", WebLinks.Select(w => w.Raw));
        Text("format", Format);
        Text("manga", Manga);
        Text("gtin", Gtin);
        Dec("price", Price);
        Text("is_version_of", IsVersionOf);
        Text("rights", Rights);
        Text("identifier", Identifier);
        Text("last_mark", LastMark);
        if (BlackAndWhite == true)
        {
            lines.Add(("black_and_white", "True"));
        }

        Text("maturity_rating", MaturityRating);
        Many("story_arcs", StoryArcs);
        Many("story_arc_numbers", StoryArcNumbers);
        Many("series_groups", SeriesGroups);
        Text("main_character_or_team", MainCharacterOrTeam);
        Text("scan_info", ScanInfo);
        Many("characters", Characters);
        Many("teams", Teams);
        Many("locations", Locations);
        Text("description", Description);
        Text("notes", Notes);
        Text("review", Review);
        Many("tags", Tags);
        foreach (var credit in Credits)
        {
            lines.Add(("credit", credit.ToString() + (credit.Primary ? " [P]" : "")));
        }

        if (lines.Count == 0)
        {
            return "No metadata";
        }

        var width = lines.Max(l => l.Tag.Length) + 1;
        var sb = new System.Text.StringBuilder();
        foreach (var (tag, value) in lines)
        {
            sb.Append((tag + ":").PadRight(width)).Append(' ').Append(value).Append('\n');
        }

        return sb.ToString();
    }

    /// <inheritdoc />
    public override string ToString() => $"{Series} #{Issue} ({Year})";

    private static bool Str(string? s) => string.IsNullOrEmpty(s);

    private static bool Num(int? i) => (i ?? 0) == 0;
}
