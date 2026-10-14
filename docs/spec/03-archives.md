# 03 - Archives (ComicArchive, Archivers, PageLoader)

> Status: IN PROGRESS (written incrementally). Sections below are filled as source files are read.

Source files covered (relative to `reference/comictagger`):

- `comicapi/comicarchive.py`
- `comicapi/archivers/__init__.py`, `archiver.py`, `zip.py`, `rar.py`, `sevenzip.py`, `folder.py`
- `comictaggerlib/pageloader.py`
- Related helpers in `comicapi/utils.py` (page list, natural sort, image extension detection, file digest)

## 1. Overview and responsibilities

The archive layer abstracts "a comic" (a file or a folder full of images) behind one object, `ComicArchive`,
which delegates all container I/O to a pluggable **Archiver** (strategy pattern):

| Archiver class        | `name()`     | `extension()` | `supported_extensions` (case-sensitive!) | read lib (Python)          | write strategy (Python)                          |
|-----------------------|--------------|---------------|-------------------------------------------|----------------------------|--------------------------------------------------|
| `ZipArchiver`         | `"ZIP"`      | `".cbz"`      | `{".cbz", ".zip"}`                         | `zipremove.ZipFile` (stdlib zipfile + remove/repack) | in-place append; remove + repack for replace |
| `SevenZipArchiver`    | `"Seven Zip"`| `".cb7"`      | `{".7z", ".cb7"}`                          | `py7zr` (optional extra)   | full rebuild to temp file, then append           |
| `RarArchiver`         | `"RAR"`      | `".cbr"`      | `{".cbr", ".rar"}`                         | `rarfile` (needs `unrar`/`unar`/`bsdtar`) | external `rar` executable (proprietary)          |
| `FolderArchiver`      | `"Folder"`   | `""` (default)| `set()` (default, empty)                   | filesystem                  | direct file writes                               |
| `UnknownArchiver`     | `"Unknown"`  | `""`          | `set()`                                    | -                          | nothing (all methods are protocol defaults)      |

Metadata formats ("tags", e.g. ComicRack `ComicInfo.xml`, id `"cr"`) never touch the container directly; they call
`Archiver.get_filename_list / read_file / write_file / remove_file / supports_files / get_comment / set_comment`.
So the archive layer is the only place where file-format details and data-loss risks live.

`comictaggerlib/pageloader.py` is a tiny Qt `QThread` that calls `ComicArchive.get_page(n)` in the background and
emits the bytes. In the Blazor port it becomes an async service / HTTP endpoint (see section 9).

Callers (for context; the port must preserve these contracts):

- CLI `comictaggerlib/cli.py`: `process_file_cli` -> `ComicArchive(filename, nocover.png, hash_archive=preferred_hash)`,
  `seems_to_be_a_comic_archive()`, `is_writable()`; `delete_tags` -> `has_tags` + `remove_tags`; `rename` ->
  `ca.rename(utils.unique_file(path))`; `export` -> `export_as_zip(utils.unique_file(path.with_suffix(".cbz")))`.
- GUI: `fileselectionlist.py` (adds comics, shows "read-only" column from `is_writable()` and a RAR-read-only warning
  when `archiver.name() == "RAR" and not archiver.is_writable()`), `taggerwindow.py` (save/remove tags, export to zip,
  original hash), `pagelisteditor.py` (`get_scanner_page_index`, `apply_archive_info_to_metadata(md, True, True, hash_archive="")`),
  `renamewindow.py` (`is_writable(check_archive_status=False)` then `rename`), `coverimagewidget.py` (PageLoader).
- Identification (`issueidentifier.py`, `quick_tag.py`) only reads: `seems_to_be_a_comic_archive()`, `get_page()`,
  `get_number_of_pages()`.
- "Open Folder as a Comic" in the GUI (`taggerwindow.select_folder_archive`) and the CLI flag
  `--directory/--no-recursive` are the only ways a directory becomes a `FolderArchiver` comic; normal folder opening
  expands directories recursively into files (`utils.get_recursive_filelist`).

---

## 2. Plugin registries (`comicapi/comicarchive.py` module level)

```python
archivers: list[type[Archiver]] = []   # ORDERED; first match wins
tags: dict[str, Tag] = {}              # tag id -> Tag INSTANCE; last registration wins
```

### 2.1 `load_archive_plugins(local_plugins=())`

1. If `archivers` is already non-empty: return (load-once, process-global; not thread-safe, no lock).
2. Iterate entry points of group `"comicapi.archiver"` (setup.cfg order: `zip`, `sevenzip`, `rar`, `folder`).
   For each: `ep.load()`; if `ep.module` starts with `"comicapi"` -> append to `builtin`, else to `archive_plugins`.
   Load exceptions are logged (`"Failed to load archive plugin: %s from %s"`) and skipped.
3. `archivers = [*local_plugins, *archive_plugins, *builtin]`.

Resulting builtin order: **Zip, SevenZip, Rar, Folder** (third-party/local plugins are tried before builtins).

### 2.2 `load_tag_plugins(version=f"ComicAPI/{version}", local_plugins=())`

1. If `tags` non-empty: return.
2. For each entry point in `"comicapi.tags"` (builtin only: `cr = comicapi.tags.comicrack:ComicRack`):
   instantiate `tag(version)`; builtin (`module.startswith("comicapi")`) -> `builtin[tag.id]`; else
   `tag_plugins[tag.id] = (instance, location)` with a warning if an id is overridden by another plugin.
3. Local plugins override: `tag_plugins[tag.id] = (tag(version), "Local")`.
4. Warn for each builtin id overridden by a plugin
   (`"Builtin plugin for %s tags are being overridden by a plugin from %s"`).
5. `tags = {**builtin, **{id: inst for id,(inst,loc) in tag_plugins}}`.

Note: external, non-builtin tag plugins exist in the ecosystem (`comicinfoxml` = "cix", `ct-archived-tags` = CoMet and
ComicBookLover; ComicBookLover lives in the **ZIP comment**). The comment API of the archivers exists for those.
The port only needs the ComicRack tag (`ComicInfo.xml`) unless the tags spec says otherwise, but should keep
`GetComment/SetComment` on the archiver interface (cheap, needed for ComicBookLover compatibility, and the
zip comment must be preserved on rewrite anyway).

**Port**: replace entry points with DI registration: `IEnumerable<IArchiverFactory>` in a fixed, explicit order
(Zip, SevenZip, Rar, Folder) and `IReadOnlyDictionary<string, ITagFormat>`. Build them once at startup (singletons),
no lazy global mutation.

---

## 3. `Archiver` protocol (`comicapi/archivers/archiver.py`)

Class attributes (class-level, i.e. shared by all instances of that archiver type):

| attribute              | default   | meaning |
|------------------------|-----------|---------|
| `path: pathlib.Path`   | `Path()`  | path of the archive file/folder (instance attribute, set by `open`) |
| `exe: str`             | `""`      | base name of external executable (`"rar"` for RAR). Settings may overwrite it with an absolute path (see 6.9) |
| `enabled: bool`        | `True`    | `False` if optional Python dependency is missing (`rar_support`, `z7_support`) |
| `hashable: bool`       | `True`    | whether `path` is a single hashable file (`False` for folders). **Never consulted** by `ComicArchive` (bug B-12) |
| `supported_extensions` | `set()`   | extensions (with leading dot, lower-case) used for the fast first detection pass |

Methods and their documented contract (defaults in brackets):

| method | contract |
|--------|----------|
| `get_comment() -> str` [`""`] | archive comment, always a str, `""` if unsupported |
| `set_comment(comment) -> bool` [`False`] | True on success; False if unsupported |
| `supports_comment() -> bool` [`False`] | |
| `read_file(name) -> bytes` [raises `NotImplementedError`] | `name` must come from `get_filename_list()`. Should raise `OSError` on failure |
| `remove_file(name) -> bool` [`False`] | "Rebuilding the archive without the named file is a standard way" |
| `write_file(name, data) -> bool` [`False`] | add or replace |
| `get_filename_list() -> list[str]` [`[]`] | failures return `[]` (indistinguishable from an empty archive!) |
| `supports_files() -> bool` [`False`] | arbitrary non-image files can be stored (ComicInfo.xml needs this) |
| `copy_from_archive(other) -> bool` [`False`] | replace *this* archive's content with all files of `other` |
| `is_writable() -> bool` [`False`] | archiver-level capability (not filesystem permission) |
| `extension() -> str` [`""`] | preferred extension, e.g. `".cbz"` |
| `name() -> str` [`""`] | display name |
| `classmethod is_valid(path) -> bool` [`False`] | content sniffing; must not raise |
| `classmethod open(path) -> Archiver` | `cls()`, set `path`, return. No I/O, never raises |

`UnknownArchiver(Archiver)` only overrides `name() -> "Unknown"`. Its `read_file` raises `NotImplementedError`
(not `OSError`), but `ComicArchive.get_page` never calls it because the page list is empty.

**Port interface (recommended)**:

```csharp
public interface IComicArchiver : IDisposable
{
    string Path { get; }
    string Name { get; }                 // "ZIP", "Seven Zip", "RAR", "Folder", "Unknown"
    string PreferredExtension { get; }   // ".cbz", ".cb7", ".cbr", ""
    bool IsHashable { get; }
    bool SupportsComment { get; }
    bool SupportsFiles { get; }
    bool IsWritable { get; }             // capability (rar exe present, etc.)
    IReadOnlyList<string> GetFileNames();          // throws ArchiveReadException on a corrupt archive (do NOT return [] silently)
    byte[] ReadFile(string entryName);             // throws ArchiveReadException
    Stream OpenRead(string entryName);             // for page streaming
    string GetComment();
    void SetComment(string comment);               // throws on failure
    void WriteFiles(IReadOnlyDictionary<string, byte[]?> changes); // null value = delete; ONE atomic rewrite
    void CopyFrom(IComicArchiver other);
}
```

Recommend exceptions instead of bool+log for failures, plus an atomic multi-file update (`WriteFiles`) so that
"remove ComicInfo.xml + write new ComicInfo.xml" is one rewrite (see section 7, write strategy).

---

## 4. `ComicArchive` (`comicapi/comicarchive.py`)

### 4.1 Fields

| field | type | initial | notes |
|-------|------|---------|-------|
| `md` | `dict[str, GenericMetadata]` | `{}` | cache of metadata per tag id, filled only by `load_cache` |
| `page_count` | `int or None` | `None` | cached `len(page_list)` |
| `page_list` | `list[str]` | `[]` | cached sorted image names. **Empty list doubles as "not computed"** (an archive without images is re-listed on every call) |
| `hash_archive` | `str` | ctor arg, default `""` | hash algorithm name for `original_hash` (e.g. `"sha256"`), `""` = disabled |
| `default_image_path` | `str or Path or None` | ctor arg | "nocover.png" used as substitute page when a page fails to read |
| `path` | `pathlib.Path` | absolute path | |
| `archiver` | `Archiver` | detected | |
| class `logo_data` | `bytes` | `b""` | **class-level** cache of the default image bytes (loaded once from the first non-empty `default_image_path`) |
| class `pil_available` | `bool or None` | `None` | whether Pillow imported (assigned on the *instance*, so effectively re-probed per instance) |

### 4.2 Constructor / archive detection (`__init__(path, default_image_path=None, hash_archive="")`)

1. `md = {}`, `page_count = None`, `page_list = []`, `hash_archive = hash_archive`; `reset_cache()`.
2. If `path` is already an `Archiver` instance: `self.path = path.path`, `self.archiver = path`.
   (No plugin loading in this branch, so `tags` may be empty -> later `tags[tag_id]` raises `KeyError`.)
3. Else:
   1. `self.path = pathlib.Path(path).absolute()` (absolute but NOT normalized: `..` and symlinks are kept).
   2. `self.archiver = UnknownArchiver.open(self.path)`.
   3. `load_archive_plugins()`, `load_tag_plugins()`.
   4. **Pass 1 (extension + content)**: for each archiver class in registry order:
      if `self.path.suffix in archiver.supported_extensions` **and** `archiver.is_valid(self.path)`:
      `self.archiver = archiver.open(self.path)`; stop.
      - `Path.suffix` is the text from the last `.` of the final component (`"a.b.cbz"` -> `".cbz"`,
        `".cbz"` (hidden file, no stem) -> `""`, `"Vol. 1"` -> `". 1"`), compared **case-sensitively**
        (`"X.CBZ"` fails pass 1 and is only found by pass 2).
      - Pass 1 does **not** check `enabled` (bug B-10: `.cb7` without py7zr -> `NameError`).
   5. **Pass 2 (content sniffing only)**: if nothing matched in pass 1: for each archiver class in order:
      if `archiver.enabled and archiver.is_valid(self.path)`: open it; stop.
      This is what makes mislabeled files work (a `.cbr` that is really a ZIP becomes `ZipArchiver`,
      a directory becomes `FolderArchiver`).
   6. If still nothing matched, the archiver stays `UnknownArchiver` (everything returns empty/False).
4. If `ComicArchive.logo_data` is empty and `default_image_path` is truthy: read that file fully into the class-level
   `logo_data` (raises `FileNotFoundError` out of the constructor if the file is missing).

Content sniffing per archiver (`is_valid`):

| archiver | test |
|----------|------|
| Zip | `zipfile.is_zipfile(path)`: opens the file, searches the **End Of Central Directory record** (`PK\x05\x06`) at the end of the file (last 22 bytes, or within the last 64 KiB + 22 bytes if the zip has a comment) and validates it; returns False on `OSError`. Does NOT check local headers -> a zip damaged at the beginning can still be "valid"; a zip whose tail is damaged is "invalid". Self-extracting zips / zips with prepended data are valid. |
| SevenZip | `py7zr.is_7zfile(path)`: reads the 32-byte signature header; magic `37 7A BC AF 27 1C`, then validates the start-header CRC. Returns False on `OSError`. |
| Rar | `rarfile.is_rarfile(str(path))` after `_setup_rar()`: magic `52 61 72 21 1A 07 00` (`Rar!\x1a\x07\x00`, RAR 1.5-4.x) or `52 61 72 21 1A 07 01 00` (`Rar!\x1a\x07\x01\x00`, RAR5) at offset 0 (rarfile also recognises the ancient RAR 1.4 magic `52 45 7E 5E` = `RE~^`). `RarCannotExec` -> logged, False. |
| Folder | `path.is_dir()` |

**Port**: implement `ArchiveDetector.Detect(string path)`:
- Pass 1: compare extension **case-insensitively** (`StringComparison.OrdinalIgnoreCase`) and check `IsEnabled`.
- Pass 2: magic-byte sniffing, in order Zip, 7z, RAR, Folder. Implement sniffing yourself (read first 8 bytes; for
  ZIP additionally accept files where a valid EOCD signature `50 4B 05 06` is found in the last 65557 bytes, to
  match `is_zipfile` semantics for SFX/prefixed zips). Never throw from detection; treat I/O errors as "not valid".
- Keep the same precedence (extension match first, then content).

### 4.3 Cache handling

- `reset_cache()`: `page_count = None`, `page_list.clear()`, `md.clear()`. Does **not** clear the archiver's own
  `_filename_list` cache (each archiver clears its own on write).
- `load_cache(tag_ids)`: for each id: skip if unknown or `not tag.enabled`; `md = tag.read_tags(self.archiver)`;
  store only if `not md.is_empty`. (The cached md has **not** had `apply_default_page_list` applied, unlike
  `read_tags`; callers that later read from the cache get page entries without filenames. See B-15.)
- `get_supported_tags()`: ids of enabled tags whose `supports_tags(archiver)` is True (for ComicRack: `archiver.supports_files()`).

### 4.4 Tag delegation

| method | behavior |
|--------|----------|
| `read_tags(tag_id)` | if cached in `md` -> return cached object (same instance, mutable!). Else `md = GenericMetadata()`; `tag = tags[tag_id]` (KeyError for unknown id); if `tag.enabled and tag.has_tags(archiver)`: `md = tag.read_tags(archiver)`; `md.apply_default_page_list(self.get_page_name_list())`. Return md. |
| `read_raw_tags(tag_id)` | `""` if tag disabled, else `tag.read_raw_tags(archiver)` |
| `write_tags(metadata, tag_id)` | drop `md[tag_id]` from cache; if tag disabled -> warning `"%s tags not enabled"`, return False; `apply_archive_info_to_metadata(metadata, calc_page_sizes=True, detect_double_page=True, hash_archive=self.hash_archive)` (**mutates the caller's metadata**: page_count, pages, original_hash, page sizes); return `tag.write_tags(metadata, archiver)` |
| `has_tags(tag_id)` | True if cached; False if disabled; else `tag.has_tags(archiver)` |
| `remove_tags(tag_id)` | drop cache entry; False if disabled; else `tag.remove_tags(archiver)` |

ComicRack tag specifics relevant to archives (`comicapi/tags/comicrack.py`):
- Metadata file location: **exactly `"ComicInfo.xml"` at the archive root**, matched with Python `in` on the
  filename list -> case-sensitive, no sub-directories (`"comicinfo.xml"`, `"COMICINFO.XML"`,
  `"Comic/ComicInfo.xml"` are NOT recognised; see B-07).
- `supports_tags(archive) = archive.supports_files()` (True for Zip, 7z, Rar, Folder; False for Unknown).
- `has_tags`: `supports_tags and "ComicInfo.xml" in get_filename_list() and _validate_bytes(read_file("ComicInfo.xml"))`;
  any exception -> False.
- `remove_tags`: `has_tags(archive) and archive.remove_file("ComicInfo.xml")` -> an *invalid* (unparseable)
  ComicInfo.xml can never be removed (returns False). See B-08.
- `write_tags`: if supported: `xml = read_file(...)` if `has_tags` (the existing XML is used as a template so unknown
  elements are preserved), then `archive.write_file("ComicInfo.xml", bytes)`; any exception -> False.
- For a `FolderArchiver` the file is `<folder>/ComicInfo.xml`; the comment is `<folder>/ComicTaggerFolderComment.txt`.

### 4.5 Writability

```python
def is_writable(self, check_archive_status=True) -> bool:
    if isinstance(self.archiver, UnknownArchiver): return False
    if check_archive_status and not self.archiver.is_writable(): return False
    if not (os.access(self.path, os.W_OK) and os.access(self.path.parent, os.W_OK)): return False
    return True
```

- Requires write permission on the file **and** its parent directory (parent is needed because rewrites create a
  temp file next to the archive and rename it over the original).
- `check_archive_status=False` is used by the rename window (renaming a RAR without `rar` is fine).
- `os.access` on Windows only checks the read-only attribute (not ACLs); on Linux it checks real uid permissions.
- Archiver capability: Zip/7z/Folder always True; Rar only if the `rar` exe was probed OK (see 6.8). Unknown False.
- CLI: `delete`, `copy`, `save`, `rename` require `is_writable()` (with archive status, so renaming a RAR without the
  rar exe is refused in the CLI but allowed in the GUI rename window - inconsistency B-19). `export` does not check.

**Port**: `IsWritable(checkArchiveStatus)` must additionally enforce the server's **allowed write roots**
(configured path whitelist) and reject paths that resolve (after `Path.GetFullPath` + symlink resolution) outside
them. Test the parent directory by attempting to create+delete a temp file (most reliable cross-platform check),
or check `FileAttributes.ReadOnly` plus `UnauthorizedAccessException` handling. Read-only must be surfaced in the UI
(the original shows a "read-only" column and a RAR help message).

### 4.6 Misc small methods

- `is_zip()`: `archiver.name() == "ZIP"`.
- `extension()`: `archiver.extension()` (used by rename with "auto extension": `.cbz` / `.cb7` / `.cbr` / `""` for folder).
- `seems_to_be_a_comic_archive()`: `not Unknown and get_number_of_pages() > 0 and archiver.is_valid(self.path)`.
  Note: re-runs `is_valid` (I/O) on every call; for RAR it re-runs `_setup_rar` too. The page count check happens
  first and is cached. A ZIP whose central directory was damaged *after* the page list was cached is reported as
  not a comic (that is what `test_invalid_zip` asserts).
- `rename(path)`: `new_path = Path(path).absolute()`; return if equal to current path (`Path` equality:
  case-sensitive on POSIX, case-insensitive on Windows); `os.makedirs(new_path.parent, 0o777, exist_ok=True)`;
  `shutil.move(self.path, new_path)`; `self.path = new_path`; **`self.archiver.path = pathlib.Path(path)` (NOT
  absolutised - inconsistent with `self.path`, bug B-14)**. Caches are not reset (fine: content unchanged).
  `shutil.move` = `os.rename` if possible, else copy2 + unlink (cross-device); on POSIX `os.rename` silently
  **overwrites** an existing destination (callers protect with `utils.unique_file`, which is racy: B-13).
  A case-only rename on Windows ("batman.cbz" -> "Batman.cbz") is treated as "same path" and skipped.
- `utils.unique_file(path)`: returns `path` if it does not exist, else tries `stem + " (1)" + suffix`,
  `" (2)"`, ... (the counter is appended to the ORIGINAL stem each time) until a non-existing name is found.
  Test vectors: `test.cbz` (absent) -> `test.cbz`; `test.cbz` exists -> `test (1).cbz`.

### 4.7 Pages

```python
def get_page_name_list(self) -> list[str]:
    if not self.page_list:
        self.__import_pil__()           # extends KNOWN_IMAGE_EXTENSIONS with every format Pillow can OPEN
        self.page_list = utils.get_page_name_list(self.archiver.get_filename_list())
    return self.page_list

def get_number_of_pages(self) -> int:
    if self.page_count is None:
        self.page_count = len(self.get_page_name_list())
    return self.page_count

def get_page_name(self, index) -> str:
    if index is None: return ""
    page_list = self.get_page_name_list()
    if len(page_list) == 0 or index >= len(page_list): return ""
    return page_list[index]          # NEGATIVE index -> Python wraps around (index -1 = last page)!  (B-16)

def get_page(self, index) -> bytes:
    image_data = b""
    filename = self.get_page_name(index)
    if filename:
        try:
            image_data = self.archiver.read_file(filename) or b""
        except Exception:
            logger.exception("Error reading in page %d. Substituting logo page.", index)
            image_data = ComicArchive.logo_data      # may itself be b"" if no default image was ever given
    return image_data
```

`utils.get_page_name_list(files)` (comicapi/utils.py):

```python
files = os_sorted(files)                         # natural / OS sort, section 5
page_list = [name for name in files
             if os.path.splitext(name)[1].casefold() in KNOWN_IMAGE_EXTENSIONS
             and os.path.basename(name)[0] != "."]
```

- Sorting happens on the **full list** (including non-images) and the filter is applied afterwards (order of the
  remaining images is the same as sorting the images alone).
- `os.path.splitext`: extension = from the last `.` of the last path component; **leading dots of the basename are
  not treated as an extension separator** (`".jpg"` -> ext `""`). Uses OS separators: on Windows both `/` and `\`
  separate components; on POSIX only `/`.
- `.casefold()` -> case-insensitive extension check (`.JPG`, `.Jpeg` accepted).
- Hidden files (basename starts with `.`, e.g. macOS `._page1.jpg` resource forks, `.ignored.jpg`) are excluded.
  `os.path.basename(name)[0]` raises `IndexError` if a name ends with a separator (directory entry). Zip/7z exclude
  directory entries, RAR excludes zero-size entries, so this does not happen in practice.
- Sub-directories are allowed: pages inside folders are included and sorted as paths (section 5).
- `__MACOSX/` folders: NOT filtered explicitly. `__MACOSX/._page.jpg` is excluded only because of the leading dot of
  the basename. A real image inside `__MACOSX` without leading dot would become a page. (Port: also exclude any path
  component equal to `__MACOSX`, case-insensitive - documented deviation.)
- Thumbs.db, .txt, .xml, .nfo, .acbf, fonts etc. are not images and are ignored.

`KNOWN_IMAGE_EXTENSIONS` (initial value, `comicapi/utils.py` line 197):

```python
KNOWN_IMAGE_EXTENSIONS = {".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif"}
```

`ComicArchive.__import_pil__()` then adds **every extension Pillow can open** (`Image.EXTENSION` filtered by
`Image.OPEN`), i.e. with a stock Pillow 10/11 install additionally (non-exhaustive; depends on the Pillow build and
plugins such as pillow-avif-plugin / pillow-jxl-plugin):
`.bmp .dib .bw .rgb .rgba .sgi .cur .dcx .dds .eps .ps .fit .fits .fli .flc .ftc .ftu .gbr .icns .ico .im .iim
.jfif .jpe .jp2 .j2k .jpc .jpf .jpx .j2c .mpg .mpeg .msp .pcd .pcx .pxr .pbm .pgm .ppm .pnm .pfm .psd .qoi .bufr
.grib .h5 .hdf .tga .icb .vda .vst .tif .tiff .xbm .xpm .emf .wmf .apng .blp .ras .jxl` ...

Consequence: **page detection depends on the installed Pillow version** (a `.psd`, `.tif` or `.bmp` file in an archive
is a page with Pillow, not without), and the first `get_page_name_list` call mutates a module-level set (global side
effect; order of calls matters - `utils.get_page_name_list` called directly before any `ComicArchive` touched Pillow
uses the small set).

**Port decision**: use a fixed, explicit, case-insensitive set. Recommended:
`.jpg .jpeg .jpe .jfif .png .gif .webp .avif .bmp .tif .tiff .jxl .heic .heif` (formats the port can decode with
SixLabors.ImageSharp plus optional decoders, e.g. Magick.NET for avif/jxl/heic). Make it configurable. Document that
the page index of `ComicInfo.xml <Page Image="n">` depends on this set, so changing it changes page mapping for
archives containing exotic files; keep it stable once released.

