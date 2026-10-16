namespace ComicBaeqqer.Core.Filtering;

/// <summary>Fields a smart project filter can test (docs/plans/07 section 7.5).</summary>
public enum FilterField
{
    /// <summary>Series name.</summary>
    Series,

    /// <summary>Issue number as a number (numeric part of the issue string).</summary>
    Number,

    /// <summary>Issue title.</summary>
    Title,

    /// <summary>Cover year.</summary>
    Year,

    /// <summary>Cover month (1-12).</summary>
    Month,

    /// <summary>Publisher.</summary>
    Publisher,

    /// <summary>Imprint.</summary>
    Imprint,

    /// <summary>Genres (list).</summary>
    Genre,

    /// <summary>Tags (list).</summary>
    Tags,

    /// <summary>Characters (list).</summary>
    Characters,

    /// <summary>Teams (list).</summary>
    Teams,

    /// <summary>Locations (list).</summary>
    Locations,

    /// <summary>Story arcs (list).</summary>
    StoryArc,

    /// <summary>Contributors: <c>Value</c> = person (optional), <c>Value2</c> = role (optional).</summary>
    Contributor,

    /// <summary>Language ISO code.</summary>
    Language,

    /// <summary>Age rating.</summary>
    AgeRating,

    /// <summary>Comic format (e.g. "Trade Paperback").</summary>
    Format,

    /// <summary>Page count.</summary>
    PageCount,

    /// <summary>File size in bytes.</summary>
    FileSize,

    /// <summary>Archive format name (Zip, Rar, SevenZip, Tar, Folder, Unknown).</summary>
    ArchiveFormat,

    /// <summary>File extension without the dot, lower case (cbz, cbr, ...).</summary>
    Extension,

    /// <summary>File name including extension.</summary>
    FileName,

    /// <summary>Contains a ComicInfo.xml or any other metadata format.</summary>
    HasComicInfo,

    /// <summary>Has a Comic Vine (source) issue id.</summary>
    HasSourceId,

    /// <summary>Root (share) name.</summary>
    Root,

    /// <summary>Root-relative path of the file (with '/').</summary>
    Path,

    /// <summary>Last modified (UTC).</summary>
    Modified,

    /// <summary>Added (file creation time, UTC).</summary>
    Added,

    /// <summary>Status of the last batch action (only available where a status is known, otherwise empty).</summary>
    LastStatus,

    /// <summary>The file could not be read (or its tags could not be read).</summary>
    ReadError,

    /// <summary>Text of the read error.</summary>
    ReadErrorText,

    /// <summary>The archive cannot be written without conversion (CBR).</summary>
    ReadOnly,

    /// <summary>Extension does not match the content.</summary>
    ExtensionMismatch,

    /// <summary>A page has the type FrontCover.</summary>
    HasFrontCover,
}

/// <summary>Operators of a filter condition; which ones apply depends on <see cref="FilterValueKind"/>.</summary>
public enum FilterOperator
{
    /// <summary>Equals (list fields: any element equals; bool fields: value "true"/"false"; dates: same day).</summary>
    Is,

    /// <summary>Not equal (negation of <see cref="Is"/>).</summary>
    IsNot,

    /// <summary>Contains the text (list fields: any element contains it).</summary>
    Contains,

    /// <summary>Does not contain the text (negation of <see cref="Contains"/>).</summary>
    DoesNotContain,

    /// <summary>Starts with.</summary>
    StartsWith,

    /// <summary>Ends with.</summary>
    EndsWith,

    /// <summary>Regular expression (case-insensitive, evaluated with a timeout).</summary>
    Regex,

    /// <summary>Equals one of <c>Values</c>.</summary>
    InList,

    /// <summary>Equals none of <c>Values</c>.</summary>
    NotInList,

    /// <summary>Greater than (numbers).</summary>
    GreaterThan,

    /// <summary>Greater than or equal.</summary>
    GreaterOrEqual,

    /// <summary>Less than.</summary>
    LessThan,

    /// <summary>Less than or equal.</summary>
    LessOrEqual,

    /// <summary>Between <c>Value</c> and <c>Value2</c> inclusive (numbers, dates).</summary>
    Between,

    /// <summary>No value (null, empty text, empty list).</summary>
    IsEmpty,

    /// <summary>Has a value.</summary>
    IsNotEmpty,

    /// <summary>Date is before <c>Value</c>.</summary>
    Before,

    /// <summary>Date is after <c>Value</c>.</summary>
    After,

    /// <summary>Date lies within the last <c>Value</c> days (up to now).</summary>
    InLastDays,
}

/// <summary>Value type of a field (decides the applicable operators).</summary>
public enum FilterValueKind
{
    /// <summary>Single text.</summary>
    Text,

    /// <summary>List of texts.</summary>
    TextList,

    /// <summary>Number.</summary>
    Number,

    /// <summary>Date/time.</summary>
    Date,

    /// <summary>Boolean.</summary>
    Bool,

    /// <summary>Credits (person + role).</summary>
    Credits,
}

/// <summary>Static description of a field.</summary>
/// <param name="Field">Field.</param>
/// <param name="Kind">Value type.</param>
/// <param name="Operators">Applicable operators.</param>
public sealed record FilterFieldInfo(FilterField Field, FilterValueKind Kind, IReadOnlyList<FilterOperator> Operators)
{
    private static readonly FilterOperator[] TextOps =
    [
        FilterOperator.Is, FilterOperator.IsNot, FilterOperator.Contains, FilterOperator.DoesNotContain, FilterOperator.StartsWith,
        FilterOperator.EndsWith, FilterOperator.Regex, FilterOperator.InList, FilterOperator.NotInList, FilterOperator.IsEmpty, FilterOperator.IsNotEmpty,
    ];

    private static readonly FilterOperator[] NumberOps =
    [
        FilterOperator.Is, FilterOperator.IsNot, FilterOperator.GreaterThan, FilterOperator.GreaterOrEqual, FilterOperator.LessThan,
        FilterOperator.LessOrEqual, FilterOperator.Between, FilterOperator.InList, FilterOperator.IsEmpty, FilterOperator.IsNotEmpty,
    ];

    private static readonly FilterOperator[] DateOps =
    [
        FilterOperator.Is, FilterOperator.Before, FilterOperator.After, FilterOperator.Between, FilterOperator.InLastDays,
        FilterOperator.IsEmpty, FilterOperator.IsNotEmpty,
    ];

    private static readonly FilterOperator[] BoolOps = [FilterOperator.Is, FilterOperator.IsNot];

    private static readonly FilterOperator[] CreditOps =
    [
        FilterOperator.Is, FilterOperator.Contains, FilterOperator.Regex, FilterOperator.IsEmpty, FilterOperator.IsNotEmpty,
    ];

    private static readonly Dictionary<FilterField, FilterFieldInfo> Catalog = Build();

    /// <summary>All fields in display order.</summary>
    public static IReadOnlyList<FilterFieldInfo> All { get; } = [.. Catalog.Values.OrderBy(i => (int)i.Field)];

    /// <summary>Description of one field.</summary>
    public static FilterFieldInfo Of(FilterField field) => Catalog[field];

    private static Dictionary<FilterField, FilterFieldInfo> Build()
    {
        var map = new Dictionary<FilterField, FilterFieldInfo>();
        void Add(FilterField field, FilterValueKind kind, FilterOperator[] ops) => map[field] = new FilterFieldInfo(field, kind, ops);

        foreach (var f in new[]
        {
            FilterField.Series, FilterField.Title, FilterField.Publisher, FilterField.Imprint, FilterField.Language, FilterField.AgeRating,
            FilterField.Format, FilterField.ArchiveFormat, FilterField.Extension, FilterField.FileName, FilterField.Root, FilterField.Path,
            FilterField.LastStatus, FilterField.ReadErrorText,
        })
        {
            Add(f, FilterValueKind.Text, TextOps);
        }

        foreach (var f in new[] { FilterField.Genre, FilterField.Tags, FilterField.Characters, FilterField.Teams, FilterField.Locations, FilterField.StoryArc })
        {
            Add(f, FilterValueKind.TextList, TextOps);
        }

        foreach (var f in new[] { FilterField.Number, FilterField.Year, FilterField.Month, FilterField.PageCount, FilterField.FileSize })
        {
            Add(f, FilterValueKind.Number, NumberOps);
        }

        Add(FilterField.Modified, FilterValueKind.Date, DateOps);
        Add(FilterField.Added, FilterValueKind.Date, DateOps);
        Add(FilterField.Contributor, FilterValueKind.Credits, CreditOps);
        foreach (var f in new[]
        {
            FilterField.HasComicInfo, FilterField.HasSourceId, FilterField.ReadError, FilterField.ReadOnly, FilterField.ExtensionMismatch,
            FilterField.HasFrontCover,
        })
        {
            Add(f, FilterValueKind.Bool, BoolOps);
        }

        return map;
    }
}
