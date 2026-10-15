using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Internal per-field operation table of <see cref="GenericMetadata"/> (merge, clear, assign, append, equality). One row per
/// patchable/mergeable field in the order of spec 01 §3.5. Values taken from another instance are always deep-copied (B-11).
/// </summary>
internal sealed class MetadataFieldOps
{
    public required MetadataField Field { get; init; }

    /// <summary>Merge <c>source</c> into <c>target</c> (spec 01 §3.5, per-field behaviour).</summary>
    public required Action<GenericMetadata, GenericMetadata, MergeMode, bool> Merge { get; init; }

    /// <summary>Clears the field (null / empty collection).</summary>
    public required Action<GenericMetadata> Clear { get; init; }

    /// <summary>Replaces the target value with a deep copy of the source value (also null / empty).</summary>
    public required Action<GenericMetadata, GenericMetadata> Assign { get; init; }

    /// <summary>Appends the source items (NormFold de-dup, existing spelling wins); null for non-list fields.</summary>
    public Action<GenericMetadata, GenericMetadata>? Append { get; init; }

    /// <summary>Structural equality of the field in two instances.</summary>
    public required Func<GenericMetadata, GenericMetadata, bool> Equal { get; init; }

    /// <summary>All fields in merge order.</summary>
    public static IReadOnlyList<MetadataFieldOps> All { get; } = Build();

    private static readonly Dictionary<MetadataField, MetadataFieldOps> ByField = All.ToDictionary(o => o.Field);

    public static MetadataFieldOps? Find(MetadataField field) => ByField.GetValueOrDefault(field);

    private static bool EmptyStr(string? s) => string.IsNullOrEmpty(s);

    private static MetadataFieldOps Str(MetadataField f, Func<GenericMetadata, string?> get, Action<GenericMetadata, string?> set) => new()
    {
        Field = f,
        Merge = (t, s, mode, _) =>
        {
            var o = get(t);
            var n = get(s);
            if (mode == MergeMode.Overlay)
            {
                if (!EmptyStr(n))
                {
                    set(t, n);
                }
            }
            else if (EmptyStr(o) && !EmptyStr(n))
            {
                set(t, n);
            }
        },
        Clear = t => set(t, null),
        Assign = (t, s) => set(t, get(s)),
        Equal = (a, b) => string.Equals(get(a) ?? "", get(b) ?? "", StringComparison.Ordinal),
    };

    private static MetadataFieldOps Val<T>(MetadataField f, Func<GenericMetadata, T?> get, Action<GenericMetadata, T?> set)
        where T : struct, IEquatable<T> => new()
    {
        Field = f,
        Merge = (t, s, mode, _) =>
        {
            var n = get(s);
            if (n is null)
            {
                return;
            }

            if (mode == MergeMode.Overlay || get(t) is null)
            {
                set(t, n);
            }
        },
        Clear = t => set(t, null),
        Assign = (t, s) => set(t, get(s)),
        Equal = (a, b) => Nullable.Equals(get(a), get(b)),
    };

    private static MetadataFieldOps Rec<T>(MetadataField f, Func<GenericMetadata, T?> get, Action<GenericMetadata, T?> set)
        where T : class => new()
    {
        Field = f,
        Merge = (t, s, mode, _) =>
        {
            var n = get(s);
            if (n is null)
            {
                return;
            }

            if (mode == MergeMode.Overlay || get(t) is null)
            {
                set(t, n);
            }
        },
        Clear = t => set(t, null),
        Assign = (t, s) => set(t, get(s)),
        Equal = (a, b) => Equals(get(a), get(b)),
    };

    private static MetadataFieldOps Set(MetadataField f, Func<GenericMetadata, OrderedStringSet> get, Action<GenericMetadata, OrderedStringSet> set) => new()
    {
        Field = f,
        Merge = (t, s, mode, mergeLists) => set(t, new OrderedStringSet(MergeCollection(get(t), get(s), mode, mergeLists, UnicodeText.NormFold, x => x))),
        Clear = t => set(t, new OrderedStringSet()),
        Assign = (t, s) => set(t, get(s).Clone()),
        Append = (t, s) => set(t, new OrderedStringSet(MetadataMerger.MergeLists(get(t), get(s), UnicodeText.NormFold, MergeMode.AddMissing))),
        Equal = (a, b) => get(a).SequenceEquals(get(b)),
    };

    private static MetadataFieldOps Lst<T>(
        MetadataField f,
        Func<GenericMetadata, List<T>> get,
        Action<GenericMetadata, List<T>> set,
        Func<T, string> key,
        Func<T, T> clone,
        bool listMerge = true)
        where T : notnull => new()
    {
        Field = f,
        Merge = (t, s, mode, mergeLists) => set(t, MergeCollection(get(t), get(s), mode, mergeLists && listMerge, key, clone)),
        Clear = t => set(t, []),
        Assign = (t, s) => set(t, get(s).ConvertAll(x => clone(x))),
        Append = listMerge ? (t, s) => set(t, MetadataMerger.MergeLists(get(t), get(s).ConvertAll(x => clone(x)), key, MergeMode.AddMissing)) : null,
        Equal = (a, b) => get(a).SequenceEqual(get(b)),
    };

    /// <summary>
    /// Collection merge of spec 01 §3.5: without list merge the new collection replaces the old one (overlay) or fills it when
    /// empty (add-missing); with list merge both are combined by <see cref="MetadataMerger.MergeLists{T}"/>. The result never shares
    /// items with the inputs (<paramref name="clone"/>).
    /// </summary>
    private static List<T> MergeCollection<T>(IEnumerable<T> oldItems, IEnumerable<T> newItems, MergeMode mode, bool mergeLists, Func<T, string> key, Func<T, T> clone)
    {
        var o = oldItems.ToList();
        var n = newItems.ToList();
        if (mergeLists)
        {
            return MetadataMerger.MergeLists(o, n, key, mode).ConvertAll(x => clone(x));
        }

        var takeNew = n.Count > 0 && (mode == MergeMode.Overlay || o.Count == 0);
        return (takeNew ? n : o).ConvertAll(x => clone(x));
    }

    private static List<MetadataFieldOps> Build() =>
    [
        Rec(MetadataField.DataOrigin, m => m.DataOrigin, (m, v) => m.DataOrigin = v),
        Str(MetadataField.IssueId, m => m.IssueId, (m, v) => m.IssueId = v),
        Str(MetadataField.SeriesId, m => m.SeriesId, (m, v) => m.SeriesId = v),
        Rec(MetadataField.OriginalHash, m => m.OriginalHash, (m, v) => m.OriginalHash = v),
        Str(MetadataField.Series, m => m.Series, (m, v) => m.Series = v),
        Set(MetadataField.SeriesAliases, m => m.SeriesAliases, (m, v) => m.SeriesAliases = v),
        Str(MetadataField.Issue, m => m.Issue, (m, v) => m.Issue = v),
        Val<int>(MetadataField.IssueCount, m => m.IssueCount, (m, v) => m.IssueCount = v),
        Str(MetadataField.Title, m => m.Title, (m, v) => m.Title = v),
        Set(MetadataField.TitleAliases, m => m.TitleAliases, (m, v) => m.TitleAliases = v),
        Val<int>(MetadataField.Volume, m => m.Volume, (m, v) => m.Volume = v),
        Val<int>(MetadataField.VolumeCount, m => m.VolumeCount, (m, v) => m.VolumeCount = v),
        Set(MetadataField.Genres, m => m.Genres, (m, v) => m.Genres = v),
        Str(MetadataField.Description, m => m.Description, (m, v) => m.Description = v),
        Str(MetadataField.Notes, m => m.Notes, (m, v) => m.Notes = v),
        Str(MetadataField.AlternateSeries, m => m.AlternateSeries, (m, v) => m.AlternateSeries = v),
        Str(MetadataField.AlternateNumber, m => m.AlternateNumber, (m, v) => m.AlternateNumber = v),
        Val<int>(MetadataField.AlternateCount, m => m.AlternateCount, (m, v) => m.AlternateCount = v),
        Lst(MetadataField.StoryArcs, m => m.StoryArcs, (m, v) => m.StoryArcs = v, UnicodeText.NormFold, x => x),

        // StoryArcNumbers run parallel to StoryArcs: merging them independently would destroy the pairing, so they are
        // only ever replaced as a whole (like Pages).
        Lst(MetadataField.StoryArcNumbers, m => m.StoryArcNumbers, (m, v) => m.StoryArcNumbers = v, UnicodeText.NormFold, x => x, listMerge: false),
        Lst(MetadataField.SeriesGroups, m => m.SeriesGroups, (m, v) => m.SeriesGroups = v, UnicodeText.NormFold, x => x),
        Str(MetadataField.Gtin, m => m.Gtin, (m, v) => m.Gtin = v),
        Str(MetadataField.Publisher, m => m.Publisher, (m, v) => m.Publisher = v),
        Str(MetadataField.Imprint, m => m.Imprint, (m, v) => m.Imprint = v),
        Val<int>(MetadataField.Day, m => m.Day, (m, v) => m.Day = v),
        Val<int>(MetadataField.Month, m => m.Month, (m, v) => m.Month = v),
        Val<int>(MetadataField.Year, m => m.Year, (m, v) => m.Year = v),
        Str(MetadataField.Language, m => m.Language, (m, v) => m.Language = v),
        Str(MetadataField.Country, m => m.Country, (m, v) => m.Country = v),
        Lst(MetadataField.WebLinks, m => m.WebLinks, (m, v) => m.WebLinks = v, w => UnicodeText.NormFold(w.Raw), w => w),
        Str(MetadataField.Format, m => m.Format, (m, v) => m.Format = v),
        Str(MetadataField.Manga, m => m.Manga, (m, v) => m.Manga = v),
        Val<bool>(MetadataField.BlackAndWhite, m => m.BlackAndWhite, (m, v) => m.BlackAndWhite = v),
        Str(MetadataField.MaturityRating, m => m.MaturityRating, (m, v) => m.MaturityRating = v),
        Val<decimal>(MetadataField.CriticalRating, m => m.CriticalRating, (m, v) => m.CriticalRating = v),
        Str(MetadataField.Review, m => m.Review, (m, v) => m.Review = v),
        Str(MetadataField.MainCharacterOrTeam, m => m.MainCharacterOrTeam, (m, v) => m.MainCharacterOrTeam = v),
        Str(MetadataField.ScanInfo, m => m.ScanInfo, (m, v) => m.ScanInfo = v),
        Set(MetadataField.Tags, m => m.Tags, (m, v) => m.Tags = v),
        Set(MetadataField.Characters, m => m.Characters, (m, v) => m.Characters = v),
        Set(MetadataField.Teams, m => m.Teams, (m, v) => m.Teams = v),
        Set(MetadataField.Locations, m => m.Locations, (m, v) => m.Locations = v),
        Credits(),
        Val<decimal>(MetadataField.Price, m => m.Price, (m, v) => m.Price = v),
        Str(MetadataField.IsVersionOf, m => m.IsVersionOf, (m, v) => m.IsVersionOf = v),
        Str(MetadataField.Rights, m => m.Rights, (m, v) => m.Rights = v),
        Str(MetadataField.Identifier, m => m.Identifier, (m, v) => m.Identifier = v),
        Str(MetadataField.LastMark, m => m.LastMark, (m, v) => m.LastMark = v),
        Rec(MetadataField.CoverImage, m => m.CoverImage, (m, v) => m.CoverImage = v),
        Lst(MetadataField.AlternateImages, m => m.AlternateImages, (m, v) => m.AlternateImages = v, ImageKey, x => x),

        // Pages are never list-merged ("we would end up with duplicate pages").
        Lst(MetadataField.Pages, m => m.Pages, (m, v) => m.Pages = v, p => p.ArchiveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), p => p.Clone(), listMerge: false),
        Val<int>(MetadataField.PageCount, m => m.PageCount, (m, v) => m.PageCount = v),
    ];

    private static string ImageKey(ImageHash h) =>
        UnicodeText.NormFold($"ImageHash(Hash={h.Hash}, Kind='{h.Kind}', URL='{h.Url}')");

    private static MetadataFieldOps Credits() => new()
    {
        Field = MetadataField.Credits,

        // Credits are always re-normalised through AddCredit (drops empty persons, collapses duplicates), even without list merge.
        Merge = (t, s, mode, mergeLists) =>
        {
            var merged = MergeCollection(t.Credits, s.Credits, mode, mergeLists, c => UnicodeText.NormFold(c.ToString()), c => c.Clone());
            t.Credits = [];
            foreach (var c in merged)
            {
                t.AddCredit(c);
            }
        },
        Clear = t => t.Credits = [],
        Assign = (t, s) =>
        {
            t.Credits = [];
            foreach (var c in s.Credits)
            {
                t.AddCredit(c);
            }
        },
        Append = (t, s) =>
        {
            var merged = MetadataMerger.MergeLists(t.Credits, s.Credits.ConvertAll(c => c.Clone()), c => UnicodeText.NormFold(c.ToString()), MergeMode.AddMissing);
            t.Credits = [];
            foreach (var c in merged)
            {
                t.AddCredit(c);
            }
        },
        Equal = (a, b) => a.Credits.SequenceEqual(b.Credits),
    };
}
