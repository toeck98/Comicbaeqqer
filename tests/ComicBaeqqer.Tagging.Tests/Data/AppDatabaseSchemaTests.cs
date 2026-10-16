using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Volumes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Tests.Data;

// Module tagging-data (owns tests/ComicBaeqqer.Tagging.Tests/Data/: metadata index, projects, reading list matcher, volume
// assignments). Skeleton test of the FROZEN comicbaeqqer.db schema (AppDatabaseSchema) on the complete AppDatabase.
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

        // v1 stays frozen in AppDatabaseSchema; later versions are appended by the owning stores (E7: smart projects).
        Assert.Equal(AppDatabaseSchema.MetadataIndex, MetadataIndex.Migrations.Take(AppDatabaseSchema.MetadataIndex.Count));
        Assert.Equal(AppDatabaseSchema.Projects, ProjectStore.Migrations.Take(AppDatabaseSchema.Projects.Count));
        Assert.All(MetadataIndex.Migrations.Skip(AppDatabaseSchema.MetadataIndex.Count), m => Assert.True(m.Version > 1));
        Assert.All(ProjectStore.Migrations.Skip(AppDatabaseSchema.Projects.Count), m => Assert.True(m.Version > 1));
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
