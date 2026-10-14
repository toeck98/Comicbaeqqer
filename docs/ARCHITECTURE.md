# Comicbäcker – Architecture

Comicbäcker is a C#/.NET 10 Blazor Server port of [ComicTagger](https://github.com/comictagger/comictagger)
(Apache-2.0). It reads and writes metadata (ComicInfo.xml) in comic archives that the **server**
can access, identifies comics online (Comic Vine) and renames/exports them. The original's bugs
are fixed; the requirements are collected in `docs/spec/*.md` (porting specs per area) and
`docs/spec/10-known-github-issues.md` (KI-REQ-01 … KI-REQ-14, SRC-01 … SRC-28).

## Global decisions

| Topic | Decision |
|---|---|
| Runtime | .NET 10 (`net10.0`), C# latest, `Nullable` enabled, `TreatWarningsAsErrors` for src projects, invariant culture for all parsing/formatting of data |
| Solution | `Comicbaecker.slnx` at repo root; ASCII namespace `Comicbaecker.*` |
| Web | Blazor Web App, **Interactive Server** render mode only (no WASM). UI library **MudBlazor** (MIT). UI language **German** (labels/messages); code, logs and docs in English |
| Archives | ZIP/CBZ read+write via `System.IO.Compression` (own atomic rewrite); RAR/CBR, 7z/CB7, TAR/CBT read-only via **SharpCompress** (MIT). No external `rar` tool. Writing to non-ZIP formats = explicit, confirmed conversion to CBZ (KI-REQ-10). Folders as archives supported read+write (ComicInfo.xml file in folder) |
| Images | **SkiaSharp** (MIT) for decoding/encoding/thumbnails (+ `SkiaSharp.NativeAssets.Linux.NoDependencies` for Linux hosts). ImageSharp is NOT used (Split License, commercial restriction). Image hashes use our own Pillow-compatible resize/grayscale implementation on raw pixel buffers so hashes match the original |
| HTML | **AngleSharp** (MIT) for HTML→text of online descriptions (KI-REQ-14) |
| Database | **Microsoft.Data.Sqlite** for the online cache (WAL, short-lived connections, self-healing schema) |
| HTTP | `IHttpClientFactory`, timeouts everywhere, `System.Threading.RateLimiting` for one process-wide limiter per API key (KI-REQ-06) |
| Logging | `Microsoft.Extensions.Logging` + Serilog file sink (rolling, shared), in-app log viewer (ring buffer) |
| Encodings | `System.Text.Encoding.CodePages` (CP437 for legacy ZIP names/comments) |
| Tests | xUnit v3 (or xUnit 2 if v3 template unavailable), test vectors from `docs/spec/testdata/*.json` copied into test projects |

## Projects

```
src/
  Comicbaecker.Core        – no ASP.NET dependency
    Metadata/      GenericMetadata (+ Credit, PageInfo, enums), IssueString, MetadataMerger (KI-REQ-01)
    Text/          normalization (KI-REQ-09), natural sort (SRC-19), HTML→text, strict number parsing,
                   language/country lookups, publisher/imprint data (publishers.json embedded)
    Tags/          IMetadataFormat, ComicInfoFormat (ComicInfo 2.1, tolerant reader, order-preserving writer)
    Archives/      IComicArchive/ComicArchive facade, ZIP (atomic, verified write), SharpCompress readers,
                   folder archive, format detection by content, export to CBZ, page list & cover
    FilenameParsing/ lexer + parser (both "original" and "complicated" parser), total/fuzz safe
    Renaming/      template engine + FileRenamer (path-safe, case-only renames, length budget)
    Cbl/           CBL transformer
    FileSystem/    IFileAccessPolicy + FileAccessPolicy (roots from config, KI-REQ-07), per-path locks
    Results/       OperationStatus enum (KI-REQ-04) + FileResult
  Comicbaecker.Online      – metadata sources
    IMetadataSource, ComicVineSource, SqliteCache (KI-REQ-05), RateLimiter (KI-REQ-06), ImageCache/Fetcher
  Comicbaecker.Tagging     – identification and batch operations
    ImageHasher (aHash/dHash/pHash Pillow-compatible), IssueIdentifier, QuickTag, TaggingService
    (apply match; single service used by UI and batch), batch jobs: auto-tag, rename, export, bulk edit,
    delete tags, copy tags; AppSettings (user-editable settings model)
  Comicbaecker.Web         – Blazor Server app
    Program.cs (DI, config binding, optional Windows auth), JobService (background queue, progress,
    cancel), endpoints for page/cover images (policy checked), components/pages (see UI section)
tests/
  Comicbaecker.Core.Tests, Comicbaecker.Online.Tests, Comicbaecker.Tagging.Tests, Comicbaecker.Web.Tests
```

Dependency direction: Web → Tagging → Online → Core. Core references nothing from the others.

## Configuration

Two levels:

1. **Admin configuration** – `appsettings.json` (+ `appsettings.{Environment}.json`, env vars), section
   `Comicbaecker`. Not editable from the UI.

```jsonc
"Comicbaecker": {
  "FileAccess": {
    // Only paths inside these roots can be browsed, read, written, renamed to or exported to.
    // No roots = no file access at all (deny by default).
    "Roots": [
      { "Name": "Comics", "Path": "D:\\Comics", "ReadOnly": false },
      { "Name": "Archiv", "Path": "\\\\nas\\archiv\\comics", "ReadOnly": true }
    ],
    "FollowSymlinksOutsideRoots": false,   // symlinks/junctions resolving outside the roots are denied
    "ShowHiddenFiles": false
  },
  "DataDirectory": "data",                 // settings.json, cache.db, image cache, logs
  "Security": { "Authentication": "None" } // "None" | "Windows" (Negotiate)
}
```

2. **User settings** – everything the original kept in its settings dialog (Comic Vine key, identifier
   options, rename templates, filename-parser options, …) stored in `<DataDirectory>/settings.json`,
   edited on the settings page, loaded tolerantly (KI-REQ-13). Server-wide (shared by all users).

## Cross-cutting rules (apply to every module)

* Every file system access goes through `IFileAccessPolicy` (canonical full path, `..` rejected,
  symlink/junction targets resolved and re-checked, read-only roots enforced, case-insensitive compare
  on Windows). Archive entry names and rename templates can never escape a target directory.
* Writes are atomic: temp file in the same directory → flush → re-open & verify → replace (KI-REQ-02).
  Per-path async lock so one archive is never written by two operations at once (KI-REQ-12).
* Every batch isolates per-file errors and returns `FileResult { Path, Status, Message }` with
  `OperationStatus` = Success, NoMatch, LowConfidence, MultipleMatches, FetchFailed, RateLimited,
  ReadFailed, WriteFailed, Skipped, Cancelled (KI-REQ-03/04). Every error message names the file.
* Metadata objects are passed by value (deep `Clone()`); no service mutates a caller's instance
  (SRC-01, SRC-05, SRC-13, SRC-28).
* All async APIs take a `CancellationToken`. UI updates only via `InvokeAsync`.
* Culture-invariant parsing/formatting of all data values; German only in UI text.

## UI (German)

Desktop-like layout (MudBlazor):

* **Top bar**: Ordner/Dateien hinzufügen (server-side browser restricted to roots), Speichern,
  Tags löschen, Tags kopieren, Online suchen, Auto-Tag, Umbenennen, Als CBZ exportieren,
  Dateiname parsen, Jobs, Protokoll, Einstellungen. Lese-/Schreibformat selection.
* **Left**: file list (multi-select, sortable columns incl. "hat ComicInfo", format, extension mismatch,
  read-only, status), filter.
* **Center**: metadata editor (tabs: Details, Mitwirkende, Notizen/Sonstiges, Seiten), dirty tracking,
  bulk edit when several files are selected (only changed fields applied).
* **Right**: cover / page viewer (page browser, zoom popup).
* **Dialogs**: series search → issue selection (cover preview), match selection, auto-tag start options,
  low-confidence review, rename preview, export options, credit editor, settings (all tabs), template help.
* **Jobs panel**: background batch jobs with progress, per-file results, cancel, retry failed.
