# 03 - Archives (ComicArchive, Archivers, PageLoader)

> Status: COMPLETE (sections 1-7 + Known bugs & fixes).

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
emits the bytes. In the Blazor port it becomes an async service / HTTP endpoint (see section 6).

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
| `exe: str`             | `""`      | base name of external executable (`"rar"` for RAR). Settings may overwrite it with an absolute path (see 5.3.7) |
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
- Archiver capability: Zip/7z/Folder always True; Rar only if the `rar` exe was probed OK (see 5.3.6). Unknown False.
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
files = os_sorted(files)                         # natural / OS sort, section 4.12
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
- Sub-directories are allowed: pages inside folders are included and sorted as paths (section 4.12).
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


### 4.8 Scanner page guess (`get_scanner_page_index() -> int | None`, comicarchive.py:286-332)

Heuristic used by the page list editor to mark the last page as a scanner credit page.

1. `name_list = get_page_name_list()`, `count = get_number_of_pages()`. If `count < 5` -> `None`.
2. For each page take the **basename** (`os.path.split(name)[1]`, OS separators) and bucket by `len(basename)`
   (length in Python code points, not bytes / UTF-16 units).
3. Sort buckets by `(occurrences, length)` **descending**; the first bucket's length is `mode_length`
   (tie on occurrences -> the **longer** length wins).
4. `final_name` = basename of the last page (`name_list[count-1]`).
5. `prefix = os.path.commonprefix([basenames whose length == mode_length])` (character-wise, case-sensitive).
6. If `mode_length <= 7 and prefix == ""` ("probably all numbers"): scanner page = `count-1` only if
   `len(final_name) > mode_length`.
   Elif `not final_name.startswith(prefix)`: scanner page = `count-1`.
   Else `None`.

Edge cases: when `mode_length > 7` and `prefix == ""`, `startswith("")` is True -> always `None`. Only the last page
is ever considered. Test vectors: `01.jpg`..`09.jpg` + `zzz_scan.jpg` -> 9; `p01.jpg`..`p10.jpg` -> None
(prefix `"p"`); `Batman 001.jpg`..`Batman 009.jpg` + `Scanner.jpg` -> 9 (prefix `"Batman 00"`).

**Port**: `int? GuessScannerPageIndex(IReadOnlyList<string> pages)` as a pure function; split the basename on both
`/` and `\` independent of OS; count length in code points (`name.EnumerateRunes().Count()`) to match Python.

### 4.9 `apply_archive_info_to_metadata(md, calc_page_sizes=False, detect_double_page=False, *, hash_archive="")` (comicarchive.py:362-410)

Mutates `md` in place (SRC-13). Steps:

1. `hash_archive = hash_archive` (no-op line; the **parameter** is used, not `self.hash_archive`; `write_tags`
   passes `self.hash_archive`, the page list editor passes `""`).
2. `md.page_count = get_number_of_pages()`.
3. `md.apply_default_page_list(get_page_name_list())` (see 01-metadata-and-tags.md: merges existing `md.pages` by
   `archive_index`, sets `filename`, first page = FrontCover if no cover set).
4. If `not seems_to_be_a_comic_archive()` -> return (no hash, no sizes; `page_count = 0` is still set).
5. **Original hash**: if `hash_archive in hashlib.algorithms_available and not md.original_hash`:
   - `hasher = getattr(hashlib, hash_archive, hash_archive)` (constructor if hashlib exposes it, else the string,
     which `file_digest` passes to `hashlib.new`). `algorithms_available` names are lower-case (`"md5"`, `"sha1"`,
     `"sha256"`, `"sha512"`, `"sha3_256"`, `"blake2b"`, `"shake_128"`, OpenSSL extras such as `"sm3"`);
     the comparison is case-sensitive (`"SHA256"` -> silently no hash).
   - Opens `self.archiver.path` with mode `"b+r"` (**read/write**; fails on read-only files/shares and locks the file
     on Windows, SRC-12). For a `FolderArchiver` the path is a directory -> `IsADirectoryError`/`PermissionError`,
     logged as `"Failed to calculate original hash for '%s'"` (`hashable` flag not consulted, B-12).
   - `utils.file_digest(file, hasher)`: stdlib `hashlib.file_digest` on 3.11+, backport on <3.11 (utils.py:51-87);
     reads the whole file in 256 KiB (`2**18`) chunks.
   - If `digest.hexdigest` takes a parameter (SHAKE variants): `length = digest.name.rpartition("_")[2]`; if not
     all digits -> `"128"`; `hexdigest(int(length)//8)` (shake_128 -> 16 bytes = 32 hex chars, shake_256 -> 32 bytes).
   - `md.original_hash = FileHash(digest.name, hexdigest)` (`digest.name` e.g. `"sha256"`, `"blake2b"`).
   - An existing `original_hash` is never overwritten (it identifies the file *before* the first tagging; it is
     NOT the hash of the current file).
   - Any exception -> logged, hash left unset.
6. If `not calc_page_sizes` -> return.
7. For every `p in md.pages` where **any** of `byte_size, height, width, double_page` is `None`:
   - `data = get_page(p.archive_index)`; `p.byte_size = len(data)`.
     - Out-of-range `archive_index` (stale `<Page>` entries from a ComicInfo that does not match the archive):
       `get_page` returns `b""` -> `byte_size = 0` is stored (B-21).
     - Negative index wraps to pages from the end (B-16).
     - Read failure -> `get_page` returns the **nocover logo bytes** -> the logo's size/dimensions are stored as
       this page's `ImageSize/ImageWidth/ImageHeight` (B-20).
   - If `data` is empty or Pillow is missing -> continue (only byte_size set).
   - `Image.open(BytesIO(data)).size` (Pillow parses only the header; no full decode) -> `p.width, p.height`.
   - If `detect_double_page`: `p.double_page = p.is_double_page()` = `double_page or (w >= h and w > 0 and h > 0)`
     (square pages count as double pages).
   - Any exception (undecodable image) -> logged `"Error decoding image [%s] %s :: image %s"`; the page keeps the
     values set so far (byte_size set, dims None) and is therefore re-read on every later call.
   Pages whose four values are all set are never re-measured, even if the archive content changed.

Called by `write_tags` once **per tag format written** (SRC-13: all pages re-read per format).

**Port**:
- Compute an `ArchiveInfo` (page names, count, per-page byte size + dimensions + double flag, optional hash) **once per
  archive version** (key: full path + length + last-write time) and cache it; apply it to a *copy* of the metadata.
- Hash on a `FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)` with `IncrementalHash` /
  `SHA256.HashDataAsync(stream)`; supported names `md5, sha1, sha256, sha384, sha512` (+ `sha3_256/384/512` where
  `SHA3_256.IsSupported`), compared case-insensitively; skip when `IsHashable == false`. blake2b/shake are not in the
  .NET BCL: existing values are read and preserved verbatim, never recomputed; unsupported configured names produce a
  settings validation warning instead of silently doing nothing.
- Read dimensions header-only (`SixLabors.ImageSharp.Image.Identify(stream)`); on failure leave dims null, never
  substitute placeholder values; out-of-range page entries are reported, not given size 0.

### 4.10 `metadata_from_filename(parser=ORIGINAL, remove_c2c=False, remove_fcbd=False, remove_publisher=False, split_words=False, allow_issue_start_with_letter=False, protofolius_issue_number_scheme=False)` (comicarchive.py:412-460)

Builds a fresh `GenericMetadata` from `utils.parse_filename(self.path.name, ...)` (see 04-filename-parser.md).
`self.path.name` = final component incl. extension (for a folder archive: the folder name).

| GenericMetadata field | `filename_info` key | conversion |
|---|---|---|
| `alternate_number` | `alternate` | `xlate` (str; `""`/None -> None) |
| `issue` | `issue` | `xlate` |
| `issue_count` | `issue_count` | `xlate_int` (SRC-16) |
| `publisher` | `publisher` | `xlate` |
| `series` | `series` | `xlate` |
| `title` | `title` | `xlate` |
| `volume` | `volume` | `xlate_int` |
| `volume_count` | `volume_count` | `xlate_int` |
| `year` | `year` | `xlate_int` |
| `scan_info` | `remainder` | `xlate` |

Then, in this order: `fcbd` truthy -> `format = "FCBD"` and `tags.add("FCBD")`; `c2c` truthy -> `tags.add("c2c")`;
`annual` truthy -> `format = "Annual"`; `format` non-empty -> `format = filename_info["format"]` (overrides the two
before). Finally `is_empty = False` **unconditionally**, even when nothing was parsed.

**Port**: `FilenameMetadataExtractor.Extract(string fileName, FilenameParserOptions)` returning a new record;
`IsEmpty` derived from the fields instead of being forced to false.

### 4.11 `export_as_zip(zip_filename)` (comicarchive.py:462-468)

```python
if self.archiver.name() == "ZIP": return True        # nothing done: no copy, extension not fixed (#820)
zip_archiver = ZipArchiver.open(zip_filename)
return zip_archiver.copy_from_archive(self.archiver)  # see 5.1
```

- The target is created/overwritten **directly** (no temp file); a failure leaves a partial `.cbz` behind (B-22).
- The CLI passes `utils.unique_file(path.with_suffix(".cbz"))`; the GUI asks and optionally deletes the original
  afterwards (see 07/08 specs). A folder archive exports fine: all files incl. `ComicTaggerFolderComment.txt` become
  entries, and the comment text additionally becomes the zip comment.
- Entry names are copied verbatim (unsafe names stay in the zip; SRC-10).

**Port**: `ExportToCbz(target)` always copies (ZIP content with a wrong extension too, fixing the extension;
KI-REQ-10, #820), writes to a temp file in the target directory, verifies (re-open, entry count, full read with CRC
check), then `File.Move(tmp, target, overwrite: false)`; optional deletion of the original only after verification
(#696, KI-REQ-02, KI-REQ-07).

### 4.12 Natural sort (`utils.os_sorted`, utils.py:172-194)

```python
def os_sorted(lst):
    key = _custom_key
    if icu_available or platform.system() == "Windows":
        key = natsort.os_sort_keygen()
    return sorted(sorted(lst), key=key)
```

- The inner `sorted(lst)` (plain code-point order) acts as the stable tie-breaker.
- Windows: `natsort.os_sort_keygen()` uses the Windows shell comparison (`StrCmpLogicalW`, Explorer order).
- With PyICU installed: ICU collation with numeric ordering (locale dependent).
- Otherwise `_custom_key`: natsort's fallback OS key (path-aware, case-insensitive, numbers as ints); every key
  component that is a sequence starting with `""` followed by an int (a path component that **starts with a digit**)
  is rewritten to start with `"a"`. Effect (medium confidence): digit-leading names no longer sort before *all*
  letter-leading names but where a name starting with "a" would be.
- So the result differs per OS / installed packages (SRC-19), which shifts ComicInfo `<Page Image="n">` indexes.

**Port (SRC-19)**: one `NaturalPathComparer : IComparer<string>`, identical on all OS:
1. Split both names on `/` and `\`; compare component by component (a path that is a prefix of the other sorts first).
2. Tokenise each component into ASCII digit runs and non-digit runs.
3. Digits vs digits: numeric without overflow (strip leading zeros, longer run is larger, then ordinal); if equal,
   fewer leading zeros first. Digits vs text: digits first. Text vs text: `string.Compare(a, b,
   CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace)`.
4. Final tie-breaker: `StringComparer.Ordinal`.
Test vectors: `page1 < page2 < page10`; `01.jpg < Cover.jpg` (digits before letters: documented deviation from the
Linux `_custom_key` behaviour); `a/2.jpg < a/10.jpg < b/1.jpg`. Keep the comparer stable once released.

---

## 5. Archiver implementations (`comicapi/archivers/*.py`)

Common pattern for all four: a per-instance `_filename_list` cache (empty list = "not cached", so empty archives are
re-listed every call); every mutating method clears it first; the container is **re-opened on every call** (no
long-lived handle, except RAR's cached `RarFile`). Failures are logged and turned into `False` / `[]` / re-raised
inconsistently (summarised per method below). None of the archivers takes a lock (KI-REQ-12).

### 5.1 `ZipArchiver` (zip.py)

Libraries: stdlib `zipfile` + `zipremove.ZipFile` (pinned `zipremove==0.9.2` for Python < 3.16; adds
`ZipFile.remove(name) -> ZipInfo` and `ZipFile.repack([infos])`, i.e. in-place deletion of entries), `chardet>=5.1,<6`.
`supported_extensions = frozenset((".cbz", ".zip"))`; `is_writable() = True`; `extension() = ".cbz"`; `name() = "ZIP"`;
`supports_comment() = True`; `supports_files() = True`; `is_valid = zipfile.is_zipfile(path)` (section 4.2).

#### 5.1.1 `get_filename_list()` (zip.py:84-93)
`[i.filename for i in ZipFile(path).infolist() if not i.is_dir()]` (`is_dir()` = name ends with `/`).
- Order = central directory order; **duplicates are kept** (a zip may contain two `ComicInfo.xml`).
- Name decoding by `zipfile`: UTF-8 if general-purpose flag bit 11 (0x800) is set, else **cp437** (no
  `metadata_encoding` argument passed), so Shift-JIS/GBK/cp1252 names become cp437 mojibake (consistent for reading,
  wrong for display/sorting).
- `ZipInfo` replaces `os.sep` by `/` when constructed, so on Windows a name stored with `\` is listed with `/`; on
  POSIX it keeps `\` (platform-dependent page names).
- `BadZipFile`/`OSError` -> logged `"Error listing files in zip archive [%s]: %s"`, returns `[]` (not cached).

#### 5.1.2 `read_file(name)` (zip.py:48-55)
Opens the zip, `zf.read(name)` (decompresses fully into memory, CRC checked at end of stream). `BadZipFile`/`OSError`
-> logged, re-raised. Not caught (propagate unlogged): `KeyError` (name missing), `NotImplementedError` (unsupported
compression method such as Deflate64 = 9 or PPMd = 98), `RuntimeError` (encrypted entry, no password).
`get_page` catches all of them and substitutes the logo.
With duplicate names `zf.read(name)` returns the **last** entry of that name (`NameToInfo` keeps the last).

#### 5.1.3 `write_file(name, data)` (zip.py:69-82) - in place, NOT atomic (SRC-08)
```python
files = self.get_filename_list(); self._filename_list = []
with ZipFile(self.path, mode="a", allowZip64=True, compression=zipfile.ZIP_DEFLATED) as zf:
    if archive_file in files:
        zf.repack([zf.remove(archive_file)])   # removes the entry's bytes and shifts all following entries in place
    zf.writestr(archive_file, data)            # appended after the last entry; central directory rewritten on close
```
- Membership test uses the (possibly stale) cached list; case-sensitive.
- `writestr` with a str name: `date_time` = current **local** time, `compress_type = ZIP_DEFLATED` (zlib level 6),
  `external_attr = 0o600 << 16`, UTF-8 flag set only if the name is not ASCII.
- With duplicate names only the last one is removed (`remove` -> `getinfo` -> last match); the earlier duplicate
  stays (medium confidence regarding zipremove internals) -> B-29.
- A crash, full disk or I/O error during `repack` (which moves potentially hundreds of MB inside the same file) or
  while writing the new central directory **corrupts the archive** (no temp file). This is the main data-loss path
  (#461, #854; KI-REQ-02).
- Mode `"a"` on a file that is not a zip (is_zipfile False) would append a new zip to the end of it; not reachable
  in practice because the archiver was chosen by `is_zipfile`.
- `BadZipFile`/`OSError` -> logged `"Error writing zip archive [%s]: %s :: %s"`, returns False (archive may already
  be half-modified). Other exceptions propagate.

#### 5.1.4 `remove_file(name)` (zip.py:57-67)
Same as write without the `writestr`. Returns **True even if the name was not in the archive**.

#### 5.1.5 Comments (zip.py:31-46)
- `get_comment()`: `enc = chardet.detect(zf.comment, True)` (2nd arg = `should_rename_legacy`); `if enc["confidence"] > 60`
  -> decode with detected encoding (fallback UTF-8 `errors="replace"` on `UnicodeDecodeError`); else
  `zf.comment.decode("utf-8", errors="replace")`. chardet confidence is 0.0-1.0, so the detected branch is **dead**
  and every comment is decoded as UTF-8 with U+FFFD replacement (SRC-09). An empty comment -> `""`.
  Exceptions while opening (`BadZipFile`, `OSError`) are **not caught** (raise to the caller).
- `set_comment(comment)`: opens mode `"a"`, `zf.comment = comment.encode("utf-8")`; on close `zipfile` rewrites
  central directory + EOCD with the new comment (in place). Comments > 65535 bytes are truncated by `zipfile` with a
  warning (`"Archive comment is too long; truncating to 65535 bytes"`). No exception handling: errors propagate;
  otherwise always True.
- Re-encoding: a cp1252/Shift-JIS comment read as mojibake and written back is permanently damaged (consequence of SRC-09).

#### 5.1.6 `rebuild(exclude_list)` (zip.py:98-126) - dead code
Not called anywhere (zip write/remove use `repack`). Copies all entries except `exclude_list` into a
`tempfile.NamedTemporaryFile(dir=<archive dir>, delete=False)` via `zout.writestr(item, buffer)` (keeps ZipInfo:
name, date, compress type, attributes), copies the comment, then `self.path.unlink()` **before**
`shutil.move(temp, path)` (B-23 pattern). Do not port; the port's atomic rewrite (section 7.2) replaces it.

#### 5.1.7 `copy_from_archive(other)` (zip.py:128-147) - used by `export_as_zip`
```python
with ZipFile(self.path, mode="w", allowZip64=True) as zout:      # truncates/creates the target directly
    for filename in other.get_filename_list():
        data = other.read_file(filename)
        if data is not None: zout.writestr(filename, data)       # ZIP_STORED (no compression arg!), date = now
comment = other.get_comment()
if comment is not None and not self.set_comment(comment): return False   # always rewrites, even for ""
```
- Entries are **stored uncompressed** (default `ZIP_STORED`), timestamps = export time, all entries of the source
  incl. non-images, in the source's listing order; RAR's zero-size entries and 7z/zip directory entries are not
  copied (empty files and directories are lost).
- Any exception -> logged `"Error while copying to zip archive [%s]: from %s to %s"`, False, **partial target left
  on disk** (B-22). A single unreadable page aborts the whole export.
- Names are not sanitised (SRC-10); a source name containing `\` is written as `/` on Windows only.

### 5.2 `SevenZipArchiver` (sevenzip.py)

Library `py7zr<1` (optional extra `7z`; `enabled = z7_support`). `supported_extensions = {".7z", ".cb7"}`;
`is_writable() = True`; `extension() = ".cb7"`; `name() = "Seven Zip"`; `supports_files() = True`;
`supports_comment()` default **False**; `get_comment() = ""`, `set_comment() = False` (`# @todo: Implement Comment?`).
`is_valid = py7zr.is_7zfile(path)` (raises `NameError` if py7zr missing and reached via pass 1, B-10).

- `get_filename_list()`: `[f.filename for f in SevenZipFile(path).list() if not f.is_directory]`; `Bad7zFile`/`OSError`
  -> logged `"Error listing files in 7zip archive [%s]: %s"`, `[]`. Other py7zr errors (e.g. `PasswordRequired`,
  `UnsupportedCompressionMethodError`) propagate.
- `read_file(name)`: `SevenZipFile(path).read([name])[name].read()`; opened per call. For **solid** archives (the 7z
  default) py7zr decompresses the folder from its start up to the requested file every time -> reading all pages is
  O(n^2) in decompression work. Missing name -> `KeyError` (propagates, not logged). `Bad7zFile`/`OSError` -> logged,
  re-raised.
- `remove_file(name)`: `rebuild([name])`.
- `write_file(name, data)`: if `name in get_filename_list()`: `rebuild([name])` (False -> return False); then
  `SevenZipFile(path, "a").writestr(data, name)` (appends a new folder **in place**; not atomic). `Bad7zFile`/`OSError`
  -> logged, False.
- `rebuild(exclude_list)`: `targets = [n for n in zin.getnames() if n not in exclude_list]` (getnames includes
  directories); writes `zin.read(targets)` (**every remaining file fully in RAM** as BytesIO) to a
  `NamedTemporaryFile(dir=<archive dir>, delete=False)` with `writef(buffer, name)` (default py7zr filters, i.e. LZMA2
  solid; original compression settings, timestamps, attributes, empty directories and encryption are lost), then
  `self.path.unlink(missing_ok=True)` -> `tmp.close()` -> `shutil.move(tmp.name, path)` (B-23: original deleted before
  the replacement is in place). Errors -> `"Error rebuilding 7zip file [%s]: %s"`, False; the temp file is left behind
  on failure (`delete=False`, B-30).
- `copy_from_archive(other)`: `SevenZipFile(path, "w")` directly on the target, `writestr(data, filename)` per source
  file; comment dropped; any exception -> logged, False, partial file left.

### 5.3 `RarArchiver` (rar.py)

Library `rarfile>=4.0` (optional extra `cbr`; `enabled = rar_support`; module logs `"rar unavailable"` at import when
missing). Reading uses rarfile, which parses headers in pure Python but **needs an external tool to decompress**
(`unrar`, `unar`, `bsdtar`, or 7-Zip). Writing uses the proprietary `rar` command line tool (`exe = "rar"`).
`supported_extensions = frozenset({".cbr", ".rar"})`; `extension() = ".cbr"`; `name() = "RAR"`;
`supports_comment() = True`; `supports_files() = True`.

On Windows every subprocess gets `STARTUPINFO` with `STARTF_USESHOWWINDOW` (no console window pops up).

Class-level state (shared by all instances, process-wide): `_rar_setup: rarfile.ToolSetup | None`,
`_writeable: bool | None`, `_exe_ok: bool | None`. Instance state: `_rar` (cached `RarFile`), `_filename_list`.
`_reset()` clears both instance caches (called by every mutator).

#### 5.3.1 `get_rar_obj()` (rar.py:348-360)
Returns the cached `RarFile(str(path))`, creating it on first use. `OSError`/`rarfile.Error` -> logged
`"Unable to get rar object [%s]: %s"`, returns None. Any other exception (e.g. `ValueError` from a malformed header,
#818/#788) **propagates** (SRC-11). If rarfile is missing -> None.

#### 5.3.2 `get_filename_list()` (rar.py:205-225)
`[item.filename for item in rarc.infolist() if item.file_size != 0]`, retried up to 7 times on `OSError`.
- Excludes directories **and every zero-byte file** (an empty `ComicInfo.xml` is invisible; B-31).
- Order = archive order; rarfile normalises `\` to `/` in names.
- `rarc is None` or rar unsupported -> `[]`.

#### 5.3.3 `read_file(name)` (rar.py:98-140)
- `rarc is None` -> returns `b""` (does **not** raise; `get_page` then yields an empty page, not the logo).
- Up to 7 tries: `data = rarc.open(name).read()`; if `rarc.getinfo(name).file_size != len(data)` -> log
  `"Error reading rar archive [file is not expected size: %d vs %d]  %s :: %s :: tries #%d"` and retry.
  `OSError` -> logged, retry. Any other exception (`rarfile.BadRarFile`, `NoRarEntry`, `RarCannotExec`, CRC errors,
  `PasswordRequired`) -> logged `"Unexpected exception ..."`, break. After the loop: bare `raise OSError` (original
  reason lost; B-32).
- Each compressed read spawns one external unrar/bsdtar process; for solid RARs the tool decompresses from the
  start each time (O(n^2) for full page scans, like 7z). Stored (uncompressed) entries are read directly by rarfile.

#### 5.3.4 Writing via `rar` (all run with `capture_output=True`, `cwd` = archive directory unless noted)
| operation | command line (list form, no shell) | notes |
|---|---|---|
| `write_file(name, data)` | `[exe, "a", f"-w{working_dir}", f"-si{archive_name}", f"-ap{archive_parent}", "-c-", "-ep", path]`, `input=data` | `archive_name = PurePosixPath(name).name`; `archive_parent = str(PurePosixPath(name).parent).lstrip("./")` (`"."` -> `""`; but **all** leading `.`/`/` chars are stripped, so `.meta/x.xml` is stored under `meta/`, B-25). `-si<name>` reads the file data from stdin; `rar a` replaces an existing entry of the same name (no separate remove). No `encoding` -> stderr logged as bytes. |
| `remove_file(name)` | `[exe, "d", f"-w{working_dir}", "-c-", path, name]`, `stdin=DEVNULL`, `encoding="utf-8"` | `name` is interpreted by rar as a file mask (wildcards `*`/`?`) and a leading `-` would be parsed as a switch (no `--`), low risk because only fixed names like `ComicInfo.xml` are passed. Non-zero exit -> `"Error removing file from rar archive [exitcode: %d]: %s :: %s"`, False. |
| `set_comment(comment)` | `[exe, "c", f"-w{working_dir}", "-c-", f"-z{tmp_file}", str(path)]`, `cwd=tmp_dir` | comment written UTF-8 to `<TemporaryDirectory>/rar_comment.txt`; requires only `rar_support and exe` (not `is_writable`). How rar decodes the comment file without `-sc` switch is tool-version dependent (low confidence). Non-zero exit -> False; `OSError` (exe missing) -> logged, False. |
| `copy_from_archive(other)` | `[exe, "a", f"-w{working_dir}", "-r", "-c-", str(rar_path.absolute()), "."]`, `cwd=<tmp>/rar` | every source file is first extracted to `<system temp dir>/rar/<name>` (names unsanitised -> zip-slip, SRC-10); `rar_path = (<tmp> / path.name).with_suffix(".rar")`; then `self.path.unlink(missing_ok=True)` + `shutil.move(rar_path, path)` (cross-volume copy from the system temp dir; B-23). Comment not copied. Only used by tests. |

`working_dir` = `os.path.dirname(os.path.abspath(path))`; `-w` makes rar put its own temp archive next to the
target, and rar itself replaces the archive only after success (so rar-based writes are atomic as far as rar is).
`-c-` disables comment display. Return code 0 = success, anything else (e.g. 9 = create error, 10 = no files) = False.
`write_file` and `remove_file` return False without running anything if `exe` is empty; they do **not** check
`is_writable()` themselves.

#### 5.3.5 `is_valid(path)` (rar.py:331-342)
If rar_support: `_setup_rar()` then `rarfile.is_rarfile(str(path))` (magic check, section 4.2); `RarCannotExec`
-> logged, False.

#### 5.3.6 `_setup_rar()` / `is_writable()` (rar.py:277-329)
```python
cls._exe_ok = False
if cls._writeable is None:                       # only on the first call per process
    try:
        cls._writeable = subprocess.run((cls.exe,), capture_output=True, ...).stdout.strip().startswith(b"RAR")
        cls._exe_ok = True
    except OSError:
        cls._writeable = False
if cls._rar_setup is None:                       # only on the first call per process
    orig = rarfile.UNRAR_TOOL
    if cls._exe_ok: rarfile.UNRAR_TOOL = cls.exe # use `rar` itself as the extraction tool
    try:  cls._rar_setup = rarfile.tool_setup(sevenzip=False, sevenzip2=False, force=True)  # unrar/unar/bsdtar only
    except rarfile.RarCannotExec: rarfile.UNRAR_TOOL = orig  (and retry below)
    if not success: cls._rar_setup = rarfile.tool_setup(force=True)   # allow 7z; RarCannotExec -> logged
if not cls._writeable: cls._log_not_writeable(cls.exe or "rar")     # functools.cache -> warned once per exe
```
- The probe runs `rar` with **no arguments** and checks that its banner (stdout) starts with `RAR` (e.g.
  `"RAR 7.01   Copyright (c) 1993-2024 Alexander Roshal"`); exit code ignored. `WinRAR.exe`/`unrar` fail the probe.
- `is_writable() = bool(_writeable and exe and (os.path.exists(exe) or shutil.which(exe)))`.
- The probe result is cached for the process lifetime: changing the rar path in the GUI settings at runtime does not
  re-probe, so a RAR stays read-only (or stays "writable" with a now-missing tool) until restart (B-24, medium-high
  confidence). The probe runs during archive detection (`is_valid`), i.e. even for zip files that reach pass 2.
- rarfile's global `UNRAR_TOOL` is mutated (process-global side effect).

#### 5.3.7 `rar` executable setting (`comictaggerlib/ctsettings/plugin.py:27-36, 63-81`)
For every archiver with a non-empty `exe`, a setting `--<sanitize_name(exe)>` (here `--rar`, group `"Archive"`,
default `"rar"`, help `"Path to the %(default)s executable"`) is registered; archivers sharing an exe share one
option. `validate_archive_settings`: if the configured value is non-empty and differs from its own basename (i.e. it
contains a directory part) it is made absolute with `os.path.abspath` (relative to the **current working directory**),
then assigned to the class attribute `archiver.exe`. The GUI file picker filter is `"Rar Program (Rar.exe)"`.

**Port**: no external RAR tool (KI-REQ-10, #753 ff.); setting is dropped.

### 5.4 `FolderArchiver` (folder.py)

`hashable = False`; `supported_extensions` empty (only found by pass 2 via `is_valid = path.is_dir()`);
`extension() = ""`; `name() = "Folder"`; `is_writable() = True`; `supports_comment() = True`; `supports_files() = True`.
Instance attribute `comment_file_name = "ComicTaggerFolderComment.txt"`.

- `get_filename_list()`: `os.walk(path)` (top-down, `followlinks=False`: symlinked directories are not descended,
  symlinked files are listed); each file as `os.path.relpath(join(root, f), path).replace(os.sep, "/")`. Includes
  hidden files, `ComicInfo.xml` and the comment file (both non-images, so not pages). Order = filesystem order
  (sorted later). `os.walk` ignores errors by default, so unreadable sub-directories are **silently skipped** (the
  `except OSError` is effectively unreachable). An empty folder returns `[]` and is re-walked on each call.
- `read_file(name)`: `(path / name).read_bytes()`; `OSError` -> logged `"Error reading folder archive [%s]: %s :: %s"`,
  re-raised. **No containment check**: an absolute name or `..` reads outside the folder (B-27).
- `write_file(name, data)`: `mkdir(parents=True, exist_ok=True)` for the parent, then `open(path / name, "wb")` and
  write - truncates the existing file first, not atomic (crash -> empty/partial `ComicInfo.xml`). `OSError` ->
  logged, False. Same missing containment check (B-27).
- `remove_file(name)`: `unlink(missing_ok=True)`; True also when absent; `OSError` -> False.
- `get_comment()`: `(path / "ComicTaggerFolderComment.txt").read_text()` with the **locale default encoding**
  (cp1252 on most Windows installs) while `set_comment` writes UTF-8 (B-26). `OSError` -> `""`;
  `UnicodeDecodeError` propagates.
- `set_comment(comment)`: non-empty -> `write_file(comment_file_name, comment.encode("utf-8"))`; empty -> delete the
  comment file, True.
- `copy_from_archive(other)`: for each source file `write_file(filename, data)` **ignoring its return value**
  (failed files silently missing, B-28; names unsanitised, SRC-10); then `set_comment(other.get_comment())`. Exceptions
  -> logged `"Error while copying archive from %s to %s"`, False. Existing files in the folder are not removed
  (the docstring "Replace the current zip" is copy-pasted).

---

## 6. `PageLoader` (`comictaggerlib/pageloader.py`)

`class PageLoader(QtCore.QThread)`: loads one page image in a background thread for `coverimagewidget.py`.

| member | behavior |
|---|---|
| `loadComplete = pyqtSignal(bytes)` | emitted with the page bytes (delivered to the GUI thread via queued connection) |
| class `instanceList: list[QThread]` | strong references to running loaders so the GC does not reap a running thread |
| class `mutex = QMutex()` | guards `instanceList` (only in `__init__`) |
| `reap_instances()` (static) | removes finished threads from `instanceList` (iterates `reversed(list)` while removing - can skip an element, harmless; no crash) |
| `__init__(ca, page_num)` | stores `ca`, `page_num`, `abandoned = False`; locks, reaps, appends self, unlocks |
| `run()` | `image_data = ca.get_page(page_num)`; return if `abandoned`; if `image_data` truthy (and still not abandoned) emit `loadComplete(image_data)` |

Semantics to keep:
- **Cancellation is cooperative and late**: the page is always read completely; `abandoned = True` (set by the
  widget when the user switches comic/page) only suppresses the signal.
- An **empty result emits nothing** (page out of range, unreadable RAR with `rarc is None`, Unknown archive): the
  widget keeps showing its previous image / placeholder (B-33).
- `get_page` swallows read errors and returns the logo, but `get_page_name_list` -> archiver listing can still raise
  (e.g. `ValueError` from rarfile, SRC-11); such an exception ends the thread silently (Qt prints it) - no signal.
- The same `ComicArchive` instance is used concurrently by the GUI thread and loader threads without locking;
  `page_list`/`page_count` caches and RAR's cached `RarFile` are mutated unsynchronised (B-34, low practical impact
  in the desktop app, relevant for the multi-user port).

**Port (Blazor Server)**:
- Replace with an HTTP endpoint, e.g. `GET /api/comics/{comicId}/pages/{index}?w=<thumbWidth>` served by a scoped
  `PageImageService` (`Task<PageImageResult> GetPageAsync(comicId, index, int? maxWidth, CancellationToken ct)`):
  `<img src>` streaming keeps image bytes out of the SignalR circuit (no base64 through the hub).
- Cancellation via `HttpContext.RequestAborted` (browser cancels when the `<img>` src changes) - real cancellation
  instead of the `abandoned` flag.
- Return 404 for out-of-range index, 422/500 with a placeholder image + `X-Page-Error` header for unreadable pages
  (never silently the "nocover" logo as if it were the page; the UI shows a "page unreadable" marker, KI-REQ-11).
- Response headers: correct `Content-Type` from magic bytes (not extension), `ETag` = hash(archive path + length +
  mtime + index), `Cache-Control: private, max-age=...`; thumbnails generated with ImageSharp and cached on disk
  (bounded, KI-REQ-14).
- Archive access goes through `IArchiveReaderPool` (section 7.5) so concurrent requests for the same archive reuse one
  opened, thread-safe reader; `comicId` maps to a path inside the allowed roots (never accept raw paths, KI-REQ-07).

---

## 7. .NET design notes

### 7.1 Library mapping

| format | read | write | notes |
|---|---|---|---|
> **Superseded by `docs/plans/01-7zip-integration.md`:** no SharpCompress. RAR/CBR, 7z/CB7 and TAR/CBT go through the
> 7-Zip console tool (RAR read-only, 7z/TAR read+write); ZIP entries with methods `System.IO.Compression` cannot read are
> read through 7-Zip when available. The table below is kept for history.

| ZIP / CBZ | `System.IO.Compression.ZipArchive` (BCL) | BCL, full rewrite (7.2) | supports Stored, Deflate, Deflate64 (read). Not supported: LZMA (14), BZip2 (12), PPMd (98), Zstd (93), encryption -> fall back to SharpCompress for reading such entries, and on write re-encode them as Deflate (document). |
| RAR / CBR (RAR4 + RAR5) | SharpCompress (`RarArchive`) - managed, no unrar | **no** (read-only; conversion to CBZ, KI-REQ-10) | solid RAR: read sequentially with `IReader` for full scans, random access otherwise |
| 7z / CB7 | SharpCompress (`SevenZipArchive`) | **no** by default (conversion to CBZ; optional later: write via 7-Zip CLI or a maintained managed writer) | solid 7z: same note as RAR |
| TAR / CBT (new, read-only) | SharpCompress / `System.Formats.Tar` | no | upstream does not support it; cheap to add as read-only |
| Folder | `System.IO` | yes (atomic per file) | `IsHashable = false` |

Pin exact package versions (SharpCompress) and add fuzz tests with truncated/corrupt inputs (KI-REQ-03/-11, #818).
Every library exception while opening/listing/reading is wrapped into `ArchiveReadException(path, entry?, reason,
inner)`; listing failures are **not** turned into an empty list.

### 7.2 ZIP write strategy (atomic rewrite, KI-REQ-02, SRC-08)

`WriteFiles(changes)` (null value = delete), used for ComicInfo.xml save/remove and comment changes:

1. Acquire the per-path write lock (`ConcurrentDictionary<string, SemaphoreSlim>` keyed by the normalised full path,
   KI-REQ-12); re-check `IsWritable` + allowed roots (KI-REQ-07).
2. Create `"<dir>/.<name>.<guid>.tmp"` in the **same directory** (`FileMode.CreateNew`, `FileShare.None`).
3. Open the source read-only (`FileShare.Read`); open the temp file as `ZipArchive(ZipArchiveMode.Create)`.
4. For each source entry in original order (directory entries kept), skipping entries whose
   name matches a changed name **case-insensitively** (removes all duplicates and `comicinfo.xml` variants, fixing
   B-07/B-29/SRC-08): copy the entry **without recompression**. The BCL cannot copy raw compressed data, so either
   (a) decompress + recompress with the same level (simple, CPU cost; images are already compressed, use
   `CompressionLevel.NoCompression` for `.jpg/.png/.webp/.avif/.jxl` when they were Stored) or (b) use a raw-copy
   capable writer (SharpCompress `ZipWriter` does not raw-copy either; a small custom raw local-header + data copier
   is ~200 lines and preserves bytes exactly). Recommendation: (b) for performance on large archives, (a) as fallback.
   Preserve `LastWriteTime`, `ExternalAttributes`, entry comments where the API allows.
5. Append the new entries (`ComicInfo.xml`: Deflate, `LastWriteTime = now`), entry names with `/`, UTF-8 flag
   (BCL sets it automatically for non-ASCII names).
6. Set the archive comment: keep the **original raw comment bytes** unless the comment is being changed
   (`ZipArchive.Comment` is available since .NET 9; it decodes/encodes with the entry name encoding - pass
   `entryNameEncoding: UTF8` on write, and read raw bytes from the EOCD yourself to avoid mojibake, SRC-09).
7. Dispose the archive, `FileStream.Flush(flushToDisk: true)`.
8. **Verify**: reopen the temp file, entry count == expected, read the new ComicInfo.xml back and parse it.
9. `File.Replace(temp, original, backupFileName: null)` on Windows (atomic, keeps ACLs/attributes) or
   `File.Move(temp, original, overwrite: true)` (atomic `rename(2)` on POSIX). Optionally restore the original
   mtime (setting). Never delete the original before the replacement exists (B-23).
10. On any failure delete the temp file (`finally`) and leave the original untouched; surface the error with path
    and reason (KI-REQ-11).

Encrypted zips, multi-volume zips and zips with data prepended (SFX) are treated as read-only (writing would drop the
prefix); detect a non-zero offset of the first local header and report "read-only: self-extracting/prefixed zip".

### 7.3 Folder archive

- `GetFileNames`: `Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true,
  AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })`, relative names with `/`; report
  inaccessible sub-directories instead of skipping them silently.
- Every entry name is resolved with `Path.GetFullPath(Path.Combine(root, name))` and must stay under `root`
  (B-27, KI-REQ-07); reject absolute names, `..`, drive letters, ADS (`:`) and reserved device names on Windows.
- Writes: temp file in the same directory + `File.Move(overwrite: true)` (atomic per file).
- Comment file `ComicTaggerFolderComment.txt`: read as UTF-8 (BOM-aware) with fallback to `Encoding.Latin1`/cp1252
  when invalid UTF-8 (B-26); write UTF-8 without BOM.
- `IsHashable = false`: hashing skipped (B-12).

### 7.4 Format detection by magic bytes

`ArchiveDetector.Detect(path)` (pass 1 by extension, case-insensitive + enabled check; pass 2 content, section 4.2):

| format | signature | offset |
|---|---|---|
| ZIP | `50 4B 03 04` (local header), `50 4B 05 06` (empty archive EOCD), `50 4B 07 08` (spanned marker); fallback: EOCD `50 4B 05 06` within the last 65,557 bytes (SFX / prefixed zip, `is_zipfile` semantics) | 0 / tail |
| RAR 1.5-4.x | `52 61 72 21 1A 07 00` | 0 |
| RAR 5 | `52 61 72 21 1A 07 01 00` | 0 |
| RAR 1.4 (legacy) | `52 45 7E 5E` | 0 (accept as RAR; SharpCompress may not read it -> "unsupported RAR version") |
| 7z | `37 7A BC AF 27 1C` | 0 (then validate start-header CRC like `py7zr.is_7zfile`) |
| TAR (optional) | `75 73 74 61 72` ("ustar") | 257 |
| Folder | `Directory.Exists(path)` | - |

- Detection reads at most 8 bytes from the start + 64 KiB from the end; opens with `FileShare.ReadWrite`; never
  throws; I/O errors -> `DetectionResult.Unreadable(reason)` (distinct from `Unknown`, #701, KI-REQ-10).
- Expose `ExtensionMismatch` (e.g. `.cbr` containing ZIP) for the UI marker and the "fix extension" action (#820).
- RAR/7z files are reported `IsWritable = false` with reason "format is read-only; convert to CBZ to write tags".

### 7.5 Reader lifetime, caching and concurrency

- `IArchiveReader` instances are opened per operation (or pooled per path for page streaming, keyed by
  path + length + mtime, evicted after idle timeout) - SharpCompress archive objects are not thread-safe: serialise
  access per reader with a `SemaphoreSlim` or open one reader per request.
- Page list and `ArchiveInfo` (4.9) cached per archive version; invalidated on every write through the archive service
  and on `FileSystemWatcher` change notifications.
- For solid RAR/7z, full scans (page sizes, hashing of pages, export) use a forward-only `IReader` pass over all
  entries instead of N random-access reads (fixes the O(n^2) behaviour of 5.2/5.3.3).
- Large files: stream entries (`OpenRead`) instead of `byte[]` where possible; configurable max entry size for
  `ComicInfo.xml` (e.g. 16 MiB) to protect against zip bombs; enforce a total decompressed-size limit per export.

---

## Known bugs & fixes

IDs B-01..B-06, B-09, B-11, B-17, B-18 are not used in this file. Line numbers refer to `reference/comictagger`.

| ID | location (file:line) | defect | failing scenario | fix for the port | severity |
|---|---|---|---|---|---|
| B-07 | comicapi/tags/comicrack.py:90-94 | ComicInfo lookup is an exact, case-sensitive `"ComicInfo.xml" in get_filename_list()`; sub-directories ignored | archive containing `comicinfo.xml` is shown as untagged; saving adds a second `ComicInfo.xml` (SRC-08) | case-insensitive root lookup; on write replace all case variants | P2 |
| B-08 | comicapi/tags/comicrack.py:100 | `remove_tags` requires `has_tags`, which requires a parseable XML | an invalid/corrupt ComicInfo.xml can never be removed via "delete tags" | remove the entry whenever it exists, independent of parseability | P2 |
| B-10 | comicapi/comicarchive.py:148 | pass 1 ignores `archiver.enabled` | `.cb7` file without py7zr installed -> `NameError` from `py7zr.is_7zfile` in the constructor | check `IsEnabled` in pass 1; detection never throws | P2 |
| B-12 | comicapi/archivers/archiver.py (attr), comicarchive.py:376-389 | `hashable` never consulted | folder archive with hashing enabled -> exception logged on every write | skip hashing when `IsHashable == false` | P3 |
| B-13 | comicapi/utils.py:548-555 | `unique_file` check-then-use race; POSIX `rename` overwrites | two concurrent renames/exports to the same name -> one file silently overwritten | create target with `FileMode.CreateNew` / `File.Move(overwrite:false)` and retry with next suffix | P2 (multi-user) |
| B-14 | comicapi/comicarchive.py:191 | `rename` sets `archiver.path = Path(path)` (not absolute) while `self.path` is absolute | rename with a relative target, then the process CWD changes -> archiver reads/writes the wrong path | single immutable absolute path; re-create archiver after rename | P3 |
| B-15 | comicapi/comicarchive.py:170-178 | `load_cache` stores metadata without `apply_default_page_list` | callers using cached md get pages without filenames / missing cover flag | one read path that always applies the page list | P3 |
| B-16 | comicapi/comicarchive.py:274-284 | negative page index wraps around (Python indexing) | `get_page(-1)` or a `<Page Image="-1">` entry returns the last page; 4.9 stores its size for the wrong entry | reject `index < 0` | P3 |
| B-19 | comictaggerlib/cli.py:693 vs renamewindow.py:244 | CLI rename requires archiver writability, GUI rename does not | renaming a CBR without `rar` works in GUI, refused in CLI | rename only needs filesystem permissions (no archiver capability) | P3 |
| B-20 | comicapi/comicarchive.py:260-272, 392-410 | a page read failure substitutes the nocover logo, and `apply_archive_info_to_metadata` records the logo's byte size/width/height as that page's values | corrupt page in a CBZ; saving tags writes `ImageSize/ImageWidth/ImageHeight` of `nocover.png` into ComicInfo `<Page>` | page info returns "unreadable" and leaves values null; placeholder only in the UI | P2 |
| B-21 | comicapi/comicarchive.py:392-396 | out-of-range `archive_index` -> `get_page` returns `b""` -> `byte_size = 0` stored | ComicInfo from a different version of the archive with more `<Page>` entries -> `ImageSize="0"` written for non-existent pages | drop/report `<Page>` entries without a matching image | P3 |
| B-22 | comicapi/comicarchive.py:462-468; archivers/zip.py:128-147, sevenzip.py:475-490 | `copy_from_archive` writes the target directly; on error the partial file stays | export of a CBR with one unreadable page leaves a broken `.cbz` next to the original; GUI may then delete the original (#696) | write to temp file, verify, then move (7.2) | P1 |
| B-23 | archivers/zip.py:118-121, sevenzip.py:466-469, rar.py:264-265 | original archive is unlinked **before** the replacement is moved into place | crash, AV lock (#697), or cross-volume move failure (rar: system temp dir) after `unlink` -> the comic is lost | `File.Replace` / atomic `File.Move(overwrite:true)`; never delete first | P1 |
| B-24 | archivers/rar.py:287-305, 277-278 | rar probe result `_writeable` cached for the process; settings change not re-probed | user sets the correct rar path in settings -> CBRs stay read-only until restart (medium-high confidence) | n/a (no external rar); generally: re-probe tools when settings change | P3 |
| B-25 | archivers/rar.py:172 | `str(parent).lstrip("./")` strips all leading `.` and `/` characters | writing `.meta/info.xml` stores it as `meta/info.xml` | n/a for RAR (read-only); use proper path normalisation | P3 |
| B-26 | archivers/folder.py:182-186, 188-191 | comment read with locale encoding, written as UTF-8 | folder comment "Café" saved on Windows is read back as "CafÃ©" | read UTF-8 with fallback (7.3) | P3 |
| B-27 | archivers/folder.py:198-228 | no containment check for entry names | `read_file("../../secret")` / `copy_from_archive` from a zip with `../` names writes outside the folder (SRC-10) | resolve and verify under root (KI-REQ-07) | P1 (server) |
| B-28 | archivers/folder.py:247-254 | `copy_from_archive` ignores `write_file` result | disk full while copying into a folder -> reports success with files missing | propagate per-file errors | P2 |
| B-29 | archivers/zip.py:69-78 | only the last of duplicate entry names is removed before writing (medium confidence, zipremove internals) | zip with two `ComicInfo.xml` -> after save an old copy remains; readers may pick either | remove all case-insensitive matches in the rewrite | P2 |
| B-30 | archivers/sevenzip.py:460-473 | `NamedTemporaryFile(delete=False)` is not removed when the rebuild fails | failed 7z tag write leaves `tmpXXXX` files in the comic folder | `finally` delete temp file | P3 |
| B-31 | archivers/rar.py:215-217 | zero-size entries excluded from the listing | an empty `ComicInfo.xml` in a CBR is invisible; empty files lost on export | list all non-directory entries | P3 |
| B-32 | archivers/rar.py:121-140 | bare `raise OSError` after retries discards the real reason; `rarc is None` returns `b""` instead of raising | password-protected or CRC-damaged CBR: log shows only "Unexpected exception", UI shows blank page | `ArchiveReadException` with reason (KI-REQ-11) | P3 |
| B-33 | comictaggerlib/pageloader.py:61-69 | empty page data emits no signal | page out of range / unreadable RAR -> cover widget keeps showing the previous comic's image | endpoint returns explicit error/placeholder (section 6) | P3 |
| B-34 | comictaggerlib/pageloader.py:62; comicapi/comicarchive.py:334-344 | `ComicArchive` caches and RAR's cached `RarFile` used from several threads without locks | rapid page switching while saving -> inconsistent page list / rarfile state (low confidence of practical impact) | thread-safe services, per-path locks (KI-REQ-12) | P3 |

Related tracker IDs (not repeated here): SRC-08 (zip in-place write), SRC-09 (zip comment decoding), SRC-10 (zip-slip
in copy), SRC-11 (RAR open exceptions), SRC-12 (hash opens file r/w), SRC-13 (page re-read per write), SRC-19
(platform-dependent sort), #820 (export of ZIP-with-.cbr is a no-op), KI-REQ-02/-07/-10/-11/-12.
