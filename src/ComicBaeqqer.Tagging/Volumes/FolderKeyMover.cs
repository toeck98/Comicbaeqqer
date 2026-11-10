using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Tagging.Volumes;

/// <summary>
/// Re-keys the per-folder rows of a table with <c>scope_type</c> / <c>scope_key</c> columns when a folder is renamed or moved (plan 15
/// 15.6): the row of the folder and the rows of its sub folders follow the new location. Rows already stored under the new location
/// (stale leftovers of a folder that no longer exists) are replaced.
/// </summary>
internal static class FolderKeyMover
{
    /// <summary>Moves the folder rows of <paramref name="table"/>; returns the number of re-keyed rows.</summary>
    public static async Task<int> MoveAsync(IAppDatabase database, string table, FileLocation from, FileLocation to, CancellationToken cancellationToken)
    {
        var oldKey = VolumeAssignmentStore.Normalize(VolumeAssignmentScope.Folder, from.ToString());
        var newKey = VolumeAssignmentStore.Normalize(VolumeAssignmentScope.Folder, to.ToString());
        if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
        {
            return 0;
        }

        var type = nameof(VolumeAssignmentScope.Folder);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = $"DELETE FROM {table} WHERE scope_type = $type AND (scope_key = $new OR substr(scope_key, 1, $newLen) = $newPrefix)";
            clear.Parameters.AddWithValue("$type", type);
            clear.Parameters.AddWithValue("$new", newKey);
            clear.Parameters.AddWithValue("$newLen", newKey.Length + 1);
            clear.Parameters.AddWithValue("$newPrefix", newKey + "/");
            await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int moved;
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = $"UPDATE {table} SET scope_key = $new || substr(scope_key, $oldLen + 1) WHERE scope_type = $type AND (scope_key = $old OR substr(scope_key, 1, $oldLen + 1) = $oldPrefix)";
            update.Parameters.AddWithValue("$type", type);
            update.Parameters.AddWithValue("$new", newKey);
            update.Parameters.AddWithValue("$old", oldKey);
            update.Parameters.AddWithValue("$oldLen", oldKey.Length);
            update.Parameters.AddWithValue("$oldPrefix", oldKey + "/");
            moved = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return moved;
    }
}
