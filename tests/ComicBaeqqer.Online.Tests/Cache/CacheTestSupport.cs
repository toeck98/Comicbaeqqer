using ComicBaeqqer.Core.Configuration;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Online.Tests.Cache;

/// <summary>Temp data directory with real <see cref="AppPaths"/>; releases SQLite pool locks before deleting (Windows).</summary>
internal sealed class TempData : IDisposable
{
    public TempData()
    {
        Root = Path.Combine(Path.GetTempPath(), "cbq-online-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new AppPaths(Root, Root);
    }

    public string Root { get; }

    public AppPaths Paths { get; }

    public void Execute(string sql)
    {
        using var c = new SqliteConnection("Data Source=" + Paths.CacheDatabase + ";Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public long Scalar(string sql)
    {
        using var c = new SqliteConnection("Data Source=" + Paths.CacheDatabase + ";Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
            // temp folder, best effort
        }
        catch (UnauthorizedAccessException)
        {
            // temp folder, best effort
        }
    }
}
