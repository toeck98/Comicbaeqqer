using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>
/// One resolved reading list entry for the project creation: a file or (File = null) a placeholder
/// (docs/plans/03-projektansicht.md "Letzte Ausbaustufe"). Entries the user skipped are simply not passed.
/// </summary>
/// <param name="Book">List entry.</param>
/// <param name="Position">0-based reading order in the list.</param>
/// <param name="File">Assigned file; null = placeholder ("fehlt im Bestand").</param>
public sealed record ReadingListImportEntry(ReadingListBook Book, int Position, FileLocation? File);

/// <summary>Creates projects from resolved reading lists and writes the CSV of missing issues (CBL import, last feature).</summary>
public static class ReadingListImporter
{
    /// <summary>CSV column separator (same as the project export, opens directly in German Excel).</summary>
    public const char CsvSeparator = ';';

    /// <summary>
    /// Creates a project named like the reading list; files and placeholders end up in list order
    /// (<see cref="ReadingListImportEntry.Position"/>). The project is removed again if anything fails.
    /// </summary>
    public static async Task<Project> CreateProjectAsync(IProjectStore store, string name, string? owner, IReadOnlyList<ReadingListImportEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(entries);
        var ordered = entries.OrderBy(e => e.Position).ToList();
        var project = await store.CreateAsync(name, null, owner, false, cancellationToken).ConfigureAwait(false);
        try
        {
            var files = ordered.Where(e => e.File is not null).Select(e => e.File!).ToList();
            if (files.Count > 0)
            {
                await store.AddFilesAsync(project.Id, files, cancellationToken).ConfigureAwait(false);
            }

            var missing = ordered.Where(e => e.File is null).ToList();
            if (missing.Count > 0)
            {
                // Sort orders are the list positions so that the placeholders keep their relative order when read back.
                await store.AddPlaceholdersAsync(
                    project.Id,
                    [.. missing.Select(e => (new ProjectPlaceholder(e.Book.Series, e.Book.Number, e.Book.Volume, e.Book.Year, e.Book.Databases), e.Position))],
                    cancellationToken).ConfigureAwait(false);
            }

            var items = await store.GetItemsAsync(project.Id, cancellationToken).ConfigureAwait(false);
            var byLocation = new Dictionary<FileLocation, Guid>(FileLocation.Comparer);
            foreach (var item in items.Where(i => i.Location is not null))
            {
                byLocation.TryAdd(item.Location!, item.ItemId);
            }

            var placeholders = new Queue<Guid>(items.Where(i => i.Location is null).OrderBy(i => i.SortOrder).Select(i => i.ItemId));
            var order = new List<Guid>(items.Count);
            var used = new HashSet<Guid>();
            foreach (var entry in ordered)
            {
                Guid id;
                if (entry.File is { } file)
                {
                    if (!byLocation.TryGetValue(file, out id))
                    {
                        continue;
                    }
                }
                else if (!placeholders.TryDequeue(out id))
                {
                    continue;
                }

                if (used.Add(id))
                {
                    order.Add(id);
                }
            }

            foreach (var item in items.Where(i => !used.Contains(i.ItemId)))
            {
                order.Add(item.ItemId);
            }

            await store.ReorderAsync(project.Id, order, cancellationToken).ConfigureAwait(false);
            return (await store.GetProjectAsync(project.Id, cancellationToken).ConfigureAwait(false)) ?? project;
        }
        catch
        {
            try
            {
                await store.DeleteAsync(project.Id, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best effort cleanup; the original error is more useful.
            }

            throw;
        }
    }

    /// <summary>Writes the list of missing issues as CSV (UTF-8 with BOM, ';' separated): Nr., Serie, Heft, Band, Jahr, Comic-Vine-ID.</summary>
    public static async Task WriteMissingCsvAsync(IEnumerable<ReadingListImportEntry> missing, Stream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(missing);
        ArgumentNullException.ThrowIfNull(target);
        await using var writer = new StreamWriter(target, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 4096, leaveOpen: true) { NewLine = "\r\n" };
        await writer.WriteLineAsync(string.Join(CsvSeparator, "Nr.", "Serie", "Heft", "Band", "Jahr", "Comic-Vine-ID")).ConfigureAwait(false);
        foreach (var entry in missing.OrderBy(e => e.Position))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cv = entry.Book.Databases.FirstOrDefault(d => string.Equals(d.Name, "cv", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(d.IssueId))?.IssueId;
            await writer.WriteLineAsync(string.Join(
                CsvSeparator,
                (entry.Position + 1).ToString(CultureInfo.InvariantCulture),
                Escape(entry.Book.Series),
                Escape(entry.Book.Number),
                Escape(entry.Book.Volume),
                Escape(entry.Book.Year),
                Escape(cv))).ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        // Neutralise spreadsheet formulas, then quote when needed.
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([CsvSeparator, '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
