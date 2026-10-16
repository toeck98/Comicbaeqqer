using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services.Projects;

/// <summary>What happens to a reading list entry when the project is created.</summary>
public enum ReadingListRowAction
{
    /// <summary>Use <see cref="ReadingListImportRow.Chosen"/>.</summary>
    File,

    /// <summary>Keep the entry as placeholder ("fehlt im Bestand").</summary>
    Placeholder,

    /// <summary>Leave the entry out of the project.</summary>
    Skip,
}

/// <summary>
/// One row of the import preview (plan 03 "Vorschau-Dialog"): the match plus the user's decision. Unambiguous matches are
/// preselected; ambiguous ones (<see cref="ReadingListMatchKind.Multiple"/>) are never chosen automatically and stay
/// placeholders until the user picks a candidate.
/// </summary>
public sealed class ReadingListImportRow
{
    private readonly List<FileLocation> _options;

    /// <summary>Creates the row with the default decision for the match kind.</summary>
    public ReadingListImportRow(ReadingListMatch match)
    {
        Match = match ?? throw new ArgumentNullException(nameof(match));
        _options = [.. match.Candidates.Select(c => c.Location)];
        if (match.Kind is ReadingListMatchKind.IssueId or ReadingListMatchKind.SeriesNumberYear or ReadingListMatchKind.Uncertain && _options.Count == 1)
        {
            Chosen = _options[0];
            Action = ReadingListRowAction.File;
        }
        else
        {
            Action = ReadingListRowAction.Placeholder;
        }
    }

    /// <summary>The matcher result.</summary>
    public ReadingListMatch Match { get; }

    /// <summary>Decision.</summary>
    public ReadingListRowAction Action { get; private set; }

    /// <summary>Chosen file when <see cref="Action"/> is <see cref="ReadingListRowAction.File"/>.</summary>
    public FileLocation? Chosen { get; private set; }

    /// <summary>Candidate files plus manually assigned ones.</summary>
    public IReadOnlyList<FileLocation> Options => _options;

    /// <summary>True when the user still has to decide (several candidates, nothing chosen, not skipped).</summary>
    public bool NeedsChoice => Match.Kind == ReadingListMatchKind.Multiple && Action == ReadingListRowAction.Placeholder;

    /// <summary>Chooses one of the options (or a manually assigned file, which is added to the options).</summary>
    public void Choose(FileLocation file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!_options.Contains(file, FileLocation.Comparer))
        {
            _options.Add(file);
        }

        Chosen = _options.First(o => FileLocation.Comparer.Equals(o, file));
        Action = ReadingListRowAction.File;
    }

    /// <summary>Keeps the entry as placeholder.</summary>
    public void UsePlaceholder()
    {
        Action = ReadingListRowAction.Placeholder;
        Chosen = null;
    }

    /// <summary>Leaves the entry out.</summary>
    public void Skip()
    {
        Action = ReadingListRowAction.Skip;
        Chosen = null;
    }

    /// <summary>The entry for the project creation; null when skipped.</summary>
    public ReadingListImportEntry? ToEntry() => Action switch
    {
        ReadingListRowAction.Skip => null,
        ReadingListRowAction.File when Chosen is not null => new ReadingListImportEntry(Match.Book, Match.Position, Chosen),
        _ => new ReadingListImportEntry(Match.Book, Match.Position, null),
    };

    /// <summary>German label of the match kind for the preview table.</summary>
    public static string KindLabel(ReadingListMatchKind kind) => kind switch
    {
        ReadingListMatchKind.IssueId => "ID",
        ReadingListMatchKind.SeriesNumberYear => "Serie + Nr. + Jahr",
        ReadingListMatchKind.Uncertain => "unsicher",
        ReadingListMatchKind.Multiple => "mehrere",
        _ => "nicht gefunden",
    };

    /// <summary>Display text of a list entry, e.g. "Secret Wars #1 (2015)".</summary>
    public static string BookLabel(ReadingListBook book)
    {
        var text = string.IsNullOrWhiteSpace(book.Series) ? "(ohne Serie)" : book.Series!;
        if (!string.IsNullOrWhiteSpace(book.Number))
        {
            text += " #" + book.Number;
        }

        var year = book.Year ?? book.Volume;
        return string.IsNullOrWhiteSpace(year) ? text : text + " (" + year + ")";
    }

    /// <summary>Builds the rows of a match list.</summary>
    public static IReadOnlyList<ReadingListImportRow> From(IEnumerable<ReadingListMatch> matches) =>
        [.. matches.OrderBy(m => m.Position).Select(m => new ReadingListImportRow(m))];

    /// <summary>Candidate display, "Freigabe:/Pfad".</summary>
    public static string Display(IndexEntry entry) => entry.Location.ToString();
}
