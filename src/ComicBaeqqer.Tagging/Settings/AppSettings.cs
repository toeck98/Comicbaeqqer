using System.Text.Json;
using System.Text.Json.Serialization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Tagging.Identification;

namespace ComicBaeqqer.Tagging.Settings;

/// <summary>
/// COMPLETE user settings model (docs/ARCHITECTURE.md "Configuration" level 2; catalogue docs/spec/07-renamer-cbl-cli-settings.md
/// §7.3, settings dialog docs/spec/09-gui-dialogs.md §11). Stored in <c>&lt;DataDirectory&gt;/settings.json</c> by
/// <see cref="ISettingsStore"/>, server-wide, edited on the settings page. Groups are nested classes with defaults.
/// Not part of it: CLI-only "Commands"/"Runtime Options" (become per-job options), window geometry (browser localStorage),
/// RAR executable / "RAR Tools" tab of the original (dropped: the 7-Zip console path is ADMIN configuration
/// <c>ComicBaeqqer:Tools:SevenZip</c>, never a user setting – docs/plans/01-7zip-integration.md), install id. Treat instances obtained from the store as READ-ONLY snapshots
/// (use <see cref="Clone"/> to edit).
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// Schema version of <c>settings.json</c> that this build writes. Raise it (and <c>settingsSchemaVersion</c> in
    /// <c>.github/workflows/release.yml</c>, a test compares both) when a change makes the file unreadable for the previous version (plan 16 16.3).
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Settings file schema version (migration hook).</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Group "General" (spec 07 §7.3.11).</summary>
    public GeneralSettings General { get; set; } = new();

    /// <summary>Group "Issue Identifier" (spec 07 §7.3.5).</summary>
    public IssueIdentifierSettings IssueIdentifier { get; set; } = new();

    /// <summary>Group "Filename Parsing" (spec 07 §7.3.6).</summary>
    public FilenameParsingSettings FilenameParsing { get; set; } = new();

    /// <summary>Group "Sources" + "Source comicvine" + cache/image limits (spec 07 §7.3.7, §7.3.13; KI-REQ-05/14).</summary>
    public SourcesSettings Sources { get; set; } = new();

    /// <summary>Group "Metadata Options" (spec 07 §7.3.8).</summary>
    public MetadataOptionsSettings MetadataOptions { get; set; } = new();

    /// <summary>Group "File Rename" (spec 07 §7.3.9).</summary>
    public FileRenameSettings FileRename { get; set; } = new();

    /// <summary>Group "Auto-Tag" persisted parts (spec 07 §7.3.10) + port defaults for per-job options.</summary>
    public AutoTagSettings AutoTag { get; set; } = new();

    /// <summary>Group "Quick Tag" (spec 07 §7.3.3, spec 06 §6.1).</summary>
    public QuickTagSettings QuickTag { get; set; } = new();

    /// <summary>Archive/write behaviour (Runtime Options embedding hashes, page extensions, export defaults).</summary>
    public ArchiveSettings Archives { get; set; } = new();

    /// <summary>Explorer / index behaviour (docs/plans/02-dateiexplorer.md).</summary>
    public ExplorerSettings Explorer { get; set; } = new();

    /// <summary>Bulk edit / undo journal (docs/plans/04-massenbearbeitung.md).</summary>
    public BulkEditSettings BulkEdit { get; set; } = new();

    /// <summary>Change log and trash limits ("Speicher &amp; Verlauf", docs/plans/07-erweiterungen-m6.md 7.1).</summary>
    public HistorySettings History { get; set; } = new();

    /// <summary>UI state and dialog flags (groups "internal" and "Dialog Flags", spec 07 §7.3.4/§7.3.12) – server-wide in v1.</summary>
    public UiSettings Ui { get; set; } = new();

    /// <summary>Download folders and library target folders ("Ablage", docs/plans/09-ablage-serienzusatz-formate.md 9.1).</summary>
    public LibrarySettings Library { get; set; } = new();

    /// <summary>Sorting tagged files into folders by their tags ("Einsortieren", docs/plans/14-nach-tags-einsortieren.md 14.4).</summary>
    public FolderSortSettings FolderSort { get; set; } = new();

    /// <summary>Image cleanup page: automatic removal and minimum values (plan 15 15.7 item 8).</summary>
    public ImageCleanupSettings ImageCleanup { get; set; } = new();

    /// <summary>Cover comparison: remembered choice of the alternate cover per file and candidate (plan 15 15.7 item 8).</summary>
    public CoverCompareSettings CoverCompare { get; set; } = new();

    /// <summary>Keyboard shortcuts that differ from the defaults (plan 15 15.8, settings tab "Tastatur").</summary>
    public KeyboardSettings Keyboard { get; set; } = new();

    /// <summary>Deep copy (JSON round trip; complete).</summary>
    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SerializerOptions), SerializerOptions) ?? new AppSettings();

    /// <summary>
    /// JSON options used by the store and <see cref="Clone"/>: camelCase properties, enums as snake_case_lower strings
    /// (e.g. "add_missing", "original"), indented, comments/trailing commas allowed on read.
    /// </summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}

/// <summary>Group "General".</summary>
public sealed class GeneralSettings
{
    /// <summary>Default of <see cref="UpdateRepository"/>: the repository of ComicBäqqer (plan 16 16.2).</summary>
    public const string DefaultUpdateRepository = "toeck98/Comicbaeqqer";

    /// <summary>Check GitHub for a new release at start and every 24 hours (admin only; default false: without a click nothing is ever queried on the network).</summary>
    public bool CheckForNewVersion { get; set; }

    /// <summary>GitHub repository the releases are read from, <c>owner/name</c> (default <see cref="DefaultUpdateRepository"/>).</summary>
    public string UpdateRepository { get; set; } = DefaultUpdateRepository;

    /// <summary>Also offer pre-releases (default false).</summary>
    public bool IncludePrereleases { get; set; }

    /// <summary>
    /// How many of the newest snapshot backups (update, rollback, manual) are kept, in addition to the newest backup of every version
    /// (plan 16 16.3; default 5, values below 1 count as 1).
    /// </summary>
    public int BackupsToKeep { get; set; } = 5;

    /// <summary>
    /// How many installed versions below <c>releases/</c> are kept in addition to the active one (plan 16 16.1; default 3, 1..20). Older ones are
    /// deleted after an update; the active version, the running version and the target of an update are never deleted.
    /// </summary>
    public int ReleasesToKeep { get; set; } = 3;

    /// <summary>Blur page thumbnails in the page list editor.</summary>
    public bool Blur { get; set; }

    /// <summary>Ask before saving tags ("Speichern bestätigen"). "Don't ask again" only persists together with an affirmative answer (GM-02).</summary>
    public bool PromptOnSave { get; set; } = true;
}

/// <summary>Group "Issue Identifier" (+ year tolerance #638).</summary>
public sealed class IssueIdentifierSettings
{
    /// <summary>Series name similarity (1..100) to auto-identify (default 91).</summary>
    public int SeriesMatchIdentifyThreshold { get; set; } = 91;

    /// <summary>Series name similarity (1..100) for keeping search results / paging (default 90).</summary>
    public int SeriesMatchSearchThreshold { get; set; } = 90;

    /// <summary>Add a border-cropped cover variant when cropping removes ≥ this % (default 10).</summary>
    public int BorderCropPercent { get; set; } = 10;

    /// <summary>TPB detection (default false).</summary>
    public bool TpbDetection { get; set; }

    /// <summary>Series search dialog: initially sort by start year instead of issue count (default true).</summary>
    public bool SortSeriesByYear { get; set; } = true;

    /// <summary>Series search dialog: exact name matches first (default true; implement in ranking, CLI-17/GD-01).</summary>
    public bool ExactSeriesMatchesFirst { get; set; } = true;

    /// <summary>Allowed cover-year deviation in identification (default 1).</summary>
    public int YearTolerance { get; set; } = 1;
}

/// <summary>Group "Filename Parsing" (split_words is per job only).</summary>
public sealed class FilenameParsingSettings
{
    /// <summary>Parser (default original).</summary>
    public FilenameParserKind FilenameParser { get; set; } = FilenameParserKind.Original;

    /// <summary>Remove "c2c" from scan info.</summary>
    public bool RemoveC2C { get; set; }

    /// <summary>Remove "FCBD" from scan info.</summary>
    public bool RemoveFcbd { get; set; }

    /// <summary>Remove the publisher from the filename.</summary>
    public bool RemovePublisher { get; set; }

    /// <summary>Protofolius issue number scheme (forces AllowIssueStartWithLetter, applied on load too, GD-41).</summary>
    public bool ProtofoliusIssueNumberScheme { get; set; }

    /// <summary>Allow issue numbers starting with a letter.</summary>
    public bool AllowIssueStartWithLetter { get; set; }

    /// <summary>Builds parser options (complete).</summary>
    public FilenameParserOptions ToOptions(bool splitWords = false) => new()
    {
        Parser = FilenameParser,
        RemoveC2C = RemoveC2C,
        RemoveFcbd = RemoveFcbd,
        RemovePublisher = RemovePublisher,
        SplitWords = splitWords,
        AllowIssueStartWithLetter = AllowIssueStartWithLetter || ProtofoliusIssueNumberScheme,
        ProtofoliusIssueNumberScheme = ProtofoliusIssueNumberScheme,
    };
}

/// <summary>Groups "Sources" and "Source &lt;id&gt;".</summary>
public sealed class SourcesSettings
{
    /// <summary>Metadata source id used for online operations (default "comicvine"; validated against the registry).</summary>
    public string Source { get; set; } = "comicvine";

    /// <summary>Comic Vine settings (API key stored encrypted, never sent back to the browser).</summary>
    public ComicVineSettings ComicVine { get; set; } = new();

    /// <summary>Online cache TTLs.</summary>
    public OnlineCacheSettings Cache { get; set; } = new();

    /// <summary>Image cache limits.</summary>
    public ImageCacheSettings Images { get; set; } = new();
}

/// <summary>Group "Metadata Options".</summary>
public sealed class MetadataOptionsSettings
{
    /// <summary>CBL: assume lone credit is primary.</summary>
    public bool AssumeLoneCreditIsPrimary { get; set; }

    /// <summary>CBL: copy characters to tags.</summary>
    public bool CopyCharactersToTags { get; set; }

    /// <summary>CBL: copy teams to tags.</summary>
    public bool CopyTeamsToTags { get; set; }

    /// <summary>CBL: copy locations to tags.</summary>
    public bool CopyLocationsToTags { get; set; }

    /// <summary>CBL: copy story arcs to tags.</summary>
    public bool CopyStoryArcsToTags { get; set; }

    /// <summary>CBL: copy notes to comments.</summary>
    public bool CopyNotesToComments { get; set; }

    /// <summary>CBL: copy web link to comments.</summary>
    public bool CopyWeblinkToComments { get; set; }

    /// <summary>Apply the CBL transform to downloaded metadata (exactly once, C-1).</summary>
    public bool ApplyTransformOnImport { get; set; }

    /// <summary>Apply the CBL transform on bulk copy operations.</summary>
    public bool ApplyTransformOnBulkOperation { get; set; }

    /// <summary>Remove HTML tables from descriptions instead of rendering them as text.</summary>
    public bool RemoveHtmlTables { get; set; }

    /// <summary>Show short format names ("CR") in the UI.</summary>
    public bool UseShortTagNames { get; set; }

    /// <summary>ComicInfo format enabled (Python "cr" setting; the only format in v1, keep true).</summary>
    public bool EnableComicInfo { get; set; } = true;

    /// <summary>Merge mode between read tag formats (default overlay).</summary>
    public MergeMode TagMerge { get; set; } = MergeMode.Overlay;

    /// <summary>Merge lists between read tag formats (default true).</summary>
    public bool TagMergeLists { get; set; } = true;

    /// <summary>Merge mode for downloaded metadata (default overlay).</summary>
    public MergeMode MetadataMerge { get; set; } = MergeMode.Overlay;

    /// <summary>Merge lists for downloaded metadata (default true).</summary>
    public bool MetadataMergeLists { get; set; } = true;

    /// <summary>Builds the CBL options (complete).</summary>
    public CblOptions ToCblOptions() => new()
    {
        AssumeLoneCreditIsPrimary = AssumeLoneCreditIsPrimary,
        CopyCharactersToTags = CopyCharactersToTags,
        CopyTeamsToTags = CopyTeamsToTags,
        CopyLocationsToTags = CopyLocationsToTags,
        CopyStoryArcsToTags = CopyStoryArcsToTags,
        CopyNotesToComments = CopyNotesToComments,
        CopyWebLinkToComments = CopyWeblinkToComments,
    };
}

/// <summary>A named rename template (#576).</summary>
public sealed class NamedTemplate
{
    /// <summary>Name shown in the rename dialog.</summary>
    public string Name { get; set; } = "";

    /// <summary>Template.</summary>
    public string Template { get; set; } = "";
}

/// <summary>Group "File Rename".</summary>
public sealed class FileRenameSettings
{
    /// <summary>Template (default "{series} #{issue} ({year})").</summary>
    public string Template { get; set; } = "{series} #{issue} ({year})";

    /// <summary>Issue zero padding (0..10, default 3).</summary>
    public int IssueNumberPadding { get; set; } = 3;

    /// <summary>Smart cleanup (default true).</summary>
    public bool UseSmartStringCleanup { get; set; } = true;

    /// <summary>Use the archive's natural extension (default true).</summary>
    public bool AutoExtension { get; set; } = true;

    /// <summary>Target directory when moving ("" = archive folder; relative = relative to the archive folder; must be inside a root, R-3).</summary>
    public string Dir { get; set; } = "";

    /// <summary>Move into sub folders from the template.</summary>
    public bool Move { get; set; }

    /// <summary>Only move, keep the file name (forces Move, GD-41).</summary>
    public bool OnlyMove { get; set; }

    /// <summary>Strict (universal) file names.</summary>
    public bool StrictFilenames { get; set; }

    /// <summary>Replacement tables.</summary>
    public Replacements Replacements { get; set; } = Replacements.Default;

    /// <summary>Culture for month names ("" = English/invariant).</summary>
    public string Culture { get; set; } = "";

    /// <summary>Additional named templates (#576).</summary>
    public List<NamedTemplate> NamedTemplates { get; set; } = [];

    /// <summary>Switch "Nach dem Speichern umbenennen" (editor save, auto-tag, bulk edit; plan 07 §7.6).</summary>
    public bool RenameAfterTagging { get; set; }

    /// <summary>Own template for "rename after tagging" ("" = the template above).</summary>
    public string RenameAfterTaggingTemplate { get; set; } = "";

    /// <summary>Builds renamer options (complete).</summary>
    public FileRenamerOptions ToRenamerOptions(string? templateOverride = null) => new()
    {
        Template = templateOverride ?? Template,
        IssueZeroPadding = IssueNumberPadding,
        SmartCleanup = UseSmartStringCleanup,
        Move = Move || OnlyMove,
        MoveOnly = OnlyMove,
        Platform = StrictFilenames ? RenamePlatform.Universal : RenamePlatform.Auto,
        Replacements = Replacements,
        Culture = Culture,
    };
}

/// <summary>Group "Auto-Tag" (persisted parts are defaults of the auto-tag dialog).</summary>
public sealed class AutoTagSettings
{
    /// <summary>Write single low-confidence matches.</summary>
    public bool SaveOnLowConfidence { get; set; }

    /// <summary>Use the year in identification (default true).</summary>
    public bool UseYearWhenIdentifying { get; set; } = true;

    /// <summary>Empty issue number -> "1".</summary>
    public bool AssumeIssueOne { get; set; }

    /// <summary>Strip leading numbers of filename-derived series for searching.</summary>
    public bool IgnoreLeadingNumbersInFilename { get; set; }

    /// <summary>Clear existing tags when applying downloaded metadata (only applies when a match is applied, #845).</summary>
    public bool ClearTags { get; set; }

    /// <summary>Remove successfully tagged archives from the file list after the run (default of the start dialog switch "Archive nach Erfolg aus Liste entfernen", plan 15 13; the files stay on disk).</summary>
    public bool RemoveFromListAfterSuccess { get; set; }

    /// <summary>Publishers excluded from searches (normalised on save: trimmed, de-duplicated, "Name-" removal syntax applied, CLI-22).</summary>
    public List<string> PublisherFilter { get; set; } = ["Panini Comics", "Abril", "Planeta DeAgostini", "Editorial Televisa", "Dino Comics"];

    /// <summary>Enable the publisher filter.</summary>
    public bool UsePublisherFilter { get; set; }

    /// <summary>
    /// Series name template (plan 09 section 9.2): text without braces is appended (" (DE)"), otherwise a template with {series},
    /// e.g. "{series} [{publisher}]". Empty = the name stays as the source delivers it.
    /// </summary>
    public string SeriesNameTemplate { get; set; } = "";

    /// <summary>Auto imprint (fix_publisher) when applying online data.</summary>
    public bool AutoImprint { get; set; }

    /// <summary>Use filename metadata when a file has no tags (GUI behaviour, default true).</summary>
    public bool ParseFilenameWhenNoTags { get; set; } = true;

    /// <summary>Filename overlays tags instead of filling gaps (default false).</summary>
    public bool PreferFilename { get; set; }

    /// <summary>Try quick-tag (hash server) before the classic identifier (default false).</summary>
    public bool UseQuickTag { get; set; }

    /// <summary>Volume search: confirm a unique number match by cover (default true, plan 05).</summary>
    public bool RequireCoverConfirmation { get; set; } = true;

    /// <summary>Volume search without issue number: compare all covers of the volume (default false, plan 05).</summary>
    public bool CompareAllCoversWhenNoNumber { get; set; }

    /// <summary>After a successful auto-tag, replace the cover with the cover of the matched online issue (plan 07 7.9; default false).</summary>
    public bool SetCoverOnline { get; set; }

    /// <summary>What happens to the old cover when <see cref="SetCoverOnline"/> is on: "" = removed (trash), "InnerCover" or "Story" = kept with that page type.</summary>
    public string CoverKeepOldAs { get; set; } = "";
}

/// <summary>Image cleanup ("Bildbereinigung") settings: defaults of the cleanup page.</summary>
public sealed class ImageCleanupSettings
{
    /// <summary>Remove matching images automatically instead of only marking them (default true).</summary>
    public bool AutoRemove { get; set; } = true;

    /// <summary>Archives with fewer pages than this are left alone (default 3).</summary>
    public int MinimumPages { get; set; } = 3;

    /// <summary>An image must occur in at least this many archives to become a candidate (default 3).</summary>
    public int MinArchives { get; set; } = 3;
}

/// <summary>One remembered cover choice: the key (file + candidate) and the chosen alternate cover index.</summary>
public sealed class CoverChoiceEntry
{
    /// <summary>Key built by the cover comparison (file path + candidate key).</summary>
    public string Key { get; set; } = "";

    /// <summary>Index of the chosen cover (0 = main cover).</summary>
    public int Index { get; set; }
}

/// <summary>
/// Keyboard shortcuts (plan 15 15.8). Only bindings that differ from the built-in defaults are stored: command id (action id of the
/// action catalogue or a built-in command such as "field-jump") to the binding text (<c>Ctrl+Shift+B</c>, <c>Alt+ArrowDown</c>, <c>?</c>);
/// an empty text means "no shortcut". Unknown ids and unparsable texts are ignored when the bindings are applied (tolerant loading).
/// </summary>
public sealed class KeyboardSettings
{
    /// <summary>Command id to binding text; compared case-insensitively.</summary>
    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Cover comparison: remembered choices, oldest first and capped by <see cref="MaxChoices"/>.</summary>
public sealed class CoverCompareSettings
{
    /// <summary>Upper bound of remembered choices; the oldest ones are dropped.</summary>
    public const int MaxChoices = 500;

    /// <summary>Remembered choices (oldest first).</summary>
    public List<CoverChoiceEntry> Choices { get; set; } = [];
}

/// <summary>Group "Quick Tag".</summary>
public sealed class QuickTagSettings
{
    /// <summary>Hash server URL.</summary>
    public string Url { get; set; } = "https://comic-hasher.narnian.us";

    /// <summary>Max Hamming distance sent to the server (default 8).</summary>
    public int Max { get; set; } = 8;

    /// <summary>Aggressive filtering.</summary>
    public bool AggressiveFiltering { get; set; }

    /// <summary>Hash kinds used for the search (default all three).</summary>
    public List<HashKind> Hash { get; set; } = [HashKind.PHash, HashKind.DHash, HashKind.AHash];

    /// <summary>Skip non-exact matches when exact ones exist (default true).</summary>
    public bool ExactOnly { get; set; } = true;

    /// <summary>HTTP timeout in seconds (QT-9, default 30).</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Archive / write behaviour.</summary>
public sealed class ArchiveSettings
{
    /// <summary>Embed the original archive hash in ScanInformation (Runtime enable_embedding_hashes, default false).</summary>
    public bool EnableEmbeddingHashes { get; set; }

    /// <summary>Hash algorithm when embedding is enabled (default "sha256"; Python default shake_256 if supported).</summary>
    public string PreferredHash { get; set; } = "sha256";

    /// <summary>Keep the archive's last-write time on tag writes (#851, KI-REQ-02).</summary>
    public bool PreserveLastWriteTime { get; set; }

    /// <summary>Image extensions that count as pages (keep stable; default PageList.DefaultImageExtensions).</summary>
    public List<string> ImageExtensions { get; set; } = [.. PageList.DefaultImageExtensions.Order(StringComparer.Ordinal)];

    /// <summary>Comic file extensions shown in the explorer (other files hidden unless "alle Dateien anzeigen").</summary>
    public List<string> ComicExtensions { get; set; } = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar"];

    /// <summary>Target format when a CBR must be converted to write tags ("Zielformat bei Konvertierung von CBR", plan 01; default CBZ).</summary>
    public ConversionTargetFormat ConversionTargetFormat { get; set; } = ConversionTargetFormat.Cbz;

    /// <summary>Delete the original after a verified conversion ("Original nach erfolgreicher Konvertierung löschen", default off).</summary>
    public bool DeleteOriginalAfterConversion { get; set; }

    /// <summary>Largest edge in pixels a new cover is scaled down to (plan 07 7.9); 0 = keep the original bytes (default).</summary>
    public int CoverMaxEdge { get; set; }

    /// <summary>JPEG/WebP quality used when a new cover is re-encoded (1..100, default 90).</summary>
    public int CoverQuality { get; set; } = 90;

    /// <summary>Largest accepted uploaded or downloaded cover image in MB (default 20).</summary>
    public int CoverMaxImageMb { get; set; } = 20;
}

/// <summary>Explorer settings (plan 02).</summary>
public sealed class ExplorerSettings
{
    /// <summary>Show folders containing images as "Ordner-Comic".</summary>
    public bool ShowFolderComics { get; set; } = true;

    /// <summary>"Unterordner einbeziehen": maximum depth (default 10).</summary>
    public int RecursiveMaxDepth { get; set; } = 10;

    /// <summary>"Unterordner einbeziehen": maximum number of files (default 10 000).</summary>
    public int RecursiveMaxResults { get; set; } = 10_000;

    /// <summary>Background indexing: files read in parallel (default 4).</summary>
    public int IndexParallelism { get; set; } = 4;

    /// <summary>Thumbnail cache size limit in MB (default 1024).</summary>
    public int ThumbnailCacheMaxMb { get; set; } = 1024;
}

/// <summary>Bulk edit settings (plan 04).</summary>
public sealed class BulkEditSettings
{
    /// <summary>Undo journal retention in days (default 30).</summary>
    public int UndoRetentionDays { get; set; } = 30;

    /// <summary>Undo journal size limit in MB (default 1024).</summary>
    public int UndoMaxSizeMb { get; set; } = 1024;
}

/// <summary>Change log ("Änderungsprotokoll") and trash limits (plan 07 section 7.1). Limits are by size, not by time.</summary>
public sealed class HistorySettings
{
    /// <summary>Maximum size of the change log in MB (database rows + stored original tag files); default 5120 (5 GB). 0 = unlimited.</summary>
    public int MaxLogSizeMb { get; set; } = 5120;

    /// <summary>Maximum size of the trash (removed images, originals before conversion) in MB; default 10240 (10 GB). 0 = unlimited.</summary>
    public int MaxTrashSizeMb { get; set; } = 10240;

    /// <summary>If false, nothing is moved to the trash (originals are deleted as before); default true.</summary>
    public bool KeepTrash { get; set; } = true;

    /// <summary>Additionally delete entries older than <see cref="MaxAgeDays"/> (default off).</summary>
    public bool DeleteOldEntries { get; set; }

    /// <summary>Age limit in days, only used if <see cref="DeleteOldEntries"/> is on.</summary>
    public int MaxAgeDays { get; set; } = 365;

    /// <summary>Page operations (remove/add/replace/move, plan 07 7.2) are rejected if fewer pages would be left; default 3.</summary>
    public int MinPagesAfterPageEdit { get; set; } = 3;
}

/// <summary>UI state (group "internal") and dialog flags.</summary>
public sealed class UiSettings
{
    /// <summary>Read formats in overlay order (later wins).</summary>
    public List<string> ReadTags { get; set; } = ["cr"];

    /// <summary>Write formats.</summary>
    public List<string> WriteTags { get; set; } = ["cr"];

    /// <summary>Auto-tag dialog: remove successfully tagged files from the list.</summary>
    public bool RemoveArchiveAfterSuccessfulMatch { get; set; }

    /// <summary>Last folder of the folder picker (display path).</summary>
    public string LastOpenedFolder { get; set; } = "";

    /// <summary>Show the first-start disclaimer.</summary>
    public bool ShowDisclaimer { get; set; } = true;

    /// <summary>Release version the user chose to skip ("Diese Version überspringen"): no notice for exactly this version, a newer one is announced again.</summary>
    public string DontNotifyAboutThisVersion { get; set; } = "";

    /// <summary>Show plugin/source change notices.</summary>
    public bool NotifyPluginChanges { get; set; } = true;
}
