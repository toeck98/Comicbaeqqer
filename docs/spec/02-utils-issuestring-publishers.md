# 02 — Utilities, IssueString, Publishers/Imprints (porting spec)

Area key: `utils`
Source files (reference: `reference/comictagger`):
- `comicapi/utils.py` (715 lines)
- `comicapi/issuestring.py` (130 lines)
- `comicapi/data/publishers.json` (144 lines) — copied verbatim into the port
- `comicapi/data/__init__.py` (5 lines)
- `comicapi/_url.py` (468 lines) — summarized only

Test vectors: `docs/spec/testdata/utils-*.json`

> Status: work in progress (written incrementally). Sections are appended as they are completed.

## 0. Overview and module map

`comicapi/utils.py` is a grab-bag of helpers used by every other layer (archive handling, tag
readers/writers, metadata talkers, the CLI and the GUI). `comicapi/issuestring.py` implements the
"issue number" parser/formatter. `comicapi/data/publishers.json` is the seed table for
publisher/imprint normalisation. `comicapi/_url.py` is a vendored copy of urllib3's URL parser.

Suggested .NET layout (one static class per concern, all in a core library):

| Python | Port (suggested) |
|---|---|
| `utils.xlate`, `xlate_int`, `xlate_float`, `split`, `split_urls`, `parse_date_str`, `combine_notes`, `parse_version` | `static class Xlate` / `static class TextUtil` |
| `norm_fold`, `sanitize_title`, `remove_articles`, `titles_match` | `static class TitleUtil` (+ `SequenceMatcher` class) |
| `os_sorted`, `get_page_name_list`, `KNOWN_IMAGE_EXTENSIONS` | `static class NaturalSort`, `static class PageList` |
| `get_recursive_filelist`, `unique_file`, `shorten_path`, `path_to_short_str` | `static class FileUtil` (must honour the configured path roots) |
| `add_to_path`, `remove_from_path`, `which` | **not ported** (server must not mutate process PATH; configure tool paths explicitly) |
| `countries`, `languages`, `get_language_from_iso`, `get_language_iso`, `get_country_from_iso` | `static class IsoCodes` backed by embedded iso-codes JSON |
| `ImprintDict`, `publishers`, `get_publisher`, `update_publishers`, `load_publishers` | `sealed class PublisherRegistry` (singleton service, thread-safe) |
| `Parser` (StrEnum) | `enum FilenameParserKind { Original, Complicated, ComicFn2Dict }` + case-insensitive parse |
| `StrEnum`, `DefaultDict` | C# enums with lower-case string mapping; `GetValueOrDefault` helpers |
| `file_digest` | `IncrementalHash` / `HashAlgorithm.ComputeHashAsync(Stream)` |
| `parse_filename` | `FilenameParsing.Parse(...)` dispatcher (parsers are specified in the filename-parser spec) |
| `Url`, `parse_url`, `LocationParseError` | `WebLink` record wrapping `System.Uri` + raw string (see section 5) |
| `IssueString` | `sealed class IssueString` (see section 3) |

Global, mutable, module-level state in the Python code (must become explicit services/singletons in
the port, initialised once and safe for concurrent requests in Blazor Server):

- `KNOWN_IMAGE_EXTENSIONS` (a mutable `set`, extended at runtime by `comicarchive.__import_pil__`).
- `publishers` (module-level `dict[str, ImprintDict]`, filled by `load_publishers()` and `update_publishers()`).
- `_languages`, `_countries` (lazily-filled caches).
- `icu_available` (whether PyICU is importable; changes sort order!).

---

## 1. `comicapi/utils.py` — function by function

### 1.1 Imports / platform shims (lines 16-146)

- Optional import of `icu` (PyICU) only to set `icu_available: bool`. It is used solely by `os_sorted`
  to pick the sort key. PyICU is a hard dependency on non-Windows platforms (`setup.cfg`:
  `pyicu;platform_system != 'Windows'`), so in practice: Windows -> `StrCmpLogicalW`, Linux/macOS ->
  ICU numeric collation, Linux without ICU -> natsort locale key + `_custom_key` hack.
- `file_digest(fileobj, digest, /, *, _bufsize=2**18)`: back-port of Python 3.11 `hashlib.file_digest`
  for Python < 3.11; on >= 3.11 the stdlib version is re-exported. Semantics: `digest` is either a
  hashlib algorithm name (`str`) or a constructor/callable returning a hash object. If `fileobj` has
  `getbuffer` (BytesIO) the whole buffer is hashed. Otherwise the object must be a readable binary
  stream with `readinto` (else `ValueError("'<repr>' is not a file-like object in binary reading mode.")`);
  it is read in 256 KiB (2**18) chunks until `readinto` returns 0. Returns the hash object (caller calls
  `.hexdigest()`).
  - Port: `static async Task<byte[]> FileDigestAsync(Stream s, HashAlgorithmName name, CancellationToken ct)`
    using `IncrementalHash.CreateHash(name)` and a pooled 256 KiB buffer, or simply
    `await SHA256.HashDataAsync(stream, ct)`. The only caller (`ComicArchive.apply_archive_info_to_metadata`,
    comicarchive.py:375-389) passes a `hashlib` constructor resolved from a user setting
    (`hash_archive`, any name in `hashlib.algorithms_available`, e.g. `"sha256"`, `"md5"`, `"shake_128"`);
    for SHAKE variants it computes `hexdigest(int(suffix)//8)`, i.e. 16 bytes for shake_128 and 32 bytes
    for shake_256 (`"128"` is used when the suffix after the last `_` is not numeric). .NET 8+ has
    `Shake128`/`Shake256` (check `IsSupported`) – otherwise reject these names in config. Supported set
    for the port: `md5, sha1, sha256, sha384, sha512, sha3_256, sha3_384, sha3_512, shake_128, shake_256`
    (`blake2b/blake2s/sm3/ripemd160` have no BCL implementation; reject or use a NuGet such as
    `Konscious.Security.Cryptography.Blake2` if required).
  - NOTE (cross-area bug U-17): the caller opens the archive with mode `"b+r"` (read **and write**) just
    to hash it (comicarchive.py:379). In the port open with `FileAccess.Read, FileShare.Read`.
- `StrEnum` (py<3.11 copy, or subclass of stdlib `enum.StrEnum`): members are strings; `auto()` values
  are the **lower-cased member name**; `str(member)` returns the value; `_missing_` makes lookup by value
  **case-insensitive** using `casefold()` (`Parser("ORIGINAL") is Parser.ORIGINAL`). Non-str lookups
  return `None` -> `ValueError` from the Enum machinery.
  - Port: C# enum + `static bool TryParseCaseInsensitive(string, out T)`; serialise with the lower-case
    name. (Used by `Parser`, `comictaggerlib.resulttypes.Action/MatchStatus/Status`,
    `quick_tag.HashType`, `merge.Mode`.)

### 1.2 `class DefaultDict(dict)` (lines 155-163)

`DefaultDict(*args, default=None, **kwargs)` is a `dict` whose `__missing__(key)` returns
`default(key)` if a `default` callable was given, otherwise **returns the key itself**. Missing keys are
**not inserted** (unlike `collections.defaultdict`).

Pitfall: `dict.copy()` on a `DefaultDict` returns a **plain `dict`** (no `__missing__`), see bug U-07.

Port: a tiny `DefaultingDictionary<TKey,TValue>` wrapper, or just use
`dict.TryGetValue(k, out var v) ? v : fallback(k)` at the call sites. Used by `_languages`,
`_countries`, `xlate_float` (as a translation table), `comicvine.total_requests_made` (default 0),
`quick_tag` (default empty set), `merge.py`.

### 1.3 `class Parser(StrEnum)` (lines 166-169)

Values: `ORIGINAL = "original"`, `COMPLICATED = "complicated"`, `COMICFN2DICT = "comicfn2dict"`.
Selects the filename parser in `parse_filename`. Persisted in settings as the lower-case string;
parse case-insensitively.

### 1.4 `_custom_key(tup)` and `os_sorted(lst)` (lines 172-194)

```python
def os_sorted(lst):
    key = _custom_key
    if icu_available or platform.system() == "Windows":
        key = natsort.os_sort_keygen()
    return sorted(sorted(lst), key=key)
```

1. `sorted(lst)` – first sort by Python's default string ordering (**Unicode code point order**,
   case-sensitive). This makes ties in step 2 deterministic.
2. Stable sort by an OS-dependent "natural" key:
   - **Windows**: `natsort.os_sort_keygen()` = the path is split into components with natsort's
     `path_splitter` (directory parts, then basename split into stem + extension suffixes) and every
     component is compared with `Shlwapi.StrCmpLogicalW` (Explorer order: case-insensitive, digit runs
     compared numerically, punctuation before digits before letters).
   - **ICU available (Linux/macOS default install)**: same component split; each component turned into
     an ICU collation sort key for the current locale with `NUMERIC_COLLATION=ON` (case is a tertiary
     difference: ICU puts lower case first, Windows treats case as equal).
   - **Neither** (Linux without PyICU): `_custom_key` = natsort's fallback key
     (`ns.LOCALE | ns.PATH | ns.IGNORECASE`) post-processed: every element of the key that is a sequence
     whose first item is `""` and whose second item is an `int` (natsort's representation of a component
     that *starts with a number*, e.g. `("", 0, ".jpg")`) is rewritten to `("a", *rest)`. Purpose: force
     number-leading components to sort after punctuation-leading ones under `LOCALE` (where
     punctuation may be ignored) so that the result matches the Windows/ICU order of the unit test.
   => The page order (and therefore ComicInfo `<Pages>` indices) can differ between OSes. See bug U-12.

**Port specification (single deterministic algorithm, OS-independent):**

```
Compare(x, y):
  cx = SplitComponents(x); cy = SplitComponents(y)
  for i in 0 .. min(len(cx), len(cy)) - 1:
      c = NaturalCompare(cx[i], cy[i]); if c != 0 return c
  c = len(cx).CompareTo(len(cy)); if c != 0 return c
  return OrdinalCodePointCompare(x, y)     // replaces the sorted(sorted()) pre-sort tie-breaker

SplitComponents(s):
  parts = s.Split('/', '\\') with empty parts removed
  last  = parts[^1]
  ext   = last.LastIndexOf('.') > 0 ? last[last.LastIndexOf('.')..] : ""   // ".ignored" has no ext
  return parts[..^1] + [ext == "" ? last : last[..^ext.Length]] + (ext != "" ? [ext] : [])

NaturalCompare(a, b):              // chunked, case-insensitive
  tokenise each string into tokens: a maximal run of ASCII digits [0-9]+  OR  a single other char
  walk both token lists in parallel:
    both digit runs: compare numeric value (strip leading zeros, compare length, then ordinal);
                     equal value -> continue
    otherwise compare by class rank first, then by folded char (ordinal of ToUpperInvariant):
        rank: 0 = everything that is not a letter or digit (punctuation, symbols, whitespace)
              1 = digit (a digit run)
              2 = letter (char.IsLetter) / anything else
  all tokens equal: the string with fewer tokens sorts first
```

The expected order from `tests/utils_test.py::test_os_sorted` (testdata `utils-os-sorted.json`) must
hold. Expose the comparer as `IComparer<string>` (`NaturalPathComparer.Instance`) and sort with
`OrderBy(x => x, NaturalPathComparer.Instance)` (stable) – `List<T>.Sort` is unstable, but because the
comparer ends with an ordinal tie-breaker it is total and either works.

Callers: `get_page_name_list` (archive page order), `commandline.validate_commandline_settings`
(sorting the CLI file list after recursive expansion).

### 1.5 `KNOWN_IMAGE_EXTENSIONS` (line 197)

`{".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif"}` – a **mutable** global set. When an archive first
needs its page list, `ComicArchive.__import_pil__()` does
`KNOWN_IMAGE_EXTENSIONS.update(ext for ext, fmt in Image.EXTENSION.items() if fmt in Image.OPEN)`,
i.e. every extension Pillow (plus installed plugins such as pillow-avif/pillow-jxl) can open
(`.bmp .dib .tif .tiff .jfif .jpe .apng .jp2 .j2k .jpx .pcx .tga .psd .ico .icns .ppm .pgm .pbm .xbm
.xpm .dds .eps .ps .im .msp .sgi .ras .qoi .jxl .mpg .mpeg` ...). The page list therefore depends on
the installed Pillow version/plugins (bug U-13).

Port: a fixed, documented, configurable set. Recommended default:
`.jpg .jpeg .jpe .jfif .png .apng .gif .webp .avif .bmp .tif .tiff .jxl`. Only extensions the server's
image pipeline can decode should be shown as thumbnails (SixLabors.ImageSharp decodes
jpg/png/gif/webp/bmp/tiff/tga/pbm/qoi; avif/jxl need e.g. Magick.NET or NetVips), but **page
counting must not depend on decoder availability**. Keep the six base extensions as the minimum.
Compare extensions with `StringComparison.OrdinalIgnoreCase` (Python uses `casefold()`).

### 1.6 `parse_filename(filename, parser=Parser.ORIGINAL, remove_c2c=False, remove_fcbd=False, remove_publisher=False, split_words=False, allow_issue_start_with_letter=False, protofolius_issue_number_scheme=False) -> FilenameInfo` (lines 200-286)

Dispatcher over the three filename parsers (the parsers themselves are specified in the
filename-parser spec). Steps:

1. Build an "empty" `FilenameInfo` (TypedDict) with **all** keys:
   `alternate="", annual=False, archive="", c2c=False, fcbd=False, format="", issue="", issue_count="",
   publisher="", remainder="", series="", title="", volume="", volume_count="", year=""`.
2. If `filename` is falsy (`""`/None) return it unchanged.
3. If `split_words`: `filename, ext = os.path.splitext(filename)`;
   `filename = " ".join(wordninja.split(filename)) + ext`. (wordninja: see bug U-15 – it drops every
   character outside `[a-zA-Z0-9']`.)
4. `COMPLICATED`: `lex = filenamelexer.Lex(filename, allow_issue_start_with_letter)`;
   `p = filenameparser.Parse(lex.items, remove_c2c=..., remove_fcbd=..., remove_publisher=...,
   protofolius_issue_number_scheme=...)`; if `p.error` log at INFO
   `"Issue parsing filename: '%s': %s "`; result = `p.filename_info`.
5. `COMICFN2DICT`: `fn2d = comicfn2dict(filename)` and map keys
   (`archive<-ext`, `issue<-issue`, `issue_count<-issue_count`, `publisher<-publisher`,
   `remainder<-scan_info`, `series<-series`, `title<-title`, `volume<-volume`,
   `volume_count<-volume_count`, `year<-year`, `format<-original_format`; every lookup defaults to `""`;
   `alternate=""`, `annual=False`, `c2c=False`, `fcbd=False`). comicfn2dict is a third-party Python
   library with no .NET equivalent – the port must re-implement it or drop this option (open question).
6. else (`ORIGINAL`): `fnp = FileNameParser(); fnp.parse_filename(filename)` and map
   `issue, issue_count, remainder, series, volume, year` from the parser, everything else empty.
   NOTE: `remove_*`, `allow_issue_start_with_letter`, `protofolius_issue_number_scheme` are ignored by
   the ORIGINAL and COMICFN2DICT parsers.

Callers: `ComicArchive.metadata_from_filename` (passes `self.path.name`, i.e. basename incl.
extension) and the settings-window preview. `metadata_from_filename` then applies `xlate`/`xlate_int` to
the string fields.

### 1.7 `norm_fold(string) -> str` (lines 289-291)

`unicodedata.normalize("NFKD", string).casefold()`.

Port: `UnicodeFold.NormFold(s) => CaseFold(s.Normalize(NormalizationForm.FormKD))`. **.NET has no
`casefold`**. `ToLowerInvariant()` differs from Python's full case folding for e.g. `ß -> ss`,
`ẞ -> ss`, `ς -> σ`, `ŉ -> ʼn`, Greek iota-subscript forms, Cherokee lower-case letters (fold to upper),
`İ -> i̇`. Implement `CaseFold` from Unicode `CaseFolding.txt` (status C + F) as a generated static
table, or approximate as `ToLowerInvariant()` followed by the F (full) mappings. Note .NET string
normalisation uses ICU on Linux and NLS on Windows – both implement the same Unicode NFKD, but Unicode
versions may differ slightly from Python's `unicodedata` version (Python 3.13: Unicode 15.1).
Test vectors in `utils-casefold.json`.
Callers: `genericmetadata.add_credit` / credit de-duplication (`norm_fold(person)`, `norm_fold(role)`),
`merge.py` list merging (`norm_fold(str(item))` as dictionary key).

### 1.8 `combine_notes(existing_notes, new_notes, split) -> str` (lines 294-299)

```python
split_notes, split_str, untouched_notes = (existing_notes or "").rpartition(split)
if split_notes or split_str:                       # separator found
    return (split_notes + (new_notes or "")).strip()
else:                                              # separator not found
    return (untouched_notes + "\n" + (new_notes or "")).strip()
```

- `rpartition` finds the **last** occurrence of `split` (ordinal, case-sensitive). If found, everything
  from that occurrence to the end is **replaced** by `new_notes` (text after the marker is discarded,
  see bug U-16). If not found, `new_notes` is appended on a new line.
- `.strip()` strips whitespace on both ends (.NET `Trim()` is equivalent for practical input).
- `split == ""` raises `ValueError("empty separator")` – guard in the port (treat as "not found").
- Only caller: `comictaggerlib/md.py` with `split = "Tagged with ComicTagger"` and `new_notes` like
  `"Tagged with ComicTagger 1.3.2a5 using info from Comic Vine on 2022-04-16 15:52:26. [Issue ID 140529]"`.
- C#: `int idx = existing.LastIndexOf(split, StringComparison.Ordinal)`; found -> `(existing[..idx] + newNotes).Trim()`,
  else `(existing + "\n" + newNotes).Trim()`.
- Test vectors: `utils-combine-notes.json`.

### 1.9 `parse_date_str(date_str) -> (day, month, year)` (lines 302-313)

Returns a tuple **(day, month, year)** (note the order!) of `int | None`.
If `date_str` is falsy -> `(None, None, None)`. Else `parts = date_str.split("-")`;
`year = xlate_int(parts[0])`; if `len(parts) > 1`: `month = xlate_int(parts[1])`; if `len(parts) > 2`:
`day = xlate_int(parts[2])`. Extra parts ignored. Because `xlate_int` strips every non-digit/non-dot
character, a time component corrupts the day (`"1998-07-01 00:00:00"` -> day `1000000`, bug U-05).
No range validation (month 13, day 0 accepted).
Caller: ComicVine talker, `cover_date` (`"YYYY-MM-DD"`).
Port: parse with the regex `^\s*(\d{1,4})(?:-(\d{1,2})(?:-(\d{1,2}))?)?` first (groups -> year, month,
day); fall back to the xlate_int behaviour only if that fails. Test vectors: `utils-parse-date-str.json`.

### 1.10 `shorten_path(path, path2=None) -> (relative_to, shortened)` (lines 316-335)

CLI display helper. Steps:
1. `path2 = path2.absolute()` if given; `path = path.absolute()` (no symlink resolution).
2. defaults: `shortened = path`, `relative = Path(path.anchor)` (drive/root).
3. if `path` is under the home directory: `relative = home`, `shortened = path.relative_to(home)`.
4. if `path` is under the CWD (checked after home, so CWD wins when CWD is inside home):
   `relative = cwd`, `shortened = path.relative_to(cwd)`.
5. if `path2` and `shortened.is_relative_to(path2.parent)`: `relative = path2`,
   `shortened = shortened.relative_to(path2)` (bug U-09: checks `path2.parent` but relativises to
   `path2` -> `ValueError`; and after steps 3/4 `shortened` is relative so the check is always False).

### 1.11 `path_to_short_str(original_path, renamed_path=None) -> str` (lines 338-355)

1. `rel, short = shorten_path(original_path)`; `path_str = str(short)`; if `rel` is the CWD
   (`samefile`) -> `"./" + short`; elif `rel` is home -> `"~/" + short`.
2. If `renamed_path`: `rel, path = shorten_path(renamed_path, original_path.parent)`;
   `rename_str = " -> " + str(path)`; if `rel` is CWD -> `" -> ./" + _original_path` (**bug U-08: uses
   the original path instead of the renamed path**), elif home -> `" -> ~/" + _original_path` (same bug).
   Append to `path_str`.
Callers: CLI progress output, rename window, `Result.__str__`.
Port: in the web app paths are always shown **relative to the configured library root** they belong to
(`"{rootName}:/{relative}"`); never reveal absolute server paths to the browser unless the admin allows
it. Implement `PathDisplay.ToDisplay(string fullPath)` and `ToDisplay(original, renamed)` producing
`"<orig> -> <renamed>"` with the *renamed* path.

### 1.12 `get_page_name_list(files) -> list[str]` (lines 358-367)

```python
files = os_sorted(files)
page_list = [name for name in files
             if os.path.splitext(name)[1].casefold() in KNOWN_IMAGE_EXTENSIONS
             and os.path.basename(name)[0] != "."]
```
- Sort FIRST (whole archive listing incl. directories and non-images), then filter. Filtering does not
  change relative order, so sort-after-filter is equivalent in the port.
- Extension test: `os.path.splitext` -> text from the last dot of the basename; leading dots of the
  basename do not count (`".jpg"` has no extension). Case-insensitive.
- Hidden files (basename starting with `.`, e.g. macOS `__MACOSX/._001.jpg`) excluded. The `[0]` index
  is safe only because the extension test runs first (`"dir/"` has an empty extension).
- `os.path` semantics are OS-dependent: on POSIX a backslash is a normal character, so the archive
  entry `"dir\\.hidden.jpg"` is *not* treated as hidden on Linux but is on Windows. Port: treat both
  `/` and `\` as separators.
- `__MACOSX/` resource-fork folders are otherwise not filtered (an entry `__MACOSX/page.jpg` without a
  dot prefix would count as a page). Recommended port improvement: also skip entries under `__MACOSX/`.
- Output indices are what ComicInfo `<Page Image="n">` refers to.
- Port: `PageList.FromEntries(IEnumerable<string> entryNames, ISet<string> imageExtensions)`.
- Test vectors: `utils-page-name-list.json`.

### 1.13 `get_recursive_filelist(pathlist) -> list[str]` (lines 370-382)

For each `p`: if directory -> `os.walk(p)` (top-down, **does not follow directory symlinks**, errors
silently ignored) and append `os.path.join(root, f)` for every file (any extension, incl. hidden files);
elif `os.path.exists(p)` -> append `p` as given (not absolutised); non-existent paths are silently
dropped. Order = walk order (unsorted, filesystem-dependent). Duplicates possible (a file given both
directly and via its directory) – the CLI wraps the result in `set()` and then `os_sorted`; the GUI
(`fileselectionlist.py:195`) does not.
Port: `FileUtil.EnumerateFilesRecursive(IEnumerable<string> paths, PathPolicy policy)` using
`Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true,
IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false })`, skipping
reparse-point directories (to mirror "don't follow dir symlinks");
**every result must be validated against the allowed roots after resolving symlinks/junctions**
(`FileSystemInfo.ResolveLinkTarget(true)` / `Path.GetFullPath`) so that a symlink inside a library
cannot expose files outside it. Deduplicate (case-insensitively on Windows) and sort with
`NaturalPathComparer`. Glob characters in names (`[e-b]`) must be treated literally (the test creates
such a directory). Test: `tests/utils_test.py::test_recursive_list_with_file` (see
`utils-recursive-filelist.json` for the fixture tree and expected set).

### 1.14 `add_to_path(dirname)` / `remove_from_path(dirname)` (lines 385-400)

`add_to_path`: if `dirname` truthy: absolutise; split `$PATH` with `utils.split(PATH, os.pathsep)`
(so empty entries are dropped and entries are stripped), `normpath` each; if not already present
(**case-sensitive** comparison even on Windows) insert at front and write back `os.environ["PATH"]`.
`remove_from_path`: rebuild PATH without entries equal to `abspath(dirname)` (after normpath).
Used to find `rar` (WinRAR dirs, `/opt/homebrew/bin`, the settings-window rar path).
Raises `KeyError` if `PATH` is unset. Test: `test_add_to_path` (adding `/bin` prepends it; adding
`/usr/bin` and `/usr/bin/` again is a no-op).
**Port: do not port.** A web server must not mutate its own environment per request. Make the
`rar`/`unrar` executable path an explicit configuration value (e.g. `Tools:RarPath`), validated at
startup. `which` (re-export of `shutil.which`) -> small helper that searches `PATH` (+ `PATHEXT` on
Windows) once at startup.

### 1.15 `xlate_float(data) -> float | None` (lines 410-427)

Exact algorithm:
1. If `data` is `str`: `data = data.strip()`.
2. If `data is None or data == ""` -> `None`.
3. If `data` is `int` or `float` (**`bool` is an `int` in Python: `True -> 1.0`**) -> `i = data`.
4. Else `i = str(data)` filtered so that **only the ASCII characters `0123456789.` survive**
   (every other character, including `-`, `+`, `,`, `e`, spaces, letters, non-ASCII digits, is
   deleted). Implemented with `str.translate` and a `DefaultDict` mapping those 11 code points to
   themselves and everything else to `None` (= delete).
5. If `i == ""` -> `None`.
6. `float(i)`; on `ValueError` (e.g. `"9.."`, `"1.2.3"`, `"."`) -> `None`.

Consequences (all verified against the reference implementation, see `utils-xlate-float.json`):
`" 9 . 3 l" -> 9.3`, `"9." -> 9.0`, `".5" -> 0.5`, `"-1" -> 1.0` (sign lost), `"1,5" -> 15.0`
(decimal comma -> wrong value), `"1e3" -> 13.0`, `"½" -> None`, `"٣" -> None`.

Port (faithful core; for the fixes see bugs U-01/U-02):
```csharp
public static double? XlateFloat(object? data)
{
    switch (data)
    {
        case null: return null;
        case bool b: return b ? 1 : 0;
        case int or long or short or byte or double or float or decimal:
            return Convert.ToDouble(data, CultureInfo.InvariantCulture);
    }
    var s = Convert.ToString(data, CultureInfo.InvariantCulture)!.Trim();
    if (s.Length == 0) return null;
    var sb = new StringBuilder(s.Length);
    foreach (var c in s) if (c is >= '0' and <= '9' or '.') sb.Append(c);
    if (sb.Length == 0) return null;
    return double.TryParse(sb.ToString(), NumberStyles.AllowDecimalPoint,
                           CultureInfo.InvariantCulture, out var d) ? d : null;
}
```
**Always use `CultureInfo.InvariantCulture`** (the server may run with `de-DE` where `"9.3"` would
parse as 93). `double.TryParse("9.", AllowDecimalPoint, Invariant)` returns 9 and `".5"` returns 0.5,
`"9.."` fails – matching Python.

### 1.16 `xlate_int(data) -> int | None` (lines 403-407)

`f = xlate_float(data)`; `None -> None`; else `int(f)` (**truncation toward zero**, not rounding:
`"9.9" -> 9`). Python ints are unbounded: `"99999999999999999999" -> 100000000000000000000`;
`float('nan')` input raises `ValueError`, `inf` raises `OverflowError`.
Port:
```csharp
public static int? XlateInt(object? data)
{
    var f = XlateFloat(data);
    if (f is null || double.IsNaN(f.Value) || double.IsInfinity(f.Value)) return null;
    var t = Math.Truncate(f.Value);
    if (t > int.MaxValue || t < int.MinValue) return null;   // C# casts of out-of-range doubles are unspecified
    return (int)t;
}
```
Most-used helper (28 call sites): ComicInfo/CoMet/CBL readers for Year/Month/Day/Count/Volume/PageCount,
talkers, filename metadata. Test vectors: `utils-xlate-int.json`.

### 1.17 `xlate(data) -> str | None` (lines 430-434)

`None` or a `str` that is empty after `strip()` -> `None`; otherwise `str(data).strip()`.
Non-strings are stringified: `9 -> "9"`, `0 -> "0"`, `False -> "False"`, `[] -> "[]"`,
`9.0 -> "9.0"`. Port: `string? Xlate(object? data)` using `Convert.ToString(data, CultureInfo.InvariantCulture)`;
bool must map to `"True"/"False"` (same as .NET `bool.ToString()`). Note .NET `double.ToString()`
differs from Python `str(float)` (`9.0 -> "9"` in .NET vs `"9.0"` in Python) – use a Python-compatible
float formatter if a float can reach `xlate` (it cannot in the current call sites).
Test vectors: `utils-xlate.json`.

### 1.18 `split(s, c) -> list[str]` (lines 437-441)

`s = xlate(s)`; if truthy: `[x.strip() for x in s.strip().split(c) if x.strip()]`, else `[]`.
- `c` is a literal separator string (not a regex), may be multi-character (`split_urls` uses `" http"`).
- Empty items and whitespace-only items are dropped; items are stripped.
- `c == ""` raises `ValueError` (never happens).
Port: `s.Split(c, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)` is
equivalent (`TrimEntries` uses `char.IsWhiteSpace`, the same set as Python's `str.strip()` except for
`\x1c-\x1f`, which Python treats as whitespace). Test vectors: `utils-split.json`.
Callers: all list-valued tag fields (`Genre`, `Characters`, `Teams`, `Locations`, `StoryArc`,
`SeriesGroup`, credit roles ... split on `","`), PATH handling.

### 1.19 `split_urls(s) -> list[Url]` (lines 444-459)

```python
if s is None: return []
if s.count("http") > 1 and s.count(" http") >= 1:
    url_strings = split(s, " http")
    return [parse_url(u if u.startswith("http") else "http" + u) for u in url_strings]
else:
    return [parse_url(s)]
```
- Counts are **substring counts** (case-sensitive). `"HTTP://A HTTP://B"` is not split.
- Splits only on a literal space followed by `http`; newline/tab/comma separated lists are **not** split
  and produce garbage URLs (bug U-04): `"http://a.com\nhttp://b.com"` -> host `"a.com\nhttp"`,
  path `"//b.com"`.
- Each piece that does not start with `http` gets `http` prepended (restoring the prefix consumed by the
  separator). The first piece normally already starts with `http`; if there is leading text
  (`"x http://a.com/http"`) it becomes `"httpx"` (garbage host).
- `parse_url` can raise `LocationParseError` (invalid port, invalid IDNA host, ...). There is **no
  try/except** – the exception propagates to `ComicRack._convert_xml_to_metadata` and from there to
  `read_tags`, which swallows all exceptions and returns an **empty** `GenericMetadata` -> one bad URL
  hides all ComicInfo metadata (bug U-03).
- `s == ""` returns `[Url()]` (an all-`None` Url) – only reachable when called directly; the ComicInfo
  reader passes `xlate(...)` which maps `""` to `None`.
- Writer side (comicrack.py:242): `" ".join(u.url for u in md.web_links)`.
Port: `IReadOnlyList<WebLink> SplitUrls(string? s)` – split on any whitespace run that is followed by
`http` (`Regex.Split(s, @"\s+(?=https?://)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)`),
optionally also commas, trim, skip empties, and for each piece call `WebLink.TryParse`; never throw;
keep unparseable text as a raw `WebLink` (or drop with a logged warning) but never lose the rest of the
metadata. Test vectors: `utils-split-urls.json`.

### 1.20 `remove_articles(text) -> str` (lines 462-497)

1. `text = text.casefold()`.
2. Article/stop-word list (verbatim, note `"the"` appears twice – harmless):
   ```
   "&", "a", "am", "an", "and", "as", "at", "be", "but", "by", "for", "if", "is", "issue", "it",
   "it's", "its", "itself", "of", "or", "so", "the", "the", "with"
   ```
3. `for word in text.split()` (split on runs of Unicode whitespace, leading/trailing ignored): keep
   words **not** in the list (exact whole-word match after casefold), joined with a single space.
4. Result is `new_text[:-1]` (drops the trailing space; `""` stays `""`).
Effects: all whitespace runs collapse to one space; a title consisting only of stop words becomes `""`
(`"The It" -> ""`). Words are only removed when they are whole space-separated tokens, so
`"spider-man-and"` is untouched.
Port: `string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => !Articles.Contains(w)))`
with `Articles` a `HashSet<string>(StringComparer.Ordinal)` and `text` already case-folded.
Only caller: `sanitize_title` (non-basic mode). Inside `sanitize_title` the entries `"&"`, `"it's"` can
never match (`&` is turned into `-`, `'` is deleted before this runs).

### 1.21 `sanitize_title(text, basic=False) -> str` (lines 500-518)

```python
text = unicodedata.normalize("NFKD", text).casefold()
text = text.replace("'", "")
text = text.replace('"', "")
if not basic:
    text = "".join(c if unicodedata.category(c)[0] not in "P" else "-"
                   for c in text if unicodedata.category(c)[0] in "LZNP")
    text = remove_articles(text).strip()
return text
```
Step by step:
1. NFKD normalisation (compatibility decomposition: `é -> e + U+0301`, full-width `Ｂ -> B`,
   `™ -> TM`, `½ -> 1⁄2` with U+2044 FRACTION SLASH, ligatures split) then full Unicode **casefold**.
2. Remove ASCII apostrophe `'` (U+0027) and ASCII double quote `"` (U+0022) only. Typographic quotes
   (`’ ‘ “ ”`) are **not** removed (bug U-10).
3. Basic mode stops here (still NFKD-decomposed and case-folded; combining marks remain).
4. Full mode: keep only characters whose Unicode general category starts with `L` (letters), `Z`
   (separators: Zs/Zl/Zp – note **tab/newline are `Cc`, not `Z`, and are deleted**, merging words, bug
   U-11), `N` (numbers: Nd/Nl/No – so `½`'s digits and `Ⅻ` stay) or `P` (punctuation: Pc/Pd/Ps/Pe/Pi/Pf/Po).
   Everything else is dropped: combining marks `M*` (this is what strips accents after NFKD, but it also
   removes Indic vowel signs and Japanese dakuten: `ガンダム -> カンタム`), symbols `S*`
   (`+ $ ⁄ © ~ ^ | < > = ` and emoji), controls `C*`.
   Every kept punctuation character is replaced by `-` (`:`, `.`, `/`, `&`, `!`, `?`, `(`, `)`, `-`, `_`,
   `’`, `“`, ...).
5. `remove_articles` (collapses whitespace, removes stop words) and `strip()`.

Examples (from tests and verified against the reference; full list in `utils-sanitize-title.json`):

| input | full | basic |
|---|---|---|
| `""` | `""` | `""` |
| `鋼の錬金術師` | `鋼の錬金術師` | same |
| `Conan el Bárbaro` | `conan el barbaro` | `conan el bárbaro` (NFKD!) |
| `The Batman's Grave` | `batmans grave` | `the batmans grave` |
| `A+X` | `ax` | `a+x` |
| `ms. marvel` | `ms- marvel` | `ms. marvel` |
| `spider-man/deadpool` | `spider-man-deadpool` | `spider-man/deadpool` |
| `X-Men: FF` | `x-men- ff` | `x-men: ff` |
| `Batman™ ½ & Robin` | `batmantm 12 - robin` | ... |
| `It` | `""` (only a stop word) | `it` |

Unicode category in .NET: `CharUnicodeInfo.GetUnicodeCategory(int codePoint)` (use the **code point**
overload and iterate with `Rune`/`EnumerateRunes()` so astral characters – e.g. CJK Ext-B, emoji – are
classified as one character, like Python). Map `UnicodeCategory` enum values to the first letter of the
two-letter Unicode abbreviation:

| first letter | .NET `UnicodeCategory` members |
|---|---|
| L | UppercaseLetter, LowercaseLetter, TitlecaseLetter, ModifierLetter, OtherLetter |
| M | NonSpacingMark, SpacingCombiningMark, EnclosingMark |
| N | DecimalDigitNumber, LetterNumber, OtherNumber |
| Z | SpaceSeparator, LineSeparator, ParagraphSeparator |
| C | Control, Format, Surrogate, PrivateUse, OtherNotAssigned |
| P | ConnectorPunctuation, DashPunctuation, OpenPunctuation, ClosePunctuation, InitialQuotePunctuation, FinalQuotePunctuation, OtherPunctuation |
| S | MathSymbol, CurrencySymbol, ModifierSymbol, OtherSymbol |

Pitfall: .NET's Unicode tables version may differ from Python's (Python 3.13 = Unicode 15.1, .NET 8/9/10 =
Unicode 15.x); differences only affect newly assigned characters.

Callers: ComicVine search (`sanitize_title(series_name, basic=literal)` is the **query string sent to
ComicVine**), `titles_match`, series-selection window ranking (full and basic), issue identifier
(`sanitize_title(md.title or "", basic=True).split()` and the format comparison).

### 1.22 `titles_match(search_title, record_title, threshold=90) -> bool` (lines 521-545)

1. `thresh = threshold / 100` (true division -> float; C#: `threshold / 100.0` – **not** integer division).
2. `a = sanitize_title(search_title)`, `b = sanitize_title(record_title)` (full mode).
3. `s = difflib.SequenceMatcher(None, a, b)` (isjunk=None, **autojunk=True**).
4. If `s.real_quick_ratio() < thresh` -> log + `False`; if `s.quick_ratio() < thresh` -> `False`;
   if `s.ratio() < thresh` -> `False`; else `True`. The two quick ratios are upper bounds of `ratio()`,
   so the result equals `s.ratio() >= thresh`; they are only an optimisation (port may keep them).
5. Debug log format (verbatim): `"search title: %s ; record title: %s ; ratio: %d ; match threshold: %d"`
   (ratio*100 truncated by `%d`).
Two empty strings -> ratio 1.0 -> `True` (so e.g. `titles_match("It", "The")` is `True`, bug U-14).
Callers: ComicVine series search filtering (threshold = setting `series_match_search_thresh`, default
90), issue identifier (`series_match_thresh`), quick tag (`threshold=70`).
Test vectors: `utils-titles-match.json`.

#### 1.22.1 `SequenceMatcher` algorithm needed for the port (difflib, Python 3.13)

Elements are **Unicode code points** (convert `string` to `int[]` via `EnumerateRunes()` – UTF-16
`char` would give different results for astral characters).

Construction with `a`, `b` (`isjunk = None`, `autojunk = true`) – "chain b":
```
b2j = Dictionary<int, List<int>>   // element -> ascending list of indices in b
for i, elt in b: b2j[elt].Add(i)
bjunk = {}                          // empty, isjunk is None
bpopular = {}
n = len(b)
if autojunk and n >= 200:
    ntest = n / 100 + 1             // integer (floor) division
    for each (elt, idxs) in b2j: if idxs.Count > ntest: bpopular.Add(elt)
    remove every popular elt from b2j
```
`find_longest_match(alo, ahi, blo, bhi)`:
```
besti, bestj, bestsize = alo, blo, 0
j2len = {}                                   // j -> length of match ending at (i-1, j)
for i in alo .. ahi-1:
    newj2len = {}
    for j in b2j.get(a[i], empty):           // ascending
        if j < blo: continue
        if j >= bhi: break
        k = newj2len[j] = j2len.get(j-1, 0) + 1
        if k > bestsize: besti, bestj, bestsize = i-k+1, j-k+1, k    // strict '>' -> earliest wins
    j2len = newj2len
// extend over non-junk equal elements (popular elements are NOT junk, so they are extended over here)
while besti > alo and bestj > blo and b[bestj-1] not in bjunk and a[besti-1] == b[bestj-1]:
    besti--, bestj--, bestsize++
while besti+bestsize < ahi and bestj+bestsize < bhi and b[bestj+bestsize] not in bjunk
      and a[besti+bestsize] == b[bestj+bestsize]:
    bestsize++
(the two analogous loops for junk elements are no-ops because bjunk is empty)
return (besti, bestj, bestsize)
```
`get_matching_blocks()`:
```
la, lb = len(a), len(b)
queue = [(0, la, 0, lb)]      // used as a STACK (pop from end)
blocks = []
while queue not empty:
    (alo, ahi, blo, bhi) = queue.pop()
    (i, j, k) = find_longest_match(alo, ahi, blo, bhi)
    if k > 0:
        blocks.add((i, j, k))
        if alo < i and blo < j: queue.push((alo, i, blo, j))
        if i+k < ahi and j+k < bhi: queue.push((i+k, ahi, j+k, bhi))
sort blocks lexicographically by (i, j, k)
collapse adjacent blocks: (i1,j1,k1),(i2,j2,k2) with i1+k1==i2 and j1+k1==j2 -> (i1,j1,k1+k2)
append sentinel (la, lb, 0)
```
`ratio() = matches == sum(k) ; length = la + lb ; length == 0 ? 1.0 : 2.0 * matches / length`.
`quick_ratio()`: multiset intersection size of a and b (count of each element in b, then for each
element of a decrement if available) -> same formula. `real_quick_ratio() = 2.0 * min(la, lb) / (la + lb)`
(1.0 when both empty).
A shared C# `SequenceMatcher` implementation is also needed by the series-selection ranking
(see `gui-dialogs-sequencematcher-ratio.json` for additional vectors produced by the GUI area).

### 1.23 `unique_file(file_name: Path) -> Path` (lines 548-555)

```
name = file_name.stem; counter = 1
loop: if not file_name.exists(): return file_name
      file_name = file_name.with_stem(f"{name} ({counter})"); counter += 1
```
- `stem`/`with_stem` operate on the **last** suffix only: `"x.tar.gz" -> "x.tar (1).gz"`,
  `"test.cbz" -> "test (1).cbz"`, then `"test (2).cbz"` (always derived from the original stem, never
  `"test (1) (2)"`).
- `exists()` is true for files **and directories** (the test makes `test.cbz` a directory).
  `exists()` is false for a dangling symlink -> it would be "reused".
- Check-then-use race (TOCTOU): the caller renames/writes afterwards; two concurrent operations can
  pick the same name and the second `rename` silently overwrites on POSIX (bug U-18).
Callers: CLI rename and export (`cli.py:617`, `cli.py:643`), rename window, export-to-zip in the GUI.
Port: `FileUtil.ReserveUniquePath(string desired)` that loops the same naming scheme but *atomically*
claims the name: for moves use `File.Move(src, candidate, overwrite: false)` and catch `IOException`
(target exists) to try the next counter; for new files use `new FileStream(candidate, FileMode.CreateNew)`.
Must also check the candidate stays inside the allowed root. Test: `test_unique_file`.

### 1.24 `parse_version(s) -> (int, int, int)` (lines 558-563)

`str_parts = s.split(".")[:3]`; each part -> `int(x)` if `x.isdigit()` else `0`; pad with `0` to three
elements. `"1.3.2a5" -> (1, 3, 0)` (pre-release suffix zeroes the whole component), `"" -> (0, 0, 0)`,
`"10.20.30.40" -> (10, 20, 30)`. `str.isdigit()` is true for superscripts, `int("²")` then raises
`ValueError` (`"1.²"` crashes). Not called anywhere in the current code base (exported only).
Port: use `System.Version`/NuGet `NuGet.Versioning.SemanticVersion` if needed; otherwise drop.
Test vectors: `utils-parse-version.json`.

### 1.25 Language and country lookups (lines 566-621)

Data source: the Python package **`isocodes`** (>= 2025.8.22), which ships the Debian/Salsa
**iso-codes** JSON databases: `isocodes.countries` = ISO 3166-1, `isocodes.extended_languages` =
ISO 639-3. Each record is a dict; relevant keys:
- ISO 3166-1: `alpha_2` ("US"), `alpha_3` ("USA"), `numeric`, `name` ("United States"),
  optional `official_name`, `common_name`, `flag`.
- ISO 639-3: `alpha_3` ("eng"), optional `alpha_2` ("en"), optional `bibliographic` (639-2/B, e.g.
  "ger"), `name` ("English"), optional `common_name`, optional `inverted_name`, `scope` (I/M/S),
  `type` (L/E/A/H/C).

Module caches: `_languages` and `_countries` are `DefaultDict(default=lambda x: None)` – i.e. lookup of
a missing key returns `None`.

- `countries() -> dict`: if `_countries` is empty, fill it: `for alpha_2, c in isocodes.countries.by_alpha_2:
  _countries[alpha_2] = c["name"]` (upper-case 2-letter code -> English short name, e.g.
  `"DE" -> "Germany"`, `"GB" -> "United Kingdom"`, `"TW" -> "Taiwan, Province of China"`).
  Returns `_countries.copy()` – a **plain dict** (no default!).
- `languages() -> dict`: same with `isocodes.extended_languages._sorted_by_index(index="alpha_2")`:
  only ISO 639-3 entries that have an `alpha_2` (~183 entries; ISO 639-1 codes such as `bh` that do not
  exist in 639-3 are absent). Value = the ISO 639-3 **reference name** (e.g. `"en" -> "English"`,
  `"el" -> "Modern Greek (1453-)"`, `"ms" -> "Malay (macrolanguage)"`). Returns a plain-dict copy.
- `get_language_from_iso(iso) -> str | None`: if `_languages` is empty return `languages()[iso]`
  (plain dict -> **`KeyError` for unknown or None codes on the very first call**, bug U-07), else
  `_languages[iso]` (unknown -> `None`). Lookup is **case-sensitive** (`"EN"` -> None) and only for
  2-letter codes.
- `get_country_from_iso(iso)`: identical pattern for countries (codes are upper-case, `"us"` -> None).
- `get_language_iso(string) -> str | None`:
  1. `None -> None`.
  2. `lang = string.casefold()`.
  3. Iterate `isocodes.extended_languages.items` **in database order**; for each record check the keys
     `("alpha_2", "alpha_3", "bibliographic", "common_name", "name")` – if the key exists and
     `record[key].casefold() == lang` the record is a match. The first matching record (in database
     order) wins (the inner loop has a commented-out `break`, which does not change the result).
  4. Match -> `record.get("alpha_2")` – **`None` if the matching language has no 2-letter code**
     (e.g. `"aaa"` (Ghotuo), `"Klingon"`, `"Cantonese"`, `"Filipino"`, `"yue"`) – the language is lost
     (bug U-06).
     No match -> the **case-folded input** (`"Unknown" -> "unknown"`, `"" -> ""`, `"Greek" -> "greek"`
     because the 639-3 name is "Modern Greek (1453-)").
  Only caller: tagger window credit editing (`edit_credit`) when a credit row has no stored code.
- GUI usage: `languages()` / `countries()` populate combo boxes sorted by name with
  `natsort.humansorted` (locale-aware natural sort by display name); the main window stores
  `md.language` as the **code** but `md.country` as the **display name** (`cbCountry.currentText()`).
  The main-window combos are not editable, so a value that is not in the list (`"pt-BR"`, `"EN"`,
  `"yue"`, a country spelled differently) is silently cleared on save (cross-area bug U-19).

Port:
- Embed `iso_639-3.json` and `iso_3166-1.json` from the iso-codes project (LGPL-2.1 data; ship the
  files unmodified as embedded resources together with the license text). This yields exactly the same
  names as the Python version. Alternatives (`CultureInfo.GetCultures`, NuGet `ISO3166`,
  `Nager.Country`) give different display names and an incomplete ISO 639-3 list – do not use them for
  round-trip-compatible behaviour.
- `IsoCodes.Languages` / `IsoCodes.Countries`: `FrozenDictionary<string,string>` built once
  (thread-safe `Lazy<T>`), returning `null` for unknown keys – **never throw**.
- `GetLanguageFromIso(string? iso)`: recommended to look up case-insensitively and also accept 3-letter
  codes and BCP-47 tags (`"pt-BR"` -> name of `pt` + region) – document as an intentional improvement.
- `GetLanguageIso(string? s)`: same matching order; when the match has no `alpha_2` return its
  `alpha_3` (valid BCP-47 primary tag) instead of `null`.
- Test vectors: `utils-language-iso.json`.

### 1.26 Publisher / imprint normalisation (lines 624-678)

#### `class ImprintDict(dict[str, str])`

`ImprintDict(publisher: str, mapping: Mapping[str, str] = {}, **kwargs)` – a dict of
**lower-cased (case-folded) imprint alias -> canonical imprint name** belonging to the canonical
publisher name `self.publisher`. A value of `""` means "this alias is the publisher itself, no imprint".

- `__missing__(key) -> None` (missing keys yield `None` instead of `KeyError`).
- `__getitem__(k) -> (imprint, publisher, found)`:
  ```python
  item = super().__getitem__(k.casefold())          # None if missing
  if k.casefold() == self.publisher.casefold():
      return "", self.publisher, True                 # the publisher's own name
  if item is None:
      return "", k, False                             # unknown: return input unchanged
  return item, self.publisher, True                   # known alias ("" means no imprint)
  ```
  The **keys are not case-folded on insertion** – only the lookup key is. Any key containing an
  upper-case letter can therefore never be found (bug U-20).
  `in`, `.get()`, iteration and `update()` bypass `__getitem__` (plain dict semantics).
- `copy()` returns a new `ImprintDict` with the same publisher.

#### `publishers: dict[str, ImprintDict]` (module global)

Canonical publisher name (case preserved, e.g. `"DC Comics"`) -> its `ImprintDict`. Insertion order
matters (first match wins in `get_publisher`).

#### `get_publisher(publisher: str) -> (imprint, publisher)`

```python
imprint = ""
for pub in publishers.values():           # insertion order
    imprint, publisher, ok = pub[publisher]
    if ok: break
return imprint, publisher
```
- Found as an alias of publisher P: `(canonical_imprint, P.publisher)`; alias mapped to `""` or equal
  (case-insensitive) to P's name: `("", P.publisher)`.
- Not found anywhere (or `publishers` empty): `("", input_unchanged)` (case preserved).
- `publisher` must be a `str` (the caller guarantees non-None); `""` -> `("", "")`.
- Comparison is **case-insensitive via casefold** but otherwise exact: no whitespace trimming, no
  punctuation normalisation (`"DC  Comics"`, `"Marvel "` are not recognised).
- Generic aliases make false positives possible: an unrelated publisher literally called `"Max"`,
  `"Epic"`, `"Legend"`, `"Focus"`, `"Mad"`, `"Helix"`, `"Icon"`... is rewritten to the big publisher
  (by design, but worth an opt-out setting in the port).

Verified results with the shipped `publishers.json` (`utils-publishers.json`):
`"marvel" -> ("", "Marvel")`, `"Marvel Comics" -> ("", "Marvel")`, `"max" -> ("MAX", "Marvel")`,
`"dc" -> ("", "DC Comics")`, `"Vertigo" -> ("Vertigo", "DC Comics")`, `"IMAGE COMICS" -> ("", "Image Comics")`,
`"Image" -> ("", "Image")` (**not** normalised, bug U-20), `"Dark Circle" -> ("Dark Circle Comics", "Archie Comics")`,
`"dark circle comics" -> ("", "dark circle comics")` (bug U-20), `"fawcett" -> ("", "Fawcett")`,
`"nothing" -> ("", "nothing")`.

Caller: `GenericMetadata.fix_publisher()` (genericmetadata.py:573-589):
```python
if self.publisher is None: return
if self.imprint is None: self.imprint = ""
imprint, publisher = utils.get_publisher(self.publisher)
self.publisher = publisher
if self.imprint.casefold() in publisher.casefold():   # SUBSTRING test; "" is always contained
    self.imprint = None
if self.imprint is None or self.imprint == "":
    self.imprint = imprint
elif self.imprint.casefold() in imprint.casefold():    # SUBSTRING test
    self.imprint = imprint
```
(Specified in the metadata spec; note the substring semantics: an existing imprint `"DC"` or `"C"` is
dropped for publisher `"DC Comics"`, an existing imprint `"Max"` is canonicalised to `"MAX"`, and an
imprint that is a substring of the *new* imprint is replaced. Also an empty lookup result `imprint=""`
replaces an existing imprint `""` with `""`, never `None`.)

#### `update_publishers(new_publishers: Mapping[str, Mapping[str, str]])`

For each top-level key `publisher`:
- if `publisher in publishers` (**exact, case-sensitive key match**): `publishers[publisher].update(mapping)`
  – new aliases are added, existing aliases overwritten (test `test_conflict_publisher`:
  `{"Marvel": {"test": "Never"}}` changes `get_publisher("test")` from `("Test","Marvel")` to
  `("Never","Marvel")`);
- else: `publishers[publisher] = ImprintDict(publisher, mapping)` (appended -> lowest priority).
- Alias keys are inserted as given (not case-folded, bug U-20); a user file with `{"marvel": {...}}`
  creates a second publisher `"marvel"` instead of extending `"Marvel"`.

#### `load_publishers()`

`update_publishers(json.loads((comicapi.data.data_path / "publishers.json").read_text("utf-8")))`;
any exception is logged with `logger.exception("Failed to load publishers.json; The are no publishers or imprints loaded")`
(typo "The are" is in the original) and swallowed.

Start-up sequence (comictaggerlib/main.py:278-290):
1. `comicapi.utils.load_publishers()` – bundled `comicapi/data/publishers.json`.
2. `update_publishers(config)` – if `<user_config_dir>/publishers.json` exists, merge it
   (`comicapi.utils.update_publishers(json.loads(file.read_text("utf-8")))`); errors are logged
   (`"Failed to load publishers from %s: %s"`) and ignored.
3. For every top-level publisher name: `p = name.casefold()`; if `" " not in p` and `p` is not already a
   lexer keyword, register `filenamelexer.key[p] = ItemType.Publisher` (so `marvel` and `fawcett`
   become publisher keywords for the filename lexer; multi-word names and imprints are not added).

Port (`PublisherRegistry`, registered as a singleton):
```csharp
public sealed class PublisherRegistry
{
    // canonical publisher -> (folded alias -> canonical imprint)
    private ImmutableList<(string Publisher, ImmutableDictionary<string,string> Aliases)> _entries;
    public (string Imprint, string Publisher) GetPublisher(string publisher);   // never throws
    public void Update(IReadOnlyDictionary<string, IReadOnlyDictionary<string,string>> data);
    public IEnumerable<string> PublisherNames { get; }
}
```
- Fold alias keys **on insertion** with the same `CaseFold` used at lookup (fixes U-20); match
  top-level publisher names case-insensitively in `Update` (fixes the `"marvel"` duplicate).
- Keep insertion order; seed from the embedded `publishers.json`, then merge
  `<config dir>/publishers.json` (path from the server config, read with UTF-8, tolerate a BOM:
  Python's `read_text("utf-8")` would fail on a BOM -> `json.loads` raises on `﻿`; .NET
  `File.ReadAllText` strips it).
- Updates replace the immutable snapshot atomically (`Interlocked.Exchange`) so concurrent readers in
  Blazor circuits are safe.
- Expose the publisher names to the filename lexer the same way as step 3 above.

### 1.27 `__all__` (lines 681-715)

Public API list (note `load_publishers` appears twice). Not exported but used externally:
`KNOWN_IMAGE_EXTENSIONS`, `publishers`, `DefaultDict`, `StrEnum`, `which`, `Url`, `parse_url`,
`LocationParseError`, `icu_available`.

---

## 2. `comicapi/data/publishers.json` and `comicapi/data/__init__.py`

`comicapi/data/__init__.py`:
```python
import importlib.resources
data_path = importlib.resources.files(__package__)
```
`data_path` is a `Traversable` pointing at the package directory `comicapi/data/` (works inside zip
imports / PyInstaller bundles). Only used to read `publishers.json`.
Port: ship `publishers.json` **verbatim** as an `EmbeddedResource` (`<EmbeddedResource Include="Data\publishers.json" LogicalName="publishers.json" />`)
and read it via `Assembly.GetManifestResourceStream("publishers.json")`.

### 2.1 Structure

```jsonc
{
  "<Canonical Publisher Name>": {            // case preserved; top-level order = lookup priority
      "<alias (should be lower-case)>": "<Canonical Imprint Name>",   // "" = alias of the publisher itself
      ...
  },
  ...
}
```
JSON object of objects, string values only. Parse with `System.Text.Json` into
`Dictionary<string, Dictionary<string,string>>` **preserving order** (System.Text.Json preserves
property order when deserialising into `Dictionary<,>`; to be explicit use `JsonDocument` and iterate
`EnumerateObject()`).

### 2.2 Content summary (file is 144 lines; copy byte-for-byte)

| Publisher (priority order) | #aliases | notes |
|---|---|---|
| `Marvel` | 54 | `"marvel comics": ""` maps to the publisher itself; imprints incl. `max -> MAX`, `epic -> Epic Comics`, `icon comics -> Icon Comics`, `marvel knights`, `ultimate marvel`, `timely -> Timely Comics`, `crossgen -> "CrossGen comics"` (lower-case c in the value – data inconsistency), `mc2 -> Marvel Comics 2`, `marvel digital comics unlimited -> Marvel Unlimited` |
| `DC Comics` | 43 | `"dc_comics"`, `"dc"`, `"dccomics"` -> `""`; `vertigo`, `wildstorm*` -> `WildStorm Productions`, `black label`/`dc black label` -> `DC Black Label`, `all star`/`all-star`/`all star dc`/`all-star dc` -> `All-Star`, `!mpact comics`/`impact comics`/`impact! comics` -> `Impact Comics`, `eo`/`earth one` -> `Earth One`, `earth m`/`earth-m` -> `Earth M`, `focus`/`dc focus` -> `DC Focus`, `mad -> Mad`, `zuda`... |
| `Dark Horse Comics` | 11 | `comics' greatest world -> Dark Horse Heroes`, `legend`, `maverick`, `dh press`... (no alias for "dark horse" itself!) |
| `Archie Comics` | 9 | **4 dead keys with upper-case letters**: `"archie adventure Series"`, `"dark circle Comics"`, `"mighty comics Group"`, `"red circle Comics"`; working: `archie action`, `archie horror`, `dark circle`, `radio comics -> Mighty Comics Group`, `red circle -> Dark Circle Comics` |
| `Image Comics` | 10 | **dead key `"Image": ""`** (upper-case I) – `"image"` is therefore NOT normalised to `Image Comics`; imprints `shadowline`, `skybound entertainment`, `top cow productions`, `todd mcfarlane productions`... |
| `Fawcett` | 0 | empty object: only the name itself is recognised (case-insensitively) |

No alias key appears under more than one publisher (verified). Keys that are not case-folded
(verified by script): `Archie Comics/"archie adventure Series"`, `Archie Comics/"dark circle Comics"`,
`Archie Comics/"mighty comics Group"`, `Archie Comics/"red circle Comics"`, `Image Comics/"Image"`.

Port decision: keep the file verbatim (as requested) **and** fold keys at load time, which revives
the five dead entries (behaviour change: `"Image"` -> `("", "Image Comics")`,
`"dark circle comics" -> ("Dark Circle Comics","Archie Comics")`, ...). The test vectors record both the
original and the fixed expectation.

### 2.3 Users' override file

`<user_config_dir>/publishers.json`, same structure, merged after the bundled file. In the web port:
`<AppConfigDir>/publishers.json` (admin-editable), optional; and optionally a settings UI that edits
it. Validate: top-level must be an object of objects with string values; reject otherwise with a clear
error (the original swallows the error and logs).

---

## 3. `comicapi/issuestring.py` — `class IssueString`

Purpose: split an issue "number" such as `"12"`, `"12.1"`, `"0"`, `"-1"`, `"5AU"`, `"100-2"`, `"A22½"`
into **prefix** (leading letters), **num** (float or None) and **suffix** (rest), so it can be
zero-padded (`as_string(pad)`) or compared numerically (`as_float()`).

### 3.1 Constructor `IssueString(text: str | None)`

```python
self.num = None; self.suffix = ""; self.prefix = ""
if text is None: return
text = str(text)                     # ints/floats accepted: 12 -> "12", 12.5 -> "12.5"
if not text: return
for idx, r in enumerate(text):
    if not r.isalpha(): break
self.prefix = text[:idx]
self.num, self.suffix = self.get_number(text[idx:])
```
- `str.isalpha()` = Unicode categories Lu/Ll/Lt/Lm/Lo (C#: `char.IsLetter` on runes).
- **Quirk**: if *every* character is a letter the loop ends with `idx = len-1` (no `break`), so the last
  letter is excluded from the prefix: `"ABC" -> prefix "AB", suffix "C"`. Output of `as_string()` is the
  same, but `prefix`/`suffix` are odd. For a single letter `"A"`: prefix `""`, suffix `"A"`.
- If the prefix covers all but the last character and the last character is `-`/`+`/`.`, `get_number`
  receives a 1-char string and may crash (see 3.2).

### 3.2 `get_number(text) -> (num | None, suffix)`

Precondition: `text` non-empty (guaranteed by the constructor because idx < len).
```
num, suffix = None, ""
start = 0
if text[0] in ("-", "+"): start = 1
if text[start].isdigit() or text[start] == ".":          # IndexError if text is just "-" or "+"
    decimal_count = 0
    for idx in range(start, len(text)):
        if not (text[idx].isdigit() or text[idx] in "."): break
        if text[idx] == ".":
            decimal_count += 1
            if decimal_count > 1: break                     # split on the second "."
    else:
        idx = len(text)                                     # loop completed without break
    # move a trailing "." into the suffix, but only if something follows it
    if text[idx - 1] == "." and len(text) != idx:
        idx = idx - 1
    # sign with no digits after it -> sign belongs to the suffix
    if idx == 1 and start == 1:
        idx = 0
    if text[0:idx]:
        num = float(text[0:idx])                           # ValueError for "." / "-." / "²"
    suffix = text[idx:]
else:
    suffix = text
return num, suffix
```
Notes for the port:
- Python `str.isdigit()` is true for all `Nd` digits **and** superscripts/other "digit" chars
  (`²`, `①`), while Python `float()` accepts any `Nd` digits (`"１２" -> 12.0`, `"١٢" -> 12.0`) but not
  superscripts (`"²"` -> ValueError). Port: treat only Unicode `Nd` (`char.IsDigit` /
  `Rune.IsDigit`) as digits and convert them with `char.GetNumericValue` (or normalise to ASCII before
  `double.Parse(..., CultureInfo.InvariantCulture)`), so `"１２"` -> 12 like Python and `"²"` goes to the
  suffix instead of crashing.
- `idx` after the loop is the index of the first non-numeric character (or of the second `.`).
- The trailing-dot rule: `"22.BEY"` -> num `22`, suffix `".BEY"`; `"5."` -> num `5` (dot consumed and lost
  in `as_string`).
- The bare-sign rule: `"-A"` -> `text[1]` is not a digit -> whole text is suffix; `"-"` alone ->
  `IndexError` (crash, bug U-21).
- `float()` overflow: digit strings longer than ~308 digits become `inf`; > 15-17 significant digits
  lose precision (`"9999999999999999" -> 1e16`). Port: parse with `decimal` (28 digits) or keep the
  original digit string for formatting (see bug U-22).

### 3.3 `as_string(pad=0) -> str`

```
if num is None: return prefix + suffix
negative = num < 0                     # -0.0 is not < 0 -> "-0" becomes "0"
num_f = abs(num)
num_int = int(num_f)                   # truncation
num_s = str(num_int) if num_f.is_integer() else str(num_f)     # Python float repr!
length = len(str(num_int))
padding = "0" * (pad - length) if length < pad else ""
num_s = padding + num_s
if negative: num_s = "-" + num_s
return prefix + num_s + suffix
```
- Only the integer part counts for padding: `"0.5", pad 3 -> "000.5"`, `"1½", pad 3 -> "001½"`,
  `"-1", pad 3 -> "-001"`, `"100-2", pad 3 -> "100-2"`.
- Normalisations (round-trip changes): `"001" -> "1"`, `"1.0" -> "1"`, `"1.10" -> "1.1"`,
  `".5" -> "0.5"`, `"+5" -> "5"`, `"-0" -> "0"`, `"5." -> "5"`.
- `str(float)` is Python's shortest round-trip repr: uses scientific notation for exponents < -4 or
  >= 16: `"0.00001" -> "1e-05"` (and padded `"001e-05"`). In C# use
  `num_f.ToString("R", CultureInfo.InvariantCulture)` **and** convert to Python format
  (`1E-05` -> `1e-05`) only if bit-exactness is required; recommended fix: format the fractional part
  from the original digit string (bug U-22).
- `int(num_f)` for huge values is exact in Python (big int): `"123456789012345678901234567890"` ->
  `"123456789012345677877719597056"`. C# `(long)` would overflow – use `BigInteger` or the original
  digits.

### 3.4 `as_float() -> float | None`

```
if len(suffix) == 1 and suffix.isnumeric():
    return (num or 0) + unicodedata.numeric(suffix)
return num
```
- Handles vulgar fractions: `"½" -> 0.5`, `"1½" -> 1.5`, `"A22½" -> 22.5`, `"¼" -> 0.25`.
- `str.isnumeric()` = Unicode Numeric_Type in {Decimal, Digit, Numeric}; `unicodedata.numeric` returns
  the Numeric_Value (`"Ⅻ" -> 12.0`, so `"1Ⅻ" -> 13.0`). C#: `char.GetNumericValue(c)` returns the same
  numeric value (-1 if none) – use `GetNumericValue(c) >= 0` as `isnumeric` (works for BMP chars; for
  astral use `CharUnicodeInfo.GetNumericValue(string, index)`).
- Negative numbers with fraction: `"-1½" -> -1 + 0.5 = -0.5` (wrong sign, bug U-23).
- `(num or 0)`: Python truthiness, `0.0` and `None` both -> 0.

### 3.5 Test vectors (tests/issuestring_test.py)

| input | as_float | as_string(3) | as_string() |
|---|---|---|---|
| `¼` | 0.25 | `¼` | `¼` |
| `1½` | 1.5 | `001½` | `1½` |
| `0.5` | 0.5 | `000.5` | `0.5` |
| `0` | 0.0 | `000` | `0` |
| `1` | 1.0 | `001` | `1` |
| `22.BEY` | 22.0 | `022.BEY` | `22.BEY` |
| `22A` | 22.0 | `022A` | `22A` |
| `A22A` | 22.0 | `A022A` | `A22A` |
| `A22` | 22.0 | `A022` | `A22` |
| `A22½` | 22.5 | `A022½` | `A22½` |
| `22-A` | 22.0 | `022-A` | `22-A` |
| `""` | None | `""` | `""` |

The test asserts `as_string() == input` for all rows. Additional verified edge cases (including the
crashing ones, marked `"exception"`) are in `utils-issuestring.json`.

### 3.6 Callers (interaction)

- `filenameparser.py:310-312` – normalises parsed `volume` and `issue` via `as_string()`.
- `filenameparser.py:1012` – `IssueString(issue.lstrip("#")).as_string()`.
- `filerenamer.py:362` – `{issue}` template value `as_string(pad=issue_zero_padding)`.
- `issueidentifier.py:423-424` – search keys `issue_number`, `alternate_number`.
- `issueselectionwindow.py:45` – sort key `as_float() or 0`; `:137` preselect by
  `as_string().casefold()` equality.
- `comicvine.py:953-955` – find the issue whose `as_string().casefold()` equals the requested one;
  `:1029` – normalise CV `issue_number`.
- `quick_tag.py:520`, `taggerwindow.py:1051-1052` (normalises user input on save!).
Because the GUI normalises on save, any `IssueString` crash (bug U-21) surfaces as an exception in the
save path; the port must never throw from the constructor.

### 3.7 Port sketch

```csharp
public sealed class IssueString
{
    public string Prefix { get; } = "";
    public double? Num { get; }
    public string Suffix { get; } = "";
    private readonly string? _numText;     // original numeric text, for lossless formatting (fix U-22)

    public IssueString(string? text) { /* algorithm 3.1 + 3.2 on Runes; never throws */ }
    public static IssueString From(object? o) => new(o switch { null => null, double d => PyFloatRepr(d), _ => Convert.ToString(o, CultureInfo.InvariantCulture) });
    public string AsString(int pad = 0);
    public double? AsFloat();
}
```

---

## 4. `comicapi/_url.py` (summary only)

What it is: `try: from urllib3.util import Url, parse_url` (+ `HTTPError`, `LocationParseError`,
`LocationValueError` from `urllib3.exceptions`); if urllib3 is not installed, a **vendored copy of
urllib3 2.x's `util/url.py`** is defined instead (same behaviour). `utils` re-exports `Url`,
`parse_url`, `LocationParseError`. (urllib3 is normally present as a dependency of `requests`.)

What it is used for:
- `GenericMetadata.web_links: list[Url]` – parsed from ComicInfo `<Web>` (via `split_urls`), from
  talkers (`site_detail_url`), from the GUI web-link list (`taggerwindow.py:1079`, validated at
  `:1562` by catching `LocationParseError`), written back with `Url.url`.
- Settings type conversion (`ctsettings/types.py:114`): string settings declared as `Url` (talker
  API URLs) are parsed with `parse_url`.
- Quick-tag `--url` argument type (`quick_tag.py:257`) and `cli.py:438` (`parse_url(website).host`
  for display).
- `comictalker.talker_utils.fix_url` (talker area) builds on it.

Behaviour that matters for the port:
- `Url` is a 7-field named tuple `(scheme, auth, host, port, path, query, fragment)`; missing parts are
  `None`. Constructor: lower-cases `scheme`, prefixes `path` with `/` if it does not start with one.
  `Url.url` re-assembles `scheme://auth@host:port/path?query#fragment`, emitting only non-None parts
  (`str(url) == url.url`). `netloc`, `authority`, `request_uri`, `hostname` helpers.
- `parse_url(s)`: `""` -> `Url()` (all None). Inputs without a scheme get `//` prepended so
  `"google.com:80"` parses as host+port (scheme stays `None`). Regex (verbatim):
  `^(?:([a-zA-Z][a-zA-Z0-9+.-]*):)?(?://([^\\/?#]*))?([^?#]*)(?:\?([^#]*))?(?:#(.*))?$` (DOTALL).
  For http/https/None schemes it: lower-cases/IDNA-encodes the host (non-ASCII host requires the
  `idna` package, otherwise `LocationParseError`), removes dot segments from the path (RFC 3986
  5.2.4), percent-encodes characters outside the allowed sets in auth/path/query/fragment (existing
  `%XX` escapes are upper-cased and kept), validates `0 <= port <= 65535` (else `LocationParseError`).
  If path is empty it becomes `""` when a query or fragment exists, else `None`.
  It is very lenient: `"foo bar"` -> `Url(host="foo bar")`, no exception.
- Examples (fallback implementation, verified): `"http://a.com/a b"` -> path `/a%20b`;
  `"http://a.com:99999"` -> `LocationParseError`; `"http://bücher.de/x"` without `idna` ->
  `LocationParseError`.

Port recommendation: do **not** re-implement urllib3. Represent a web link as
`public sealed record WebLink(string Raw, Uri? Uri)`:
- `WebLink.TryParse(string s)`: trim; if it has no scheme and looks like a host, prefix `http://`
  only for parsing (keep `Raw` unchanged); `Uri.TryCreate(s, UriKind.Absolute, out var u)` and accept
  only `http`/`https`; `Uri` handles IDN (`Uri.IdnHost`), dot-segment removal and port validation.
- Serialise back with `Raw` if `Uri` is null, otherwise `Uri.AbsoluteUri` (note: `AbsoluteUri` always
  adds a trailing `/` for an empty path – `"http://test.test"` -> `"http://test.test/"`, unlike
  `Url.url` which keeps `"http://test.test"`; decide per round-trip requirement – recommended: keep
  `Raw` when the user did not edit the link, to avoid rewriting ComicInfo files needlessly).
- Never throw while reading tags (see bug U-03).

