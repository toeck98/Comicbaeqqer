using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.History;

namespace ComicBaeqqer.Web.Services;

/// <summary>What to restore (plan 07 7.1): the given change log entries, either as a whole version or selected fields only.</summary>
public sealed record RestoreRequest
{
    /// <summary>Entries to go back to (the state BEFORE each entry is restored; the oldest entry per file wins).</summary>
    public required IReadOnlyList<long> EntryIds { get; init; }

    /// <summary>Field names (<see cref="MetadataField"/>) to restore; null = the whole version (the stored original tag files).</summary>
    public IReadOnlyCollection<string>? Fields { get; init; }
}

/// <summary>One field of a restore preview: current value -> value to restore.</summary>
public sealed record RestoreLine(string Field, string Label, string? Current, string? Then, bool Unchanged, int LaterChanges, long SourceEntryId)
{
    /// <summary>Hint when the field changed again after the entry; null when not.</summary>
    public string? ConflictText => LaterChanges <= 0
        ? null
        : "Feld wurde danach noch " + (LaterChanges == 1 ? "einmal" : LaterChanges.ToString(CultureInfo.InvariantCulture) + "-mal") + " geändert, aktueller Wert: " + (Current ?? "(leer)");
}

/// <summary>Restore plan of one file.</summary>
public sealed record RestoreFilePlan
{
    /// <summary>Display name (current name of the file).</summary>
    public required string DisplayName { get; init; }

    /// <summary>Current full path (via the path history); null when the file cannot be found.</summary>
    public string? FullPath { get; init; }

    /// <summary>Entries of this file that take part.</summary>
    public IReadOnlyList<long> EntryIds { get; init; } = [];

    /// <summary>Why nothing can be restored ("Datei nicht mehr vorhanden", read-only share ...); null = restorable.</summary>
    public string? Problem { get; init; }

    /// <summary>True when the file was changed after the newest selected entry (whole version restore warning).</summary>
    public bool ChangedSince { get; init; }

    /// <summary>Fields that differ (whole version) or were requested (single fields).</summary>
    public IReadOnlyList<RestoreLine> Lines { get; init; } = [];

    /// <summary>True when something would be written.</summary>
    public bool HasWork => Problem is null && (Whole ? Lines.Count > 0 || RestoresForeignComment : Lines.Any(l => !l.Unchanged));

    /// <summary>Whole version restore.</summary>
    public bool Whole { get; init; }

    /// <summary>True when the restore also gives back a foreign archive comment that a ComicBookLover write replaced.</summary>
    public bool RestoresForeignComment { get; init; }
}

/// <summary>Preview of a restore (alt -> neu per file and field).</summary>
public sealed record RestorePreview(IReadOnlyList<RestoreFilePlan> Files, bool Whole)
{
    /// <summary>Anything to apply?</summary>
    public bool HasWork => Files.Any(f => f.HasWork);
}

/// <summary>Result of applying a restore.</summary>
public sealed record RestoreOutcome(IReadOnlyList<FileResult> Results)
{
    /// <summary>Number of files restored.</summary>
    public int Succeeded => Results.Count(r => r.Status == OperationStatus.Success);

    /// <summary>Number of files that could not be restored.</summary>
    public int Failed => Results.Count(r => r.Status != OperationStatus.Success && r.Status != OperationStatus.Skipped);
}

/// <summary>
/// Restores files from the change log (plan 07 7.1, E2): whole versions (stored original tag files), selected single fields (also for
/// many files at once), trash items. Every restore is itself a logged change (<see cref="ChangeAction.Restore"/>). Files that were moved
/// or renamed are found through the path history. Registered as a singleton in the web DI extensions.
/// </summary>
public sealed class HistoryRestoreService
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IChangeLog _log;
    private readonly IComicArchiveFactory _archives;
    private readonly IMetadataFormatRegistry _formats;
    private readonly IFileAccessPolicy _policy;
    private readonly IPageOperationService _pages;

    /// <summary>Creates the service.</summary>
    public HistoryRestoreService(IChangeLog log, IComicArchiveFactory archives, IMetadataFormatRegistry formats, IFileAccessPolicy policy, IPageOperationService pages)
    {
        _pages = pages;
        _log = log;
        _archives = archives;
        _formats = formats;
        _policy = policy;
    }

    /// <summary>Label of a field name for the UI.</summary>
    public static string LabelOf(string field) =>
        Enum.TryParse<MetadataField>(field, out var f) && Enum.IsDefined(f) ? MetadataFieldInfo.Get(f).Label : field;

    /// <summary>Builds the preview (alt -> neu, conflicts, missing files) without writing anything.</summary>
    public async Task<RestorePreview> PreviewAsync(RestoreRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var whole = request.Fields is null;
        var groups = await GroupAsync(request, cancellationToken).ConfigureAwait(false);
        var files = new List<RestoreFilePlan>();
        foreach (var group in groups)
        {
            files.Add(await PlanAsync(group, request, whole, cancellationToken).ConfigureAwait(false));
        }

        return new RestorePreview(files, whole);
    }

    /// <summary>
    /// Applies the restore. <paramref name="excludedKeys"/> are <see cref="LineKey"/>s of preview lines the user unchecked (single fields only);
    /// <paramref name="force"/> also restores whole versions of files that changed after the entry.
    /// </summary>
    public async Task<RestoreOutcome> ApplyAsync(RestoreRequest request, IReadOnlySet<string>? excludedKeys, bool force, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var whole = request.Fields is null;
        var groups = await GroupAsync(request, cancellationToken).ConfigureAwait(false);
        var results = new List<FileResult>();
        using var scope = ChangeLogContext.Push(new ChangeLogScope { ActionOverride = ChangeAction.Restore });
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plan = await PlanAsync(group, request, whole, cancellationToken).ConfigureAwait(false);
            var name = plan.DisplayName;
            if (plan.Problem is not null)
            {
                results.Add(new FileResult(plan.FullPath ?? name, OperationStatus.Skipped, $"{name}: {plan.Problem}") { Detail = "problem" });
                continue;
            }

            if (!plan.HasWork)
            {
                results.Add(new FileResult(plan.FullPath!, OperationStatus.Skipped, $"{name}: nichts zu tun, der Stand stimmt bereits überein.") { Detail = "unchanged" });
                continue;
            }

            if (whole && plan.ChangedSince && !force)
            {
                results.Add(new FileResult(plan.FullPath!, OperationStatus.Skipped, $"{name}: Datei wurde danach noch geändert, nicht wiederhergestellt.") { Detail = "changed-since" });
                continue;
            }

            try
            {
                var result = whole
                    ? await RestoreWholeAsync(group, plan, cancellationToken).ConfigureAwait(false)
                    : await RestoreFieldsAsync(group, plan, excludedKeys, cancellationToken).ConfigureAwait(false);
                results.Add(result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
            {
                results.Add(FileResult.Fail(plan.FullPath!, OperationStatus.WriteFailed, $"{name}: {ex.Message}"));
            }
        }

        return new RestoreOutcome(results);
    }

    /// <summary>Key identifying a preview line (file + field) for the exclusion set of <see cref="ApplyAsync"/>.</summary>
    public static string LineKey(string? fullPath, string field) => (fullPath ?? "") + "\u0001" + field;

    /// <summary>Trash blobs (removed images, original before conversion) of an entry that are still available.</summary>
    public async Task<IReadOnlyList<ChangeBlob>> GetTrashAsync(long entryId, CancellationToken cancellationToken) =>
        [.. (await _log.GetBlobsAsync(entryId, cancellationToken).ConfigureAwait(false)).Where(b => b.Kind != ChangeBlobKind.OriginalTags && b.Area == HistoryArea.Trash)];

    /// <summary>
    /// Brings a trash item back: an original file is copied next to the converted file (never overwriting), a removed image is inserted into its
    /// archive again as a page at its old position (through the page operations, logged as "image added"; a replaced image is swapped back); only when the archive no longer
    /// exists it is saved into a folder "&lt;archive&gt; (Papierkorb)" beside the archive (a logged restore).
    /// </summary>
    public async Task<FileResult> RestoreTrashAsync(ChangeBlob blob, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var source = await _log.GetBlobPathAsync(blob.Id, cancellationToken).ConfigureAwait(false);
        if (source is null || !File.Exists(source))
        {
            return FileResult.Fail(blob.Name, OperationStatus.ReadFailed, "Der Papierkorb-Eintrag ist abgelaufen oder nicht mehr vorhanden.");
        }

        var entry = await _log.GetAsync(blob.EntryId, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return FileResult.Fail(blob.Name, OperationStatus.ReadFailed, "Der Papierkorb-Eintrag gehört zu keinem Protokolleintrag.");
        }

        var stored = entry.Before;
        var archivePath = await _log.ResolveCurrentPathAsync(entry.After ?? stored, entry.TimestampUtc, cancellationToken).ConfigureAwait(false)
            ?? _log.ToFullPath(entry.After ?? stored);
        var originalPath = _log.ToFullPath(stored) ?? archivePath;
        if (originalPath is null && archivePath is null)
        {
            return FileResult.Fail(blob.Name, OperationStatus.ReadFailed, "Die Datei ist nicht mehr auffindbar (Freigabe unbekannt).");
        }

        if (blob.Kind == ChangeBlobKind.TrashImage && archivePath is not null && (File.Exists(archivePath) || Directory.Exists(archivePath)))
        {
            return await RestoreImageAsPageAsync(blob, source, archivePath, entry.Action == ChangeAction.ReplaceImage, cancellationToken).ConfigureAwait(false);
        }

        var directory = Path.GetDirectoryName(archivePath ?? originalPath!)!;
        var targetDirectory = blob.Kind == ChangeBlobKind.TrashImage
            ? Path.Combine(directory, Path.GetFileNameWithoutExtension(archivePath ?? originalPath!) + " (Papierkorb)")
            : directory;
        var denied = WriteDenied(targetDirectory);
        if (denied is not null)
        {
            return FileResult.Fail(blob.Name, OperationStatus.WriteFailed, denied);
        }

        var target = UniqueName(targetDirectory, Path.GetFileName(blob.Name));
        var recordedPath = originalPath ?? archivePath!;
        return await _log.RecordMoveAsync(recordedPath, ChangeAction.Restore, () =>
        {
            Directory.CreateDirectory(targetDirectory);
            File.Copy(source, target);
            return Task.FromResult(FileResult.Ok(recordedPath, $"Aus dem Papierkorb wiederhergestellt: {Path.GetFileName(target)}") with { NewPath = target, Detail = "trash" });
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FileResult> RestoreImageAsPageAsync(ChangeBlob blob, string source, string archivePath, bool replaced, CancellationToken cancellationToken)
    {
        var denied = WriteDenied(archivePath);
        if (denied is not null)
        {
            return FileResult.Fail(archivePath, OperationStatus.WriteFailed, $"Das Bild kann nicht ins Archiv zurückgelegt werden: {denied}.");
        }

        int count;
        try
        {
            using var archive = _archives.Open(archivePath);
            count = archive.PageCount;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ComicBaeqqerException)
        {
            return FileResult.Fail(archivePath, OperationStatus.ReadFailed, $"Das Archiv kann nicht gelesen werden: {ex.Message}");
        }

        // The old index is kept in the format id of the trash blob; a changed page count or an old entry without index puts it at the end / clamps it.
        var position = int.TryParse(blob.FormatId, NumberStyles.None, CultureInfo.InvariantCulture, out var old) ? Math.Clamp(old, 0, count) : count;
        var data = await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
        var name = Path.GetFileName(archivePath);

        // A replaced image (e.g. a cover) is swapped back instead of adding a second page; the image that replaced it goes to the trash.
        var result = replaced && count > 0
            ? await _pages.ReplacePageAsync(archivePath, Math.Min(position, count - 1), data, blob.Name, cancellationToken).ConfigureAwait(false)
            : await _pages.AddPageAsync(archivePath, data, blob.Name, position, cancellationToken).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success)
        {
            return result with
            {
                Message = replaced && count > 0 ? $"Seite {Math.Min(position, count - 1) + 1} in '{name}' wieder zurückgetauscht." : $"Als Seite {position + 1} in '{name}' wieder eingefügt.",
                Detail = "trash-page",
            };
        }

        var reason = result.Detail switch
        {
            "read-only" => "das Archiv ist schreibgeschützt",
            "needs-conversion" => "das Archiv (RAR) muss zuerst konvertiert werden",
            "modified-externally" => "das Archiv wurde zwischenzeitlich geändert",
            _ => result.Message ?? result.Status.ToString(),
        };
        return result with { Message = $"Das Bild konnte nicht in '{name}' eingefügt werden: {reason}." };
    }

    // ------------------------------------------------------------------ planning

    private sealed record Group(string? Path, string DisplayName, string? Problem, List<ChangeLogEntry> Entries);

    private async Task<List<Group>> GroupAsync(RestoreRequest request, CancellationToken cancellationToken)
    {
        var entries = new List<ChangeLogEntry>();
        foreach (var id in request.EntryIds.Distinct())
        {
            var entry = await _log.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (entry is { State: ChangeState.Done, Formats.Count: > 0 })
            {
                entries.Add(entry);
            }
        }

        var groups = new List<Group>();
        foreach (var entry in entries.OrderBy(e => e.Id))
        {
            var stored = entry.After ?? entry.Before;
            var current = await _log.ResolveCurrentPathAsync(stored, entry.TimestampUtc, cancellationToken).ConfigureAwait(false) ?? _log.ToFullPath(stored);
            var display = current is null ? stored.Path : Path.GetFileName(current);
            var index = groups.FindIndex(g => g.Path is not null && current is not null ? PathComparer.Equals(g.Path, current) : g.Path is null && current is null && g.DisplayName == display);
            if (index >= 0)
            {
                groups[index].Entries.Add(entry);
                continue;
            }

            string? problem = null;
            if (current is null || (!File.Exists(current) && !Directory.Exists(current)))
            {
                problem = "Datei nicht mehr vorhanden";
            }
            else if (WriteDenied(current) is { } denied)
            {
                problem = denied;
            }

            groups.Add(new Group(current, display, problem, [entry]));
        }

        return groups;
    }

    private string? WriteDenied(string path)
    {
        var root = _policy.Roots.Where(r => IsInside(r.FullPath, path)).OrderByDescending(r => r.FullPath.Length).FirstOrDefault();
        if (root is null)
        {
            return "Pfad liegt außerhalb der Freigaben";
        }

        return root.ReadOnly ? "Freigabe ist schreibgeschützt" : null;
    }

    private static bool IsInside(string root, string path)
    {
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var p = Path.GetFullPath(path);
        return PathComparer.Equals(p, r) || p.StartsWith(r + Path.DirectorySeparatorChar, PathComparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static string PrimaryFormat(ChangeLogEntry entry) => entry.FormatId ?? entry.Formats[0];

    private async Task<IReadOnlyDictionary<string, string?>> ThenAsync(ChangeLogEntry entry, string formatId, CancellationToken cancellationToken)
    {
        var md = await ThenMetadataAsync(entry, formatId, cancellationToken).ConfigureAwait(false);
        return ChangeLogRecording.SnapshotFields(md);
    }

    private async Task<GenericMetadata> ThenMetadataAsync(ChangeLogEntry entry, string formatId, CancellationToken cancellationToken)
    {
        var blobs = await _log.GetBlobsAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        var blob = blobs.FirstOrDefault(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == formatId);
        if (blob is null)
        {
            return new GenericMetadata();
        }

        var bytes = await _log.ReadBlobAsync(blob.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The stored original '{blob.Name}' is missing from the change log.");
        var format = _formats.Find(formatId) ?? throw new InvalidOperationException($"Unknown tag format '{formatId}'.");
        var read = format.Read(bytes);
        return read.Success ? read.Metadata : throw new InvalidOperationException($"The stored original '{blob.Name}' cannot be read: {read.Error}");
    }

    private async Task<IReadOnlyDictionary<string, string?>> CurrentAsync(string path, string formatId, CancellationToken cancellationToken)
    {
        using var archive = _archives.Open(path);
        if (!archive.HasTags(formatId))
        {
            return new Dictionary<string, string?>();
        }

        var read = await archive.ReadTagsAsync(formatId, cancellationToken).ConfigureAwait(false);
        return read.Success ? ChangeLogRecording.SnapshotFields(read.Metadata) : new Dictionary<string, string?>();
    }

    private static string? Norm(string? v) => string.IsNullOrEmpty(v) ? null : v;

    private async Task<RestoreFilePlan> PlanAsync(Group group, RestoreRequest request, bool whole, CancellationToken cancellationToken)
    {
        var ids = group.Entries.Select(e => e.Id).ToList();
        if (group.Problem is not null)
        {
            return new RestoreFilePlan { DisplayName = group.DisplayName, FullPath = group.Path, EntryIds = ids, Problem = group.Problem, Whole = whole };
        }

        try
        {
            var path = group.Path!;
            var oldest = group.Entries[0];
            var primary = PrimaryFormat(oldest);
            var current = await CurrentAsync(path, primary, cancellationToken).ConfigureAwait(false);
            var selected = ids.ToHashSet();
            var newest = group.Entries[^1];
            var later = await LaterEntriesAsync(path, newest.Id, selected, cancellationToken).ConfigureAwait(false);
            var lines = new List<RestoreLine>();
            if (whole)
            {
                var then = await ThenAsync(oldest, primary, cancellationToken).ConfigureAwait(false);
                foreach (var name in then.Keys.Concat(current.Keys).Distinct(StringComparer.Ordinal))
                {
                    var now = Norm(current.GetValueOrDefault(name));
                    var was = Norm(then.GetValueOrDefault(name));
                    if (!string.Equals(now, was, StringComparison.Ordinal))
                    {
                        lines.Add(new RestoreLine(name, LabelOf(name), now, was, false, 0, oldest.Id));
                    }
                }

                var changedSince = later.Count > 0
                    || (newest.VersionAfter is { } recorded && FileVersion.Of(path) is { } now2 && !now2.Equals(recorded));
                var oldestBlobs = await _log.GetBlobsAsync(oldest.Id, cancellationToken).ConfigureAwait(false);
                var foreign = oldestBlobs.Any(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == ArchiveComment.FormatId);
                return new RestoreFilePlan { DisplayName = group.DisplayName, FullPath = path, EntryIds = ids, Whole = true, ChangedSince = changedSince, Lines = lines, RestoresForeignComment = foreign };
            }

            var fieldCache = new Dictionary<long, IReadOnlyList<ChangeFieldValue>>();
            async Task<IReadOnlyList<ChangeFieldValue>> FieldsOf(long id)
            {
                if (!fieldCache.TryGetValue(id, out var f))
                {
                    f = await _log.GetFieldsAsync(id, cancellationToken).ConfigureAwait(false);
                    fieldCache[id] = f;
                }

                return f;
            }

            foreach (var name in request.Fields!.Distinct(StringComparer.Ordinal))
            {
                ChangeLogEntry? source = null;
                foreach (var entry in group.Entries)
                {
                    if ((await FieldsOf(entry.Id).ConfigureAwait(false)).Any(f => f.Field == name))
                    {
                        source = entry;
                        break;
                    }
                }

                if (source is null)
                {
                    continue;
                }

                var then = await ThenAsync(source, PrimaryFormat(source), cancellationToken).ConfigureAwait(false);
                var was = Norm(then.GetValueOrDefault(name));
                var now = Norm(current.GetValueOrDefault(name));
                var laterCount = 0;
                foreach (var l in later.Where(l => l.Id > source.Id))
                {
                    if ((await FieldsOf(l.Id).ConfigureAwait(false)).Any(f => f.Field == name))
                    {
                        laterCount++;
                    }
                }

                lines.Add(new RestoreLine(name, LabelOf(name), now, was, string.Equals(now, was, StringComparison.Ordinal), laterCount, source.Id));
            }

            return new RestoreFilePlan { DisplayName = group.DisplayName, FullPath = path, EntryIds = ids, Whole = false, Lines = lines };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
        {
            return new RestoreFilePlan { DisplayName = group.DisplayName, FullPath = group.Path, EntryIds = ids, Problem = ex.Message, Whole = whole };
        }
    }

    private async Task<List<ChangeLogEntry>> LaterEntriesAsync(string path, long afterId, HashSet<long> exclude, CancellationToken cancellationToken)
    {
        var all = await _log.QueryAsync(new ChangeLogQuery { FilePath = path, OldestFirst = true, BeforeId = afterId, States = [ChangeState.Done], Limit = 500 }, cancellationToken).ConfigureAwait(false);
        return [.. all.Where(e => e.Id > afterId && !exclude.Contains(e.Id))];
    }

    // ------------------------------------------------------------------ writing

    private async Task<FileResult> RestoreWholeAsync(Group group, RestoreFilePlan plan, CancellationToken cancellationToken)
    {
        var path = plan.FullPath!;
        var oldest = group.Entries[0];
        var version = FileVersion.Of(path);
        var newest = group.Entries[^1];
        var later = await LaterEntriesAsync(path, newest.Id, group.Entries.Select(e => e.Id).ToHashSet(), cancellationToken).ConfigureAwait(false);
        var pagesChanged = later.Any(e => e.Action is ChangeAction.AddImage or ChangeAction.RemoveImages or ChangeAction.ReplaceImage or ChangeAction.MoveImage);
        var result = await _log.RecordTagWriteAsync(_archives, path, ChangeAction.Restore, oldest.Formats, async () =>
        {
            using var archive = _archives.Open(path);
            var blobs = await _log.GetBlobsAsync(oldest.Id, cancellationToken).ConfigureAwait(false);
            var foreignBlob = blobs.FirstOrDefault(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == ArchiveComment.FormatId);
            var first = true;
            foreach (var format in oldest.Formats)
            {
                byte[]? original = null;
                var blob = blobs.FirstOrDefault(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == format);
                if (blob is not null)
                {
                    original = await _log.ReadBlobAsync(blob.Id, cancellationToken).ConfigureAwait(false);
                    if (original is null)
                    {
                        return FileResult.Fail(path, OperationStatus.WriteFailed, $"{plan.DisplayName}: das gespeicherte Original '{blob.Name}' fehlt im Änderungsprotokoll.");
                    }
                }

                var options = new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = first ? version : FileVersion.Of(path) };
                first = false;
                if (original is not null)
                {
                    original = await RebuildPageListAsync(archive, format, original, pagesChanged, cancellationToken).ConfigureAwait(false);
                }

                var targetFormat = format;
                if (foreignBlob is not null && original is null && string.Equals(format, "cbl", StringComparison.Ordinal))
                {
                    // the ComicBookLover write replaced a foreign archive comment: give that comment back (this also removes the block)
                    original = await _log.ReadBlobAsync(foreignBlob.Id, cancellationToken).ConfigureAwait(false);
                    if (original is null)
                    {
                        return FileResult.Fail(path, OperationStatus.WriteFailed, $"{plan.DisplayName}: der gespeicherte Archivkommentar fehlt im Änderungsprotokoll.");
                    }

                    targetFormat = ArchiveComment.FormatId;
                }

                var written = await archive.WriteRawTagsAsync(targetFormat, original, options, cancellationToken).ConfigureAwait(false);
                if (written.Status != OperationStatus.Success)
                {
                    return FileResult.Fail(path, written.Status == OperationStatus.Skipped ? OperationStatus.WriteFailed : written.Status, written.Message ?? $"{plan.DisplayName}: Schreiben des Originals fehlgeschlagen.");
                }
            }

            return FileResult.Ok(path, $"{plan.DisplayName}: Stand vor {oldest.TimestampUtc.ToLocalTime():dd.MM. HH:mm} wiederhergestellt.");
        }, cancellationToken).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success)
        {
            await _log.MarkRevertedAsync(plan.EntryIds, CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Brings the page list of a stored original in line with the CURRENT archive (plan 15 H1, item 6): after page operations the stored list
    /// would name pages that no longer exist. The current list (kept up to date by the page operations) replaces the stored one; the rest of the
    /// original is kept (the original is the template of the write).
    /// </summary>
    private async Task<byte[]> RebuildPageListAsync(IComicArchive archive, string formatId, byte[] original, bool pagesChanged, CancellationToken cancellationToken)
    {
        var format = _formats.Find(formatId);
        if (format is null)
        {
            return original;
        }

        var read = format.Read(original);
        if (!read.Success)
        {
            return original;
        }

        var md = read.Metadata;
        var count = archive.PageCount;
        if (md.Pages.Count == 0 && md.PageCount is null)
        {
            return original;
        }

        var stale = pagesChanged || (md.Pages.Count > 0 && md.Pages.Count != count) || (md.PageCount ?? count) != count;
        if (!stale)
        {
            return original;
        }

        if (md.Pages.Count == 0)
        {
            md.PageCount = count;
        }
        else
        {
            var current = archive.HasTags(formatId) ? await archive.ReadTagsAsync(formatId, cancellationToken).ConfigureAwait(false) : null;
            if (current is { Success: true } c && c.Metadata.Pages.Count > 0)
            {
                md.Pages = c.Metadata.Pages;
                md.PageCount = c.Metadata.PageCount ?? count;
            }
            else
            {
                md.Pages = [];
                md.ApplyDefaultPageList(archive.GetPageNames());
            }
        }

        return format.Write(md, original).Data;
    }

    private async Task<FileResult> RestoreFieldsAsync(Group group, RestoreFilePlan plan, IReadOnlySet<string>? excludedKeys, CancellationToken cancellationToken)
    {
        var path = plan.FullPath!;
        var lines = plan.Lines.Where(l => !l.Unchanged && excludedKeys?.Contains(LineKey(path, l.Field)) != true).ToList();
        if (lines.Count == 0)
        {
            return new FileResult(path, OperationStatus.Skipped, $"{plan.DisplayName}: keine Felder ausgewählt.") { Detail = "unchanged" };
        }

        var oldest = group.Entries[0];
        var version = FileVersion.Of(path);
        var formats = oldest.Formats;
        var entries = group.Entries.ToDictionary(e => e.Id);
        var thenCache = new Dictionary<(long, string), GenericMetadata>();
        return await _log.RecordTagWriteAsync(_archives, path, ChangeAction.Restore, formats, async () =>
        {
            using var archive = _archives.Open(path);
            var first = true;
            foreach (var format in formats)
            {
                var supported = _formats.Find(format)?.SupportedFields;
                var read = archive.HasTags(format) ? await archive.ReadTagsAsync(format, cancellationToken).ConfigureAwait(false) : null;
                var md = read is { Success: true } ? read.Metadata : new GenericMetadata();
                var touched = false;
                foreach (var line in lines)
                {
                    if (!Enum.TryParse<MetadataField>(line.Field, out var field) || (supported is not null && !supported.Contains(field)))
                    {
                        continue;
                    }

                    var source = entries[line.SourceEntryId];
                    if (!thenCache.TryGetValue((source.Id, format), out var then))
                    {
                        then = await ThenMetadataAsync(source, format, cancellationToken).ConfigureAwait(false);
                        thenCache[(source.Id, format)] = then;
                    }

                    var patch = new MetadataPatch { Values = then, FieldsToSet = [field] };
                    try
                    {
                        md = MetadataMerger.ApplyPatch(md, patch);
                        touched = true;
                    }
                    catch (ArgumentException)
                    {
                        // a field that cannot be patched (read-only id fields) is skipped
                    }
                }

                if (!touched)
                {
                    continue;
                }

                var options = new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = first ? version : FileVersion.Of(path) };
                first = false;
                var written = await archive.WriteTagsAsync(md, [format], options, cancellationToken).ConfigureAwait(false);
                if (written.Status != OperationStatus.Success)
                {
                    return FileResult.Fail(path, written.Status == OperationStatus.Skipped ? OperationStatus.WriteFailed : written.Status, written.Message ?? $"{plan.DisplayName}: Schreiben fehlgeschlagen.");
                }
            }

            return FileResult.Ok(path, $"{plan.DisplayName}: {lines.Count} Feld(er) wiederhergestellt.");
        }, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ helpers

    private static string UniqueName(string directory, string name)
    {
        var target = Path.Combine(directory, name);
        if (!File.Exists(target) && !Directory.Exists(target))
        {
            return target;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(directory, $"{stem} (wiederhergestellt{(i > 1 ? " " + i.ToString(CultureInfo.InvariantCulture) : "")}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
