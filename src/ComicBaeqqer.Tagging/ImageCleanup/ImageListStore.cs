using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>Outcome of an import.</summary>
/// <param name="Added">New entries.</param>
/// <param name="Skipped">Entries that already existed (same exact hash in the same list) or were invalid.</param>
public sealed record ImageListImportResult(int Added, int Skipped);

/// <summary>
/// Black list, white list and review queue of foreign images (plan 07 section 7.10; tables <c>image_blacklist</c>,
/// <c>image_whitelist</c>, <c>image_review_queue</c>). Entries hold the exact byte hash, the perceptual hashes, a per-entry distance
/// threshold, a thumbnail, origin/date and a note. Lists can be exported and imported as JSON to share them between installations.
/// </summary>
public interface IImageListStore
{
    /// <summary>All entries of a list, oldest first.</summary>
    Task<IReadOnlyList<ImageListEntry>> ListAsync(ImageListKind kind, CancellationToken cancellationToken);

    /// <summary>Adds an entry; an entry with the same exact hash in the same list is returned instead of a duplicate.</summary>
    Task<ImageListEntry> AddAsync(ImageListKind kind, NewImageListEntry entry, CancellationToken cancellationToken);

    /// <summary>Changes threshold and/or note (null = keep); false if the entry does not exist.</summary>
    Task<bool> UpdateAsync(ImageListKind kind, long id, int? threshold, string? note, CancellationToken cancellationToken);

    /// <summary>Deletes an entry; false if it does not exist.</summary>
    Task<bool> DeleteAsync(ImageListKind kind, long id, CancellationToken cancellationToken);

    /// <summary>Moves an entry to the other list (black to white or back); null if it does not exist. A same-hash entry in the target list is replaced.</summary>
    Task<ImageListEntry?> MoveAsync(ImageListKind from, long id, CancellationToken cancellationToken);

    /// <summary>The first entry of the list that matches the hashes (each entry's own threshold), or null.</summary>
    Task<ImageListEntry?> FindMatchAsync(ImageListKind kind, ImageHashSet hashes, CancellationToken cancellationToken);

    /// <summary>The review queue, newest first.</summary>
    Task<IReadOnlyList<ReviewCandidate>> ListQueueAsync(bool includeLater, CancellationToken cancellationToken);

    /// <summary>Number of open (not postponed) candidates, for the menu counter "n offene Bildprüfungen".</summary>
    Task<int> CountOpenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Adds a candidate or merges it into an existing queue entry that matches within <paramref name="mergeDistance"/> (counts take the
    /// maximum, positions the maximum per label, examples are united up to 8, reasons are combined). Returns the queue entry.
    /// </summary>
    Task<ReviewCandidate> UpsertCandidateAsync(NewReviewCandidate candidate, int mergeDistance, CancellationToken cancellationToken);

    /// <summary>
    /// Applies a decision: not part of the comic = blacklist, part of the comic = whitelist (the candidate leaves the queue and the
    /// list entry is returned), later = state "later" (returns null). Unknown id returns null.
    /// </summary>
    Task<ImageListEntry?> DecideAsync(long candidateId, ReviewDecision decision, int threshold, string note, CancellationToken cancellationToken);

    /// <summary>Removes a candidate from the queue without a decision.</summary>
    Task<bool> DeleteCandidateAsync(long candidateId, CancellationToken cancellationToken);

    /// <summary>Writes both lists as JSON (version 1) to the stream.</summary>
    Task ExportAsync(Stream destination, CancellationToken cancellationToken);

    /// <summary>Reads a JSON export and adds the entries that do not exist yet. Throws <see cref="InvalidDataException"/> for an unknown format.</summary>
    Task<ImageListImportResult> ImportAsync(Stream source, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IImageListStore"/>.</summary>
public sealed class ImageListStore(IAppDatabase database, TimeProvider timeProvider) : IImageListStore
{
    private const int MaxExamples = 8;
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImageListEntry>> ListAsync(ImageListKind kind, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadEntriesAsync(connection, kind, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ImageListEntry> AddAsync(ImageListKind kind, NewImageListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            return await AddCoreAsync(connection, kind, entry, DateTime.SpecifyKind(timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> UpdateAsync(ImageListKind kind, long id, int? threshold, string? note, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {Table(kind)} SET threshold = COALESCE($t, threshold), note = COALESCE($n, note) WHERE id = $id";
        command.Parameters.AddWithValue("$t", threshold is { } t ? Math.Max(0, t) : DBNull.Value);
        command.Parameters.AddWithValue("$n", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(ImageListKind kind, long id, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {Table(kind)} WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<ImageListEntry?> MoveAsync(ImageListKind from, long id, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var existing = (await ReadEntriesAsync(connection, from, id, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            if (existing is null)
            {
                return null;
            }

            var to = from == ImageListKind.Blacklist ? ImageListKind.Whitelist : ImageListKind.Blacklist;
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, $"DELETE FROM {Table(to)} WHERE byte_hash = $h", cancellationToken, ("$h", existing.Hashes.ByteHash)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, $"DELETE FROM {Table(from)} WHERE id = $id", cancellationToken, ("$id", id)).ConfigureAwait(false);
            var moved = await AddCoreAsync(connection, to, new NewImageListEntry(existing.Hashes, existing.Threshold, existing.Thumbnail, existing.Origin, existing.Note), existing.AddedUtc, cancellationToken, transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return moved;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ImageListEntry?> FindMatchAsync(ImageListKind kind, ImageHashSet hashes, CancellationToken cancellationToken) =>
        ImageMatcher.FindMatch(await ListAsync(kind, cancellationToken).ConfigureAwait(false), hashes);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewCandidate>> ListQueueAsync(bool includeLater, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadQueueAsync(connection, includeLater, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> CountOpenAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM image_review_queue WHERE state = 0";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task<ReviewCandidate> UpsertCandidateAsync(NewReviewCandidate candidate, int mergeDistance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var existing = (await ReadQueueAsync(connection, true, null, cancellationToken).ConfigureAwait(false))
                .Where(c => ImageMatcher.IsMatch(c.Hashes, candidate.Hashes, mergeDistance))
                .OrderBy(c => ImageMatcher.Distance(c.Hashes, candidate.Hashes))
                .FirstOrDefault();
            if (existing is null)
            {
                await using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT INTO image_review_queue (byte_hash, ahash, dhash, phash, thumbnail, archive_count, positions, examples, reasons, state, detected_utc)
                    VALUES ($bh, $ah, $dh, $ph, $th, $count, $pos, $ex, $reasons, 0, $utc);
                    SELECT last_insert_rowid();
                    """;
                BindHashes(insert, candidate.Hashes);
                insert.Parameters.AddWithValue("$th", (object?)candidate.Thumbnail ?? DBNull.Value);
                insert.Parameters.AddWithValue("$count", candidate.ArchiveCount);
                insert.Parameters.AddWithValue("$pos", JsonSerializer.Serialize(candidate.Positions, Json));
                insert.Parameters.AddWithValue("$ex", SerializeExamples(candidate.ExamplePaths, candidate.ExamplePageIndices));
                insert.Parameters.AddWithValue("$reasons", (int)candidate.Reasons);
                var detected = timeProvider.GetUtcNow().UtcDateTime;
                insert.Parameters.AddWithValue("$utc", detected.ToString("O", CultureInfo.InvariantCulture));
                var id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                return (await ReadQueueAsync(connection, true, id, cancellationToken).ConfigureAwait(false)).First();
            }

            var positions = existing.Positions.ToDictionary(p => p.Label, p => p.Count, StringComparer.Ordinal);
            foreach (var p in candidate.Positions)
            {
                positions[p.Label] = Math.Max(positions.GetValueOrDefault(p.Label), p.Count);
            }

            var examples = existing.ExamplePaths.Zip(existing.ExamplePageIndices).ToList();
            foreach (var e in candidate.ExamplePaths.Zip(candidate.ExamplePageIndices))
            {
                if (examples.Count < MaxExamples && !examples.Any(x => string.Equals(x.First, e.First, StringComparison.OrdinalIgnoreCase)))
                {
                    examples.Add(e);
                }
            }

            await using var update = connection.CreateCommand();
            update.CommandText = "UPDATE image_review_queue SET archive_count = $count, positions = $pos, examples = $ex, reasons = $reasons WHERE id = $id";
            update.Parameters.AddWithValue("$count", Math.Max(existing.ArchiveCount, candidate.ArchiveCount));
            update.Parameters.AddWithValue("$pos", JsonSerializer.Serialize(positions.Select(p => new ImagePosition(p.Key, p.Value)).OrderBy(p => p.Label, StringComparer.Ordinal).ToList(), Json));
            update.Parameters.AddWithValue("$ex", SerializeExamples(examples.Select(x => x.First).ToList(), examples.Select(x => x.Second).ToList()));
            update.Parameters.AddWithValue("$reasons", (int)(existing.Reasons | candidate.Reasons));
            update.Parameters.AddWithValue("$id", existing.Id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return (await ReadQueueAsync(connection, true, existing.Id, cancellationToken).ConfigureAwait(false)).First();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ImageListEntry?> DecideAsync(long candidateId, ReviewDecision decision, int threshold, string note, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var candidate = (await ReadQueueAsync(connection, true, candidateId, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            if (candidate is null)
            {
                return null;
            }

            if (decision == ReviewDecision.Later)
            {
                await ExecuteAsync(connection, null, "UPDATE image_review_queue SET state = 1 WHERE id = $id", cancellationToken, ("$id", candidateId)).ConfigureAwait(false);
                return null;
            }

            var kind = decision == ReviewDecision.NotPartOfComic ? ImageListKind.Blacklist : ImageListKind.Whitelist;
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entry = await AddCoreAsync(connection, kind, new NewImageListEntry(candidate.Hashes, threshold, candidate.Thumbnail, "review", note), DateTime.SpecifyKind(timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc), cancellationToken, transaction).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM image_review_queue WHERE id = $id", cancellationToken, ("$id", candidateId)).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return entry;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteCandidateAsync(long candidateId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(connection, null, "DELETE FROM image_review_queue WHERE id = $id", cancellationToken, ("$id", candidateId)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task ExportAsync(Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var document = new ExportDocument
        {
            Format = "comicbaeqqer-image-lists",
            Version = FormatVersion,
            Blacklist = [.. (await ListAsync(ImageListKind.Blacklist, cancellationToken).ConfigureAwait(false)).Select(ToExport)],
            Whitelist = [.. (await ListAsync(ImageListKind.Whitelist, cancellationToken).ConfigureAwait(false)).Select(ToExport)],
        };
        await JsonSerializer.SerializeAsync(destination, document, Json, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ImageListImportResult> ImportAsync(Stream source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ExportDocument? document;
        try
        {
            document = await JsonSerializer.DeserializeAsync<ExportDocument>(source, Json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The file is not a valid image list export: " + ex.Message, ex);
        }

        if (document is null || document.Format != "comicbaeqqer-image-lists" || document.Version != FormatVersion)
        {
            throw new InvalidDataException("The file is not an image list export of a supported version.");
        }

        var added = 0;
        var skipped = 0;
        foreach (var (kind, items) in new[] { (ImageListKind.Blacklist, document.Blacklist), (ImageListKind.Whitelist, document.Whitelist) })
        {
            var known = (await ListAsync(kind, cancellationToken).ConfigureAwait(false)).Select(e => e.Hashes.ByteHash).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items ?? [])
            {
                if (string.IsNullOrWhiteSpace(item.ByteHash) || !known.Add(item.ByteHash))
                {
                    skipped++;
                    continue;
                }

                byte[]? thumbnail = null;
                try
                {
                    thumbnail = string.IsNullOrEmpty(item.Thumbnail) ? null : Convert.FromBase64String(item.Thumbnail);
                }
                catch (FormatException)
                {
                    // damaged thumbnail: keep the entry without it
                }

                var perceptual = ImageMatcher.ParseHex(item.AHash) is not null && ImageMatcher.ParseHex(item.DHash) is not null && ImageMatcher.ParseHex(item.PHash) is not null;
                var hashes = new ImageHashSet(
                    item.ByteHash.ToLowerInvariant(),
                    perceptual ? ImageMatcher.ParseHex(item.AHash) : null,
                    perceptual ? ImageMatcher.ParseHex(item.DHash) : null,
                    perceptual ? ImageMatcher.ParseHex(item.PHash) : null);
                await AddAsync(kind, new NewImageListEntry(hashes, Math.Clamp(item.Threshold, 0, 32), thumbnail, "import", item.Note ?? ""), cancellationToken).ConfigureAwait(false);
                added++;
            }
        }

        return new ImageListImportResult(added, skipped);
    }

    private static ExportEntry ToExport(ImageListEntry e) => new()
    {
        ByteHash = e.Hashes.ByteHash,
        AHash = e.Hashes.AHash is { } a ? ImageMatcher.ToHex(a) : null,
        DHash = e.Hashes.DHash is { } d ? ImageMatcher.ToHex(d) : null,
        PHash = e.Hashes.PHash is { } p ? ImageMatcher.ToHex(p) : null,
        Threshold = e.Threshold,
        Thumbnail = e.Thumbnail is null ? null : Convert.ToBase64String(e.Thumbnail),
        Origin = e.Origin,
        AddedUtc = e.AddedUtc.ToString("O", CultureInfo.InvariantCulture),
        Note = e.Note,
    };

    private static string Table(ImageListKind kind) => kind == ImageListKind.Blacklist ? "image_blacklist" : "image_whitelist";

    private static void BindHashes(SqliteCommand command, ImageHashSet hashes)
    {
        command.Parameters.AddWithValue("$bh", hashes.ByteHash.ToLowerInvariant());
        command.Parameters.AddWithValue("$ah", hashes.AHash is { } a ? unchecked((long)a) : DBNull.Value);
        command.Parameters.AddWithValue("$dh", hashes.DHash is { } d ? unchecked((long)d) : DBNull.Value);
        command.Parameters.AddWithValue("$ph", hashes.PHash is { } p ? unchecked((long)p) : DBNull.Value);
    }

    private static ImageHashSet ReadHashes(SqliteDataReader reader, int first)
    {
        var perceptual = !reader.IsDBNull(first + 1) && !reader.IsDBNull(first + 2) && !reader.IsDBNull(first + 3);
        return new ImageHashSet(
            reader.GetString(first),
            perceptual ? unchecked((ulong)reader.GetInt64(first + 1)) : null,
            perceptual ? unchecked((ulong)reader.GetInt64(first + 2)) : null,
            perceptual ? unchecked((ulong)reader.GetInt64(first + 3)) : null);
    }

    private static string SerializeExamples(IReadOnlyList<string> paths, IReadOnlyList<int> indices) =>
        JsonSerializer.Serialize(paths.Select((p, i) => new ExampleDto { Path = p, Index = i < indices.Count ? indices[i] : 0 }).Take(MaxExamples).ToList(), Json);

    private static async Task<int> ExecuteAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ImageListEntry> AddCoreAsync(
        SqliteConnection connection,
        ImageListKind kind,
        NewImageListEntry entry,
        DateTime addedUtc,
        CancellationToken cancellationToken,
        SqliteTransaction? transaction = null)
    {
        var hash = entry.Hashes.ByteHash.ToLowerInvariant();
        await using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = $"SELECT id FROM {Table(kind)} WHERE byte_hash = $h LIMIT 1";
            find.Parameters.AddWithValue("$h", hash);
            if (await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is { } existingId)
            {
                return (await ReadEntriesAsync(connection, kind, Convert.ToInt64(existingId, CultureInfo.InvariantCulture), cancellationToken, transaction).ConfigureAwait(false)).First();
            }
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO {Table(kind)} (byte_hash, ahash, dhash, phash, threshold, thumbnail, origin, added_utc, note)
            VALUES ($bh, $ah, $dh, $ph, $t, $th, $origin, $utc, $note);
            SELECT last_insert_rowid();
            """;
        BindHashes(insert, entry.Hashes);
        insert.Parameters.AddWithValue("$t", Math.Max(0, entry.Threshold));
        insert.Parameters.AddWithValue("$th", (object?)entry.Thumbnail ?? DBNull.Value);
        insert.Parameters.AddWithValue("$origin", entry.Origin ?? "");
        insert.Parameters.AddWithValue("$utc", addedUtc.ToString("O", CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue("$note", entry.Note ?? "");
        var id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        return (await ReadEntriesAsync(connection, kind, id, cancellationToken, transaction).ConfigureAwait(false)).First();
    }

    private static async Task<IReadOnlyList<ImageListEntry>> ReadEntriesAsync(SqliteConnection connection, ImageListKind kind, long? id, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT id, byte_hash, ahash, dhash, phash, threshold, thumbnail, origin, added_utc, note FROM {Table(kind)} {(id is null ? "" : "WHERE id = $id")} ORDER BY id";
        if (id is { } value)
        {
            command.Parameters.AddWithValue("$id", value);
        }

        var result = new List<ImageListEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new ImageListEntry(
                reader.GetInt64(0),
                kind,
                ReadHashes(reader, 1),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : (byte[])reader[6],
                reader.GetString(7),
                ParseUtc(reader.GetString(8)),
                reader.GetString(9)));
        }

        return result;
    }

    private static async Task<IReadOnlyList<ReviewCandidate>> ReadQueueAsync(SqliteConnection connection, bool includeLater, long? id, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var where = new List<string>();
        if (!includeLater)
        {
            where.Add("state = 0");
        }

        if (id is { } value)
        {
            where.Add("id = $id");
            command.Parameters.AddWithValue("$id", value);
        }

        command.CommandText = "SELECT id, byte_hash, ahash, dhash, phash, thumbnail, archive_count, positions, examples, reasons, state, detected_utc FROM image_review_queue"
            + (where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where)) + " ORDER BY id DESC";
        var result = new List<ReviewCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var examples = JsonSerializer.Deserialize<List<ExampleDto>>(reader.GetString(8), Json) ?? [];
            result.Add(new ReviewCandidate(
                reader.GetInt64(0),
                ReadHashes(reader, 1),
                reader.IsDBNull(5) ? null : (byte[])reader[5],
                reader.GetInt32(6),
                JsonSerializer.Deserialize<List<ImagePosition>>(reader.GetString(7), Json) ?? [],
                [.. examples.Select(e => e.Path)],
                [.. examples.Select(e => e.Index)],
                (CandidateReason)reader.GetInt32(9),
                (ReviewState)reader.GetInt32(10),
                ParseUtc(reader.GetString(11))));
        }

        return result;
    }

    private static DateTime ParseUtc(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value.ToUniversalTime() : DateTime.MinValue;

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_schemaReady)
            {
                await database.EnsureSchemaAsync(ImageCleanupSchema.Migrations, cancellationToken).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    private sealed class ExampleDto
    {
        public string Path { get; set; } = "";

        public int Index { get; set; }
    }

    private sealed class ExportDocument
    {
        public string? Format { get; set; }

        public int Version { get; set; }

        public List<ExportEntry>? Blacklist { get; set; }

        public List<ExportEntry>? Whitelist { get; set; }
    }

    private sealed class ExportEntry
    {
        public string ByteHash { get; set; } = "";

        public string? AHash { get; set; }

        public string? DHash { get; set; }

        public string? PHash { get; set; }

        public int Threshold { get; set; }

        public string? Thumbnail { get; set; }

        public string? Origin { get; set; }

        public string? AddedUtc { get; set; }

        public string? Note { get; set; }
    }
}
