namespace ComicBaeqqer.Tagging.Data;

/// <summary>
/// The version-1 schema of <c>&lt;DataDirectory&gt;/comicbaeqqer.db</c> (plans 02/03/04/05). FROZEN shared contract: the four
/// stores that live in this database apply exactly these migrations through <see cref="IAppDatabase.EnsureSchemaAsync"/>
/// (each store's static <c>Migrations</c> field references its list here). Later schema changes are appended by the owning
/// module as version 2, 3, ... in its OWN file (never edit a released version). The online cache is NOT in this database
/// (<c>cache.db</c>, so "Cache leeren" never deletes projects).
/// <para>Conventions for every table:</para>
/// <list type="bullet">
/// <item>Timestamps are UTC ISO-8601 round-trip strings (<c>DateTimeOffset.ToString("o", CultureInfo.InvariantCulture)</c>).</item>
/// <item>Files are stored as root NAME + path relative to the root with '/' separators (never absolute server paths).</item>
/// <item><c>path_key</c> is the comparison key of the relative path computed by the store: <c>UnicodeText.CaseFold(relativePath)</c>
/// on Windows, the path unchanged elsewhere (plan 03 "Unter Windows ... ohne Groß-/Kleinschreibung, unter Linux mit").
/// Root names compare case-insensitively (<c>COLLATE NOCASE</c>, root names are ASCII-safe display names).</item>
/// <item>Enums are stored as their C# name (e.g. <c>OperationStatus.LowConfidence</c> -> "LowConfidence").</item>
/// </list>
/// </summary>
public static class AppDatabaseSchema
{
    /// <summary>
    /// Schema version of <c>comicbaeqqer.db</c> as a whole that this build writes, the number the release manifest calls
    /// <c>dbSchemaVersion</c> (plan 16 16.3). It is NOT the per-component version of <c>schema_versions</c>: it counts the changes after which
    /// the previous release can no longer work with the database (renamed or dropped columns, changed meaning, destructive migrations);
    /// purely additive migrations (new table, new nullable column) do not need to raise it. Raise it together with
    /// <c>dbSchemaVersion</c> in <c>.github/workflows/release.yml</c> in the same commit (a test compares both).
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>Component name of the metadata index (module tagging-data, plan 02).</summary>
    public const string MetadataIndexComponent = "metadata-index";

    /// <summary>Component name of the projects (module tagging-data, plan 03).</summary>
    public const string ProjectsComponent = "projects";

    /// <summary>Component name of the remembered volume assignments (module tagging-data, plan 05).</summary>
    public const string VolumeAssignmentsComponent = "volume-assignments";

    /// <summary>Component name of the bulk edit presets (module bulk-edit, plan 04).</summary>
    public const string BulkEditPresetsComponent = "bulk-edit-presets";

    /// <summary>
    /// Metadata index (plan 02 "Metadaten-Index", plan 03 CBL import, plan 05 volume ids from tags). One row per file, valid
    /// while (<c>file_size</c>, <c>mtime_utc</c>) match the file. <c>series_norm</c> = <c>UnicodeText.NormalizeForSearch(series)</c>
    /// (KI-REQ-09), <c>issue_norm</c> = <c>IssueString.Normalize(issue)</c>; <c>capabilities_json</c> = serialized
    /// <c>ArchiveCapabilities</c>; <c>format</c> = <c>ArchiveFormat</c> name.
    /// </summary>
    public static IReadOnlyList<SchemaMigration> MetadataIndex { get; } =
    [
        new(MetadataIndexComponent, 1, """
            CREATE TABLE metadata_index (
              root_name TEXT NOT NULL COLLATE NOCASE,
              relative_path TEXT NOT NULL,
              path_key TEXT NOT NULL,
              file_size INTEGER NOT NULL,
              mtime_utc TEXT NOT NULL,
              format TEXT NOT NULL,
              extension_mismatch INTEGER NOT NULL DEFAULT 0,
              has_tags INTEGER NOT NULL DEFAULT 0,
              series TEXT,
              series_norm TEXT,
              issue TEXT,
              issue_norm TEXT,
              year INTEGER,
              publisher TEXT,
              volume INTEGER,
              title TEXT,
              page_count INTEGER,
              cover_hash TEXT,
              source_issue_id TEXT,
              source_series_id TEXT,
              read_error TEXT,
              capabilities_json TEXT,
              indexed_utc TEXT NOT NULL,
              PRIMARY KEY (root_name, path_key)
            );
            CREATE INDEX ix_metadata_index_issue_id ON metadata_index(source_issue_id) WHERE source_issue_id IS NOT NULL;
            CREATE INDEX ix_metadata_index_series_id ON metadata_index(source_series_id) WHERE source_series_id IS NOT NULL;
            CREATE INDEX ix_metadata_index_series ON metadata_index(series_norm, issue_norm);
            """),
    ];

    /// <summary>
    /// Projects (plan 03 "Speicherung", verbatim DDL + <c>path_key</c> for the platform-dependent duplicate check). Items are
    /// either a file (<c>root_name</c> + <c>relative_path</c> set) or a CBL placeholder (<c>placeholder_json</c> = serialized
    /// <c>ProjectPlaceholder</c>, root/path NULL). <c>item_id</c> is the primary key so placeholders need no later migration.
    /// <c>owner</c> NULL = shared by everybody (no authentication / created before authentication was enabled).
    /// </summary>
    public static IReadOnlyList<SchemaMigration> Projects { get; } =
    [
        new(ProjectsComponent, 1, """
            CREATE TABLE projects (
              id TEXT PRIMARY KEY,
              name TEXT NOT NULL,
              description TEXT,
              owner TEXT,
              shared INTEGER NOT NULL DEFAULT 0,
              created_utc TEXT NOT NULL,
              modified_utc TEXT NOT NULL
            );
            CREATE TABLE project_items (
              item_id TEXT PRIMARY KEY,
              project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
              root_name TEXT COLLATE NOCASE,
              relative_path TEXT,
              path_key TEXT,
              placeholder_json TEXT,
              sort_order INTEGER NOT NULL,
              added_utc TEXT NOT NULL,
              last_status TEXT,
              last_message TEXT,
              last_run_utc TEXT
            );
            CREATE UNIQUE INDEX ux_project_file ON project_items(project_id, root_name, path_key) WHERE root_name IS NOT NULL;
            CREATE INDEX ix_project_items_order ON project_items(project_id, sort_order);
            CREATE INDEX ix_project_items_file ON project_items(root_name, path_key) WHERE root_name IS NOT NULL;
            """),
    ];

    /// <summary>
    /// Remembered Comic Vine volume ids per folder or project (plan 05 "Gemerkte Zuordnungen"). <c>scope_type</c> =
    /// "Folder" | "Project" (<c>VolumeAssignmentScope</c> name); <c>scope_key</c> = folder <c>"Root:/rel"</c> (path part as
    /// path_key) or the project id; <c>volume_ids</c> = JSON array of strings in the form "4050-4605".
    /// </summary>
    public static IReadOnlyList<SchemaMigration> VolumeAssignments { get; } =
    [
        new(VolumeAssignmentsComponent, 1, """
            CREATE TABLE volume_assignments (
              scope_type TEXT NOT NULL,
              scope_key TEXT NOT NULL,
              volume_ids TEXT NOT NULL,
              updated_utc TEXT NOT NULL,
              PRIMARY KEY (scope_type, scope_key)
            );
            """),
    ];

    /// <summary>Bulk edit presets (plan 04 "Vorlagen"): name unique case-insensitively, <c>spec_json</c> = serialized <c>BulkEditSpec</c>.</summary>
    public static IReadOnlyList<SchemaMigration> BulkEditPresets { get; } =
    [
        new(BulkEditPresetsComponent, 1, """
            CREATE TABLE bulk_edit_presets (
              name TEXT PRIMARY KEY COLLATE NOCASE,
              spec_json TEXT NOT NULL,
              updated_utc TEXT NOT NULL
            );
            """),
    ];

    /// <summary>All version-1 migrations of all components (schema tests, diagnostics).</summary>
    public static IReadOnlyList<SchemaMigration> All { get; } = [.. MetadataIndex, .. Projects, .. VolumeAssignments, .. BulkEditPresets];
}
