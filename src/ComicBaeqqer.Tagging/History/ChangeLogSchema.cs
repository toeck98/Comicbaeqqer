using ComicBaeqqer.Tagging.Data;

namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Schema of the change log in <c>comicbaeqqer.db</c> (module change-log, plan 07 section 7.1). Own component, versions are appended
/// here (never edit a released version). Timestamps are UTC ISO-8601 round-trip strings; paths are share name + relative path
/// ('/' separators) plus a comparison key (case folded on Windows).
/// </summary>
public static class ChangeLogSchema
{
    /// <summary>Component name.</summary>
    public const string Component = "change-log";

    /// <summary>Migrations of the change log.</summary>
    public static IReadOnlyList<SchemaMigration> Migrations { get; } =
    [
        new(Component, 1, """
            CREATE TABLE change_log (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              timestamp_utc TEXT NOT NULL,
              user_name TEXT NOT NULL DEFAULT '',
              action TEXT NOT NULL,
              job_id TEXT,
              state TEXT NOT NULL,
              message TEXT,
              format_id TEXT,
              formats TEXT,
              root_before TEXT NOT NULL COLLATE NOCASE,
              path_before TEXT NOT NULL,
              key_before TEXT NOT NULL,
              root_after TEXT COLLATE NOCASE,
              path_after TEXT,
              key_after TEXT,
              version_length INTEGER,
              version_mtime_ticks INTEGER,
              row_bytes INTEGER NOT NULL DEFAULT 0,
              reverted_utc TEXT
            );
            CREATE INDEX ix_change_log_job ON change_log(job_id) WHERE job_id IS NOT NULL;
            CREATE INDEX ix_change_log_before ON change_log(root_before, key_before);
            CREATE INDEX ix_change_log_after ON change_log(root_after, key_after) WHERE root_after IS NOT NULL;
            CREATE INDEX ix_change_log_time ON change_log(timestamp_utc);
            CREATE TABLE change_log_fields (
              entry_id INTEGER NOT NULL REFERENCES change_log(id) ON DELETE CASCADE,
              field TEXT NOT NULL,
              before_value TEXT,
              after_value TEXT,
              PRIMARY KEY (entry_id, field)
            );
            CREATE TABLE change_log_blobs (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              entry_id INTEGER NOT NULL REFERENCES change_log(id) ON DELETE CASCADE,
              kind TEXT NOT NULL,
              area TEXT NOT NULL,
              format_id TEXT,
              name TEXT NOT NULL,
              rel_path TEXT NOT NULL,
              size_bytes INTEGER NOT NULL
            );
            CREATE INDEX ix_change_log_blobs_entry ON change_log_blobs(entry_id);
            CREATE TABLE change_log_paths (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              timestamp_utc TEXT NOT NULL,
              old_root TEXT NOT NULL COLLATE NOCASE,
              old_path TEXT NOT NULL,
              old_key TEXT NOT NULL,
              new_root TEXT NOT NULL COLLATE NOCASE,
              new_path TEXT NOT NULL,
              new_key TEXT NOT NULL
            );
            CREATE INDEX ix_change_log_paths_old ON change_log_paths(old_root, old_key);
            CREATE INDEX ix_change_log_paths_new ON change_log_paths(new_root, new_key);
            """),
    ];
}
