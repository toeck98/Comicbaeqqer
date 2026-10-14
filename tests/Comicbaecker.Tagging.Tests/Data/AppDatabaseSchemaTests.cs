using Comicbaecker.Core.Configuration;
using Comicbaecker.Tagging.Data;
using Comicbaecker.Tagging.Index;
using Comicbaecker.Tagging.Projects;
using Comicbaecker.Tagging.Volumes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Comicbaecker.Tagging.Tests.Data;

// Module tagging-data (owns tests/Comicbaecker.Tagging.Tests/Data/: metadata index, projects, reading list matcher, volume
// assignments). Skeleton test of the FROZEN comicbaecker.db schema (AppDatabaseSchema) on the complete AppDatabase.
public sealed class AppDatabaseSchemaTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cb-schema-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SchemaAppliesIdempotentlyAndEnforcesConstraints()
    {
        var paths = new AppPaths(_directory, _directory);
        paths.EnsureCreated();
        var database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        await database.EnsureSchemaAsync(AppDatabaseSchema.All, TestContext.Current.CancellationToken);
        await database.EnsureSchemaAsync(AppDatabaseSchema.All, TestContext.Current.CancellationToken);

        Assert.Same(AppDatabaseSchema.MetadataIndex, MetadataIndex.Migrations);
        Assert.Same(AppDatabaseSchema.Projects, ProjectStore.Migrations);
        Assert.Same(AppDatabaseSchema.VolumeAssignments, VolumeAssignmentStore.Migrations);

        await using var connection = await database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await ExecAsync(connection, "INSERT INTO projects(id, name, created_utc, modified_utc) VALUES('p1', 'X-Men', 't', 't')");
        await ExecAsync(connection, "INSERT INTO project_items(item_id, project_id, root_name, relative_path, path_key, sort_order, added_utc) VALUES('i1', 'p1', 'Comics', 'a.cbz', 'a.cbz', 0, 't')");
        await ExecAsync(connection, "INSERT INTO project_items(item_id, project_id, placeholder_json, sort_order, added_utc) VALUES('i2', 'p1', '{}', 1, 't')");
        await ExecAsync(connection, "INSERT INTO project_items(item_id, project_id, placeholder_json, sort_order, added_utc) VALUES('i3', 'p1', '{}', 2, 't')");

        // Duplicate file in the same project (root names compare case-insensitively).
        await Assert.ThrowsAsync<SqliteException>(() => ExecAsync(connection, "INSERT INTO project_items(item_id, project_id, root_name, relative_path, path_key, sort_order, added_utc) VALUES('i4', 'p1', 'COMICS', 'a.cbz', 'a.cbz', 3, 't')"));

        // Deleting a project cascades to its items (never to files).
        await ExecAsync(connection, "DELETE FROM projects WHERE id = 'p1'");
        Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM project_items"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private static async Task ExecAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<object?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }
}
