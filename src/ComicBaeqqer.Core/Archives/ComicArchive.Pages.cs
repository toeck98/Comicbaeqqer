using System.Globalization;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Core.Archives;

// Page operations (plan 07 section 7.2): remove / add / replace / move.
public sealed partial class ComicArchive
{
    private sealed record PageEdit(List<PageEditItem> Items, Dictionary<int, PageListEditor.Measure> Measures);

    /// <inheritdoc />
    public Task<FileResult> RemovePagesAsync(IReadOnlyList<int> indices, PageOperationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(options);
        return EditPagesAsync(options, (names, covers) =>
        {
            var remove = indices.Distinct().ToHashSet();
            if (remove.Count == 0)
            {
                return Task.FromResult<PageEdit?>(null);
            }

            var bad = remove.Where(i => i < 0 || i >= names.Count).ToList();
            if (bad.Count > 0)
            {
                throw new PageOperationRejectedException(string.Create(CultureInfo.InvariantCulture, $"page index {bad[0]} does not exist (the archive has {names.Count} pages)"));
            }

            var remaining = names.Count - remove.Count;
            if (remaining <= 0)
            {
                throw new PageOperationRejectedException("no pages would be left");
            }

            if (remaining < Math.Max(1, options.MinimumPages))
            {
                throw new PageOperationRejectedException(string.Create(CultureInfo.InvariantCulture, $"only {remaining} pages would be left, the minimum is {options.MinimumPages}"));
            }

            if (!options.AllowRemovingCover && covers.Count > 0 && covers.Any(remove.Contains))
            {
                throw new PageOperationRejectedException("the front cover would be removed");
            }

            var items = Enumerable.Range(0, names.Count).Where(i => !remove.Contains(i)).Select(i => new PageEditItem(i, null, null)).ToList();
            return Task.FromResult<PageEdit?>(new PageEdit(items, []));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<FileResult> AddPageAsync(byte[] data, string fileName, int position, PageOperationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        return EditPagesAsync(options, (names, _) =>
        {
            var extension = ImageExtension(data, fileName);
            if (position < 0 || position > names.Count)
            {
                throw new PageOperationRejectedException(string.Create(CultureInfo.InvariantCulture, $"position {position} is outside 0..{names.Count}"));
            }

            var items = Enumerable.Range(0, names.Count).Select(i => new PageEditItem(i, null, null)).ToList();
            items.Insert(position, new PageEditItem(null, data, extension));
            return Task.FromResult<PageEdit?>(new PageEdit(items, new() { [position] = Measure(data) }));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<FileResult> ReplacePageAsync(int index, byte[] data, string? fileName, PageOperationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        return EditPagesAsync(options, (names, _) =>
        {
            if (index < 0 || index >= names.Count)
            {
                throw new PageOperationRejectedException(string.Create(CultureInfo.InvariantCulture, $"page index {index} does not exist (the archive has {names.Count} pages)"));
            }

            var extension = ImageExtension(data, fileName ?? names[index]);
            var items = Enumerable.Range(0, names.Count).Select(i => i == index ? new PageEditItem(i, data, extension) : new PageEditItem(i, null, null)).ToList();
            return Task.FromResult<PageEdit?>(new PageEdit(items, new() { [index] = Measure(data) }));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<FileResult> MovePageAsync(int from, int to, PageOperationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        return EditPagesAsync(options, (names, _) =>
        {
            if (from < 0 || from >= names.Count || to < 0 || to >= names.Count)
            {
                throw new PageOperationRejectedException(string.Create(CultureInfo.InvariantCulture, $"cannot move page {from} to {to} (the archive has {names.Count} pages)"));
            }

            if (from == to)
            {
                return Task.FromResult<PageEdit?>(null);
            }

            var items = Enumerable.Range(0, names.Count).Select(i => new PageEditItem(i, null, null)).ToList();
            var moved = items[from];
            items.RemoveAt(from);
            items.Insert(to, moved);
            return Task.FromResult<PageEdit?>(new PageEdit(items, []));
        }, cancellationToken);
    }

    private static string ImageExtension(byte[] data, string? fileName)
    {
        if (data.Length == 0)
        {
            throw new PageOperationRejectedException("the image is empty");
        }

        var extension = PageEditPlanner.Extension((fileName ?? "").Replace('\\', '/')).ToLowerInvariant();
        if (extension.Length == 0 || !PageList.DefaultImageExtensions.Contains(extension))
        {
            throw new PageOperationRejectedException($"'{fileName}' is not an image file name");
        }

        return extension;
    }

    private static PageListEditor.Measure Measure(byte[] data) =>
        ImageHeaderReader.TryGetSize(data, out var width, out var height)
            ? new PageListEditor.Measure(data.Length, width, height)
            : new PageListEditor.Measure(data.Length, null, null);

    private static string Normalize(string name) => name.Replace('\\', '/');

    private async Task<FileResult> EditPagesAsync(
        PageOperationOptions options,
        Func<IReadOnlyList<string>, IReadOnlySet<int>, Task<PageEdit?>> edit,
        CancellationToken cancellationToken)
    {
        return await WriteLockedAsync(
            options.ExpectedVersion,
            options.PreserveLastWriteTime,
            async () =>
            {
                var names = PageList.FromEntries(Archiver!.GetEntryNames());
                var tagFormats = new List<(IMetadataFormat Format, byte[] Bytes)>();
                foreach (var format in Formats.Enabled)
                {
                    if (!format.SupportedFields.Contains(MetadataField.Pages) && !format.SupportedFields.Contains(MetadataField.PageCount))
                    {
                        continue;
                    }

                    if (tagFormats.Any(t => string.Equals(t.Format.EntryName, format.EntryName, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue; // formats sharing one entry (Comic Rack / Comic Info XML) are handled once
                    }

                    if (await ReadEntryBytesAsync(format, cancellationToken).ConfigureAwait(false) is { } bytes)
                    {
                        tagFormats.Add((format, bytes));
                    }
                }

                var covers = new HashSet<int>();
                var parsedAny = false;
                foreach (var (format, bytes) in tagFormats)
                {
                    var parsed = format.Read(bytes);
                    if (!parsed.Success)
                    {
                        continue;
                    }

                    parsedAny = true;
                    parsed.Metadata.ApplyDefaultPageList(names);
                    covers.UnionWith(parsed.Metadata.GetCoverPageIndexList());
                }

                if (!parsedAny)
                {
                    covers.Add(0);
                }

                var planned = await edit(names, covers).ConfigureAwait(false);
                if (planned is null)
                {
                    return (null, []);
                }

                var plan = PageEditPlanner.Plan(names, planned.Items, i => Archiver.ReadEntry(names[i], cancellationToken));
                var changes = new ArchiveChangeSet();
                foreach (var (name, content) in plan.Entries)
                {
                    changes.Entries[name] = content;
                }

                var warnings = new List<string>();
                var newToOld = plan.Items.Select(i => i.OldIndex).ToList();
                var written = new Dictionary<string, (IMetadataFormat Format, byte[] Data)>(StringComparer.OrdinalIgnoreCase);
                foreach (var (format, bytes) in tagFormats)
                {
                    var parsed = format.Read(bytes);
                    if (!parsed.Success)
                    {
                        warnings.Add($"The page list of '{format.EntryName}' was not updated: {parsed.Error}");
                        continue;
                    }

                    // A replaced page keeps its list entry (type, bookmark) but gets new measurements.
                    PageListEditor.Apply(parsed.Metadata, names, plan.NewNames, newToOld, planned.Measures);
                    var result = format.Write(parsed.Metadata, bytes);
                    warnings.AddRange(result.Warnings);
                    changes.Entries[format.EntryName] = result.Data;
                    written[format.EntryName] = (format, result.Data);
                }

                var expectedNames = plan.NewNames.Select(Normalize).ToList();
                var pageEntries = plan.Entries.Where(e => e.Value is not null).ToList();
                changes.Verify = archiver =>
                {
                    var actual = PageList.FromEntries(archiver.GetEntryNames()).Select(Normalize).ToList();
                    if (!actual.SequenceEqual(expectedNames, StringComparer.Ordinal))
                    {
                        return false;
                    }

                    foreach (var (name, content) in pageEntries)
                    {
                        if (!archiver.ReadEntry(name).AsSpan().SequenceEqual(content))
                        {
                            return false;
                        }
                    }

                    foreach (var (entryName, (format, data)) in written)
                    {
                        var name = FindRootEntry(archiver, entryName);
                        if (name is null)
                        {
                            return false;
                        }

                        var stored = archiver.ReadEntry(name);
                        if (!stored.AsSpan().SequenceEqual(data) || !format.IsValid(stored) || !format.Read(stored).Success)
                        {
                            return false;
                        }
                    }

                    return true;
                };
                if (plan.Renumbered)
                {
                    warnings.Add("The page files were renumbered to keep the natural order.");
                }

                return (changes, warnings);
            },
            options.DryRun,
            cancellationToken,
            "change pages of").ConfigureAwait(false);
    }
}
