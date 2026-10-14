# 05 - Talkers (metadata sources), Comic Vine, SQLite cache, image fetching

Status: work in progress (written incrementally). Sections are appended as the source files are analysed.

Reference source (Python, read completely):

| File | Lines | Content |
|---|---|---|
| `comictalker/__init__.py` | 54 | plugin discovery `get_talkers()` |
| `comictalker/comictalker.py` | 266 | `ComicTalker` base class, `TalkerError` hierarchy, `RLCallBack` |
| `comictalker/talker_utils.py` | 122 | `fix_url()`, `cleanup_html()` |
| `comictalker/comiccacher.py` | 320 | SQLite cache `ComicCacher` |
| `comictalker/talkers/comicvine.py` | 1075 | `ComicVineTalker` |
| `comictalker/vendor/pyrate_limiter/*` | - | vendored, patched rate limiter (described in section 6) |
| `comictaggerlib/resulttypes.py` | 97 | result data types for identification / online matching |
| `comictaggerlib/imagefetcher.py` | 212 | cover image download + SQLite URL->file cache |

Test data extracted for xUnit (all in `docs/spec/testdata/`):

| File | Content |
|---|---|
| `talker-fix_url.json` | `fix_url` input/expected (from `tests/utils_test.py` + computed vectors) |
| `talker-urljoin.json` | RFC 3986 relative resolution vectors as used by the talker (`urljoin`) |
| `talker-cleanup_html.json` | `cleanup_html` vectors, with `original_output` (Python) and `expected_port` (fixed behaviour) |
| `talker-cv-role-titlecase.json` | CV `role` field -> credit role strings (Python `str.title()` semantics + port deviation) |
| `talker-ratelimit-keys.json` | `_get_ratelimit_key` vectors |
| `talker-comicvine-fixtures.json` | CV JSON fixtures (issue, volume, not-found) + expected `GenericMetadata`/`ComicSeries` mapping from `testing/comicvine.py` / `tests/conftest.py` / `tests/comicvinetalker_test.py` |

Conventions in this document:

* "CV" = Comic Vine. CV calls a *series* a **volume**; the CV `volume` resource == ComicTagger `series`.
* `GenericMetadata`, `ComicSeries`, `ImageHash`, `MetadataOrigin`, `IssueString`, `utils.*` belong to `comicapi` and are specified in the metadata spec (02/03). Only the parts used here are restated.
* "Port" = the C#/.NET 10 Blazor Server application.

---

## 1. Architecture overview

```
GUI / CLI / auto-tagger (comictaggerlib)
        |  (search_for_series, fetch_comic_data, fetch_series, fetch_issues_in_series,
        |   fetch_issues_by_series_issue_num_and_year, fetch_comics)
        v
ComicTalker (abstract base)  <---- ComicVineTalker (only bundled talker)
        |                                 |
        |                                 +--> _get_cv_content -> _get_url_content -> HTTP GET (requests/niquests)
        |                                 |          ^ rate limited by vendored pyrate_limiter (module global Limiter)
        |                                 +--> ComicCacher (SQLite, <cache_folder>/comic_cache.db)
        v
GenericMetadata / ComicSeries (comicapi)

ImageFetcher (comictaggerlib) --- HTTP GET image bytes ---> SQLite <cache>/image_url_cache.db + files in <cache>/images/
```

Talkers are plugins discovered via Python entry points (group `comictagger.talker`). In the port there are no entry
points: talkers are registered through DI (`IEnumerable<IComicTalker>`), optionally plus assemblies from a plugin folder
(not required for v1). Only Comic Vine is bundled.

---

## 2. Plugin discovery (`comictalker/__init__.py`)

`get_talkers(version: str, cache: Path, local_plugins: Sequence[type[ComicTalker]] = ()) -> (dict[str, ComicTalker], str)`

Algorithm:

1. `talkers = {}` (insertion ordered dict, *last plugin with the same key wins*), `metron_location = ""`.
2. For each entry point in group `"comictagger.talker"`:
   1. `talker_cls = ep.load()`; `obj = talker_cls(version, cache)` (constructor signature `(version, cache_folder)`).
   2. **Metron blacklist**: if `ep.name == "metron"` or `"metron" in obj.website.casefold()` or
      `"metron" in obj.__module__.casefold()`: record where it came from and `continue` (the Metron plugin is
      deliberately *not loaded*; the location string is returned so the UI can tell the user to uninstall it):
      * if `ep.dist` is set and `metron_location` is still empty -> `metron_location = f"pip package {ep.dist.name}"`
      * else -> `metron_location = f"python module {ep.module}"` (note: a second Metron entry point overwrites the first value with the module variant).
   3. If `obj.id != ep.name` -> log error `"Talker ID must be the same as the entry point name"` and skip.
   4. `talkers[ep.name] = obj`.
   5. Any exception while loading/constructing -> logged (`"Failed to load talker: %s"`) and skipped (never fatal).
3. For each class in `local_plugins` (plugins loaded from the user plugin folder): construct, `talkers[cls.id] = obj`
   (no id check, no Metron check), exceptions logged and skipped.
4. Return `(talkers, metron_location)`.

Port:

* `ITalkerRegistry` built from DI-registered `IComicTalker` singletons, keyed by `Id` (ordinal, case-sensitive like Python).
  Duplicate ids: last registration wins (log a warning - the original silently overwrites).
* The Metron exclusion is a product decision of upstream (the Metron plugin was incompatible). The port has no
  third-party plugins, so the Metron logic is dropped; keep the returned "metron location" concept out of the port.
* Construction failures of one talker must not prevent the application from starting (catch + log, same as original).

---

## 3. Talker base class and error types (`comictalker/comictalker.py`)

### 3.1 `RLCallBack` (NamedTuple)

| field | type | meaning |
|---|---|---|
| `callback` | `Callable[[float, float], None]` | called by the rate limiter before each sleep: `callback(full_time, sleep_time)` where `full_time` = seconds until the next request is allowed, `sleep_time` = seconds of the sleep that follows (`min(full_time, interval)` when `interval > 0`) (see 6.3) |
| `interval` | `float` | maximum length of one sleep chunk; the limiter wakes up after at most `interval` seconds, re-checks and calls the callback again. GUI callers pass `10`. |

GUI consumers format it as `f"Rate limit reached: {full_time:.0f}s until next request. Waiting {sleep_time:.0f}s for ratelimit"`
(auto-tag progress log and toast). The auto-tag window raises `IssueIdentifierCancelled` *inside* the callback to abort
a wait - that is the only cancellation mechanism.

Port: `public readonly record struct RateLimitWait(TimeSpan UntilNextRequest, TimeSpan SleepingFor);` reported via
`IProgress<RateLimitWait>`; the wait itself is `await Task.Delay(chunk, ct)` so cancellation works through the token.
In Blazor the progress handler must marshal to the UI via `InvokeAsync(StateHasChanged)`.

### 3.2 Exceptions

```
TalkerError(Exception)
  codes = {1: "General", 2: "Network", 3: "Data", 4: "Other"}
  __init__(source: str, desc: str = "Unknown", code: int = 4, sub_code: int = 0)
      self.desc, self.code, self.code_name = codes[code], self.sub_code, self.source
  __str__ -> f"{source} encountered a {code_name} error. {desc}"

TalkerNetworkError(TalkerError)   # code = 2
  net_codes = {
    0: "General network error.",
    1: "The connection was refused.",
    2: "An API key error occurred.",
    3: "Rate limit exceeded. Please wait a bit or enter a personal key if using the default.",
    4: "The connection timed out.",
    5: "Number of retries exceeded.",
  }
  __init__(source: str = "", sub_code: int = 0, desc: str = "")
      if desc == "": desc = net_codes[sub_code]
      super().__init__(source, desc, 2, sub_code)

TalkerDataError(TalkerError)      # code = 3
  data_codes = {
    0: "General data error.",
    1: "Unexpected data encountered.",
    2: "Malformed data encountered.",
    3: "Missing data encountered.",
  }
  __init__(source: str = "", sub_code: int = 0, desc: str = "")
      if desc == "": desc = data_codes[sub_code]
      super().__init__(source, desc, 3, sub_code)
```

Notes / pitfalls:

* `super().__init__()` is called **without arguments**, so `e.args == ()`; only `__str__` gives the message. In C#
  pass the formatted message to `base(message)` so `Exception.Message` is meaningful.
* Unknown `code`/`sub_code` -> `KeyError` inside the exception constructor (crash while raising). Port: use enums
  (`TalkerErrorCode { General=1, Network=2, Data=3, Other=4 }`, `TalkerNetworkErrorKind { General=0, ConnectionRefused=1,
  ApiKey=2, RateLimit=3, Timeout=4, RetriesExceeded=5 }`, `TalkerDataErrorKind { General=0, Unexpected=1, Malformed=2, Missing=3 }`).
* The messages are user visible (shown in dialogs and CLI output) - copy the strings verbatim.

C# shape:

```csharp
public class TalkerException : Exception {
    public string Source_ { get; }           // 'Source' collides with Exception.Source -> name it TalkerName
    public TalkerErrorCode Code { get; }
    public int SubCode { get; }
    public string Description { get; }
    public string CodeName => Code switch { General=>"General", Network=>"Network", Data=>"Data", _=>"Other" };
    // Message == $"{TalkerName} encountered a {CodeName} error. {Description}"
}
public sealed class TalkerNetworkException : TalkerException { /* code 2 */ }
public sealed class TalkerDataException : TalkerException { /* code 3 */ }
```

### 3.3 `ComicTalker` base class

Class attributes (overridden by subclasses; base values shown):

| attribute | base value | meaning |
|---|---|---|
| `name` | `"Example"` | display name |
| `id` | `"example"` | unique id, also settings prefix (`{id}_key`, `{id}_url`) and cache `source` column |
| `comictagger_min_ver` | `"1.6.0a7"` | min app version for the plugin (unused by port) |
| `website` | `"https://example.com"` | |
| `logo_url` | `f"{website}/logo.png"` | |
| `attribution` | `f"Metadata provided by <a href='{website}'>{name}</a>"` | HTML shown in UI |
| `about` | `f"General information about <a href='{website}'>{name}</a> and any important notes"` | HTML shown in settings |

**Pitfall**: in Python the f-strings of `logo_url`/`attribution`/`about` are evaluated in the class body of the class that
defines them, so a subclass that only overrides `name`/`website` would still inherit the *base* strings. ComicVineTalker
re-declares all of them, so no visible bug. In C# use `virtual` get-only properties computed from `Name`/`Website`.

Constructor `__init__(version: str, cache_folder: Path)`:
* `self.cache_folder = cache_folder`, `self.version = version`
* `self.api_key = self.default_api_key = ""`, `self.api_url = self.default_api_url = ""`

`register_settings(parser)`: default no-op. Settings are registered with the settngs package (argparse-like); see
the settings spec (06) for how talker settings are grouped (group name = `talker_{id}` in upstream settngs usage).

`parse_settings(settings: dict) -> dict` (base implementation, called by subclasses first):

1. If `settings.get(f"{id}_key") is not None` -> `self.api_key = settings[f"{id}_key"]`.
2. If `settings.get(f"{id}_url") is not None` -> `self.api_url = fix_url(settings[f"{id}_url"])`.
3. If `self.api_key in ("", self.default_api_key)` -> `self.api_key = self.default_api_key`; **`settings[f"{id}_key"] = None`**
   (the default key is never persisted, so a future change of the default key takes effect).
4. If `self.api_url in ("", self.default_api_url)` -> `self.api_url = self.default_api_url`; `settings[f"{id}_url"] = None`.
5. Return the (mutated) settings dict.

Pitfalls:
* Setting the key to `None` after it was set is a "reset to default" - but because step 1 only runs when the
  value is not None, **once a non-default key was applied to the talker instance, passing `None` later does not reset
  `self.api_key`** (stale key stays in memory until restart). Port: always recompute from settings
  (`ApiKey = string.IsNullOrWhiteSpace(s.Key) ? DefaultApiKey : s.Key.Trim()`).
* No trimming of whitespace in keys/URLs: a key pasted with a trailing space/newline is used verbatim and CV answers
  "Invalid API Key". Port: trim.

Abstract API (all raise `NotImplementedError` in the base):

| method | signature | contract (from docstrings) |
|---|---|---|
| `check_status` | `(settings: dict) -> (str, bool)` | Validate given settings (URL/key) **without** keeping them; must authenticate if network based; must fail on invalid URL/key; defaults only when value is `""` or `None`; **no caching** |
| `search_for_series` | `(series_name, callback=None, refresh_cache=False, literal=False, series_match_thresh=90, *, on_rate_limit=None) -> list[ComicSeries]` | sanitising is talker's job; `literal` => no filtering/sanitising; "sensible amount" of results; caching SHOULD be implemented; `callback(current, total)` progress |
| `fetch_comic_data` | `(issue_id=None, series_id=None, issue_number="", *, on_rate_limit=None) -> GenericMetadata` | either `issue_id` or (`series_id` and `issue_number`) is set; caching MUST be implemented; returns empty `GenericMetadata()` if nothing |
| `fetch_series` | `(series_id, *, on_rate_limit=None) -> ComicSeries` | caching MUST be implemented |
| `fetch_issues_in_series` | `(series_id, *, on_rate_limit=None) -> list[GenericMetadata]` | all issues of a series |
| `fetch_issues_by_series_issue_num_and_year` | `(series_id_list: list[str], issue_number: str, year: int|None, *, on_rate_limit=None) -> list[GenericMetadata]` | one issue per series id matching `issue_number`, preferably filtered by `year` (unfiltered when `year is None` or talker has no dates); caching SHOULD be implemented |

`ComicVineTalker` additionally offers `fetch_comics(*, issue_ids: list[str], on_rate_limit=None) -> list[GenericMetadata]`
(bulk fetch by ids; used by the auto-tagger "quick tag" / hash based identification). It is not part of the base class
in this version, callers check `hasattr`/type. Port: put it on the interface with a default implementation that loops
`FetchComicData(issueId)`.

Port interface (async, cancellable):

```csharp
public interface IComicTalker {
    string Id { get; } string Name { get; } string Website { get; } string LogoUrl { get; }
    string AttributionHtml { get; } string AboutHtml { get; }
    void ApplySettings(TalkerSettings settings);                       // parse_settings
    Task<(string Message, bool Ok)> CheckStatusAsync(TalkerSettings candidate, CancellationToken ct);
    Task<IReadOnlyList<ComicSeries>> SearchForSeriesAsync(string seriesName, IProgress<(int Current,int Total)>? progress,
        bool refreshCache, bool literal, int seriesMatchThreshold /*=90*/, IProgress<RateLimitWait>? onRateLimit, CancellationToken ct);
    Task<GenericMetadata> FetchComicDataAsync(string? issueId, string? seriesId, string issueNumber, IProgress<RateLimitWait>? rl, CancellationToken ct);
    Task<ComicSeries> FetchSeriesAsync(string seriesId, IProgress<RateLimitWait>? rl, CancellationToken ct);
    Task<IReadOnlyList<GenericMetadata>> FetchIssuesInSeriesAsync(string seriesId, IProgress<RateLimitWait>? rl, CancellationToken ct);
    Task<IReadOnlyList<GenericMetadata>> FetchIssuesBySeriesIssueNumAndYearAsync(IReadOnlyList<string> seriesIds, string issueNumber, int? year, IProgress<RateLimitWait>? rl, CancellationToken ct);
    Task<IReadOnlyList<GenericMetadata>> FetchComicsAsync(IReadOnlyList<string> issueIds, IProgress<RateLimitWait>? rl, CancellationToken ct);
}
```

---

## 4. `talker_utils.py`

### 4.1 `fix_url(url: str | None) -> str`

Normalises the configured API base URL so that relative resolution (`urljoin`) appends instead of replacing the last segment.

1. If `url` is falsy (`None` or `""`) -> return `""`.
2. `parts = urlsplit(url)` (scheme, netloc, path, query, fragment).
3. `new_path = posixpath.normpath(parts.path)`.
   * `posixpath.normpath("")` returns `"."`; `normpath("/")` -> `"/"`; `normpath("/..")` -> `"/"`;
     `normpath("/../hello/..")` -> `"/"`; `normpath("//x")` -> `"//x"` (POSIX keeps exactly two leading slashes);
     `normpath("///x")` -> `"/x"`; trailing slashes removed; `a/./b` -> `a/b`; `a/b/../c` -> `a/c`.
4. If `new_path in (".", "/")` -> `new_path = ""`.
5. Replace the path with `new_path + "/"`; return `geturl()` (= `urlunsplit`; query and fragment are kept,
   e.g. `"http://h/api?x=1"` -> `"http://h/api/?x=1"`).

Test vectors: `testdata/talker-fix_url.json` (first 8 rows are the upstream unit test `tests/utils_test.py::test_fix_url`).

Port notes:
* Do **not** use `System.Uri` to normalise: `Uri` lower-cases scheme/host, punycode-encodes IDN hosts, adds default
  ports handling and resolves `..` with different rules for leading `..` segments. Implement a small splitter:
  `scheme://netloc` + path + `?query` + `#fragment` exactly like `urlsplit`, then a `PosixNormPath` helper:
  ```
  if path == "": return "."
  initial_slashes = path.StartsWith("/") ? (path.StartsWith("//") && !path.StartsWith("///") ? 2 : 1) : 0
  comps = path.Split('/'); new = []
  foreach c in comps: if c is "" or ".": continue
                      if c != ".." or (initial_slashes == 0 and new is empty) or (new not empty and new.last == ".."): new.add(c)
                      else if new not empty: new.removeLast()
  path = join("/", new); if initial_slashes>0: path = new string('/', initial_slashes) + path
  return path == "" ? "." : path
  ```
* A URL without scheme (e.g. `"comicvine.gamespot.com/api"`) is treated by `urlsplit` as a *path* only; result
  `"comicvine.gamespot.com/api/"` which later fails at request time. Port: validate in the settings UI that the URL is
  absolute http(s) and show an error instead of silently accepting it.

### 4.2 `urljoin` usage

All endpoints are built with `urllib.parse.urljoin(api_url, "<relative>")` where `api_url` always ends with `/`
(guaranteed by `fix_url` / default `https://comicvine.gamespot.com/api/`). For these inputs RFC 3986 resolution
applies, so `new Uri(new Uri(apiUrl), relative)` is equivalent **as long as the base ends with "/"**.
Vectors: `testdata/talker-urljoin.json`.

### 4.3 `cleanup_html(string: str | None, remove_html_tables: bool = False) -> str`

Converts CV HTML descriptions to plain text with light Markdown-ish formatting. Used by **callers**, not by the talker:
`ComicVineTalker` stores the raw HTML in `GenericMetadata.description`; the HTML is cleaned when the metadata is
applied (`comictaggerlib` calls `talker_utils.cleanup_html(md.description, config.Sources__remove_html_tables)` in the
auto-tag / online-match code paths and the GUI "apply" path; see spec 07/08). The port should clean in one central
place (a `MetadataPostProcessor` invoked after every talker fetch) so no path forgets it.

Exact original algorithm:

1. `None` -> `""`.
2. If `"<"` not in string -> return string **unchanged** (entities such as `&amp;` are *not* decoded, no strip).
3. Parse with BeautifulSoup `html.parser` and collect `tables = soup.find_all("table")` (all tables, including nested ones, in document order).
4. Regex replacements on the *raw string*, each with `re.IGNORECASE`, applied in this order:
   1. `<br>|</li>` -> `"\n"` (note: `<br/>`, `<br />`, `<li class=..>` are NOT matched here; they are removed later as generic tags -> no newline!)
   2. `<li>` -> `"* "`
   3. `</p>` -> `"\n\n"`
   4. `<h([1-6])>` -> `"#" * n + " "`
   5. `</h[1-6]>` -> `"\n"`
5. Tables: `p = re.compile(r"<table[^<]*?>.*?</table>")` (**no IGNORECASE, no DOTALL**: `.` does not match `\n`, so a
   table spanning lines is not matched; `<TABLE>` is not matched; nested tables break the pairing).
   * `remove_html_tables == True`: `string = p.sub("", string)`; then remove the literal `"*List of covers and their creators:*"`.
   * else: `string = p.sub("{}", string)` (placeholder for later `str.format`).
6. Strip all other tags: `re.sub(r"<[^<]*?>", "", string)`.
7. Entity replacement (only these three, in this order): `"&nbsp;"`->`" "`, `"&amp;"`->`"&"`, `"&#039;"`->`"'"`.
   (`&quot;`, `&lt;`, `&gt;`, `&#39;`, `&rsquo;` etc. stay encoded.)
8. `newstring = newstring.strip()` (Python `str.strip()` strips all Unicode whitespace).
9. If not `remove_html_tables`: rebuild every table found in step 3 as text and fill the `{}` placeholders with
   `newstring.format(*table_strings)`:
   * For each table: `hdrs = [th.string.strip() for th in table.find_all("th")]`, `col_widths = [len(h) ...]`,
     `rows = [hdrs]` (**the header row is always the first row, even when empty**).
   * For each `tr` in `table.find_all("tr")`: `cols = [td.string.strip() for td in row.find_all("td")]`; widen
     `col_widths[i]` if `len(item) > col_widths[i]`; append `cols` if non-empty.
   * `fmtstr = "|" + "".join(f" {{:{w + 1}}}|" for w in col_widths)` -> each cell left-aligned, padded to `w+1`,
     preceded by one space and followed by `|`.
   * For each row (counter): `table_text += fmtstr.format(*row) + "\n"`; after row 0, if `len(hdrs) != 0`, add a
     separator line `"|" + "".join("-" * (w + 2) + "|" for w in col_widths) + "\n"`.
   * `table_strings.append(table_text + "\n")`.
   * Any exception (cell with nested tags -> `.string is None` -> `AttributeError`; table without `th` ->
     `col_widths[i]` `IndexError`; row with more cells than headers -> `IndexError` in `format`; literal `{`/`}` in
     the description -> `format` `KeyError`/`ValueError`/`IndexError`) is caught, logged
     ("table parse error") and then `newstring.replace("{}", "")` is called **without assigning the result** (BUG,
     see 9.x) - so the `{}` placeholders stay in the output.
10. Return `newstring`.

Port: see section 9 (bugs) and the vectors in `testdata/talker-cleanup_html.json`, which contain both
`original_output` (bit-exact Python result) and `expected_port` (the fixed behaviour the C# implementation must
produce). Where `original_differs_from_port == false` both are identical and the port must match exactly.
Recommended .NET library: **AngleSharp** (HTML5 parser) for table extraction and for the fixed implementation.

#### 4.3.1 Port algorithm (`HtmlDescriptionCleaner.Cleanup(string? html, bool removeTables)`)

Must reproduce every `expected_port` value in `talker-cleanup_html.json`.

```
if html is null            -> return ""
if !html.Contains('<')     -> return html                  // unchanged, entities NOT decoded (compat with original)
doc  = new HtmlParser().ParseDocument(html)                 // AngleSharp; decodes ALL entities once (&amp;#039; -> "&#039;")
out  = new LineWriter()                                      // StringBuilder + helpers below
Render(doc.Body, listDepth: 0, inListItem: false)
text = out.ToString()
text = Regex.Replace(text, "[ \t]+\n", "\n")                 // no trailing blanks on lines
text = Regex.Replace(text, "\n{3,}", "\n\n")                 // at most one empty line
return text.Trim()                                           // .NET Trim() == Python strip() for whitespace incl. U+00A0? -> NO, see note
```

LineWriter helpers: `AtLineStart` = buffer empty or ends with `'\n'`; `EnsureNewline()` = append `"\n"` unless
`AtLineStart`; `EnsureBlankLine()` = append `"\n"` until the buffer ends with `"\n\n"` (no-op on empty buffer).

`Render(node)` by node type / lower-cased tag name:

| node | output |
|---|---|
| text node | `t = Regex.Replace(node.Text, @"\s+", " ")` (.NET `\s` includes U+00A0, so `&nbsp;` becomes a normal space); if `AtLineStart` remove leading spaces; append |
| comment, `script`, `style`, `img`, `head` | nothing |
| `br` | `"\n"` |
| `p`, `div`, `section`, `article`, `blockquote`, `figure`, `figcaption`, `dl`, `dt`, `dd` | if `inListItem`: render children inline (no line breaks). else `EnsureNewline()`; children; then `p` -> `EnsureBlankLine()`, others -> `EnsureNewline()` |
| `h1`..`h6` | if removeTables and the heading's collapsed text matches `^\*?\s*list of covers and their creators:?\s*\*?$` (case-insensitive) -> nothing. else `EnsureNewline()`; `new string('#', n) + " "`; children; `"\n"` |
| `ul`, `ol` | `EnsureNewline()`; render each child with `listDepth + 1`; `EnsureNewline()` |
| `li` | `EnsureNewline()`; `new string(' ', 2 * (listDepth - 1)) + "* "`; children with `inListItem = true`; `EnsureNewline()` |
| `table` | removeTables -> nothing. else `EnsureNewline()`; `RenderTable`; `EnsureBlankLine()` |
| any other element (`a`, `b`, `i`, `em`, `strong`, `span`, ...) | children inline |

`RenderTable(table)` (only direct rows of this table, nested tables ignored):
* `headers` = text of every `th` cell of the table, `rows` = for every `tr` the list of its `td` cell texts, rows with
  zero `td` are skipped. Cell text = `Regex.Replace(cell.TextContent, @"\s+", " ").Trim()` (inline tags allowed).
* `cols = max(headers.Count, max(row.Count))`; missing cells are `""`; `w[i] = max length of column i` (header and cells).
* Line format: `"|" + concat(i => " " + cell.PadRight(w[i] + 1) + "|") + "\n"`.
* If `headers.Count > 0`: header line, then separator `"|" + concat(i => new string('-', w[i] + 2) + "|") + "\n"`.
  Without headers no header/separator line is written (the original wrote an empty header row or crashed).
* Then one line per data row.

With `removeTables == true` also drop a `p`/`em`/`strong`/`b`/`i` element whose collapsed trimmed text matches the
same "list of covers" regex (the old CV markup was `<p><em>List of covers and their creators:</em></p>`).

Note on `Trim()`: Python `str.strip()` strips Unicode whitespace; .NET `string.Trim()` also trims all `char.IsWhiteSpace`
characters (including U+00A0) -> equivalent.

---

## 5. SQLite metadata cache (`comictalker/comiccacher.py`)

### 5.1 Data types

```
Series(NamedTuple):  id: str, data: bytes             # data = UTF-8 JSON of the raw CV record (CVSeries)
Issue(NamedTuple):   id: str, series_id: str, data: bytes   # data = UTF-8 JSON of the raw CV record (CVIssue)
CacheResult(NamedTuple, Generic[T]): data: T, complete: bool
```

`complete` semantics: `True` = the record came from a *detail* endpoint (`volume/4050-{id}/`, `issue/4000-{id}/`) or
from the bulk `volumes/` endpoint and contains all fields needed; `False` = it came from a list/search endpoint with a
reduced `field_list` (e.g. issues from `issues/` never contain credits/characters).

The cache stores **raw talker JSON**, not `GenericMetadata`; mapping happens on every read. The port must keep that
(it lets a mapping bug fix take effect without clearing the cache). Note that the test suite stores `str` data in one
test (`json.dumps(x)` without `.encode`) - SQLite stores it as TEXT and Python returns `str`; `json.loads` accepts both.
Port: always store UTF-8 bytes (BLOB) or always TEXT; choose **TEXT** (JSON) for debuggability.

### 5.2 Files

* `<cache_folder>/comic_cache.db` (SQLite 3)
* `<cache_folder>/cache_version.txt` (UTF-8 text = application version string, e.g. `"1.6.0"`, no newline)

`cache_folder` = the talker's cache folder passed to the constructor = `user_cache_dir` from the settings
(`ComicTaggerPaths.user_cache_dir`). All talkers share the same DB; rows are separated by the `source` column (= talker id).

### 5.3 Constructor `ComicCacher(cache_folder, version)`

1. `db_file = cache_folder / "comic_cache.db"`, `version_file = cache_folder / "cache_version.txt"`.
2. Read `version_file` as bytes and decode UTF-8; any exception -> `data = ""`.
3. If `data != version` -> `clear_cache()` (delete DB + version file, then `create_cache_db()`).
4. `create_cache_db()` (again; harmless because all statements are `IF NOT EXISTS`).

=> **every application version change wipes the metadata cache** (intentional: the cached JSON shape may change).
The folder itself is *not* created here; callers create it (`App` creates `user_cache_dir`). If the folder is missing,
`open(version_file, "w")` raises `FileNotFoundError` -> talker construction fails. Port: `Directory.CreateDirectory`.

### 5.4 Schema (verbatim DDL)

```sql
CREATE TABLE IF NOT EXISTS SeriesSearchCache(
    timestamp DATE DEFAULT (datetime('now','localtime')),
    id          TEXT NOT NULL,
    source      TEXT NOT NULL,
    search_term TEXT,
    PRIMARY KEY (id, source, search_term));

CREATE TABLE IF NOT EXISTS Source(id TEXT NOT NULL, name TEXT NOT NULL, PRIMARY KEY (id));   -- never used

CREATE TABLE IF NOT EXISTS Series(
    timestamp DATE DEFAULT (datetime('now','localtime')),
    id       TEXT NOT NULL,
    source   TEXT NOT NULL,
    data     BLOB,
    complete BOOL,
    PRIMARY KEY (id, source));

CREATE TABLE IF NOT EXISTS Issues(
    timestamp DATE DEFAULT (datetime('now','localtime')),
    id        TEXT NOT NULL,
    source    TEXT NOT NULL,
    series_id TEXT,
    data      BLOB,
    complete  BOOL,
    PRIMARY KEY (id, source));
```

* `timestamp` is TEXT `"YYYY-MM-DD HH:MM:SS"` in **local time** (column declared DATE -> NUMERIC affinity, but the
  value is a non-numeric string so it is stored as TEXT).
* `complete` stored as INTEGER 0/1 (Python `bool` binds as int).
* There is **no index on `Issues.series_id`** -> `get_series_issues_info` is a full table scan. Port: add
  `CREATE INDEX IF NOT EXISTS IX_Issues_Series ON Issues(series_id, source)`.

### 5.5 Connection handling

`connect()`: if the calling thread differs from the thread that opened `self.db`, set `self.db = None` (the old
connection is **not closed** - leaked until GC). If `self.db is None`: open `sqlite3.connect(db_file)`,
`row_factory = sqlite3.Row`, `text_factory = str`, remember the thread. Every public method uses
`with self.connect() as con, contextlib.closing(con.cursor()) as cur:` -> the `with con` block **commits** on success and
**rolls back** on exception (it does not close). Default busy timeout of Python sqlite3 = 5 s.

`close()`: closes `self.db` if set.

Module-level: `sqlite3.register_adapter(datetime.datetime, isoformat)` and `register_converter("datetime", fromisoformat)`;
the converter is never used (no `detect_types`), the adapter is never used either (expiry passes `str(datetime)`).

Port: Microsoft.Data.Sqlite, one short-lived `SqliteConnection` per operation (pooling is built in), `PRAGMA journal_mode=WAL`
once at startup, `busy_timeout` 5000, all writes of one logical operation inside one transaction.

### 5.6 Expiry

```
a_week() = datetime.today() - timedelta(days=7)      # local time
a_year() = datetime.today() - timedelta(days=365)
expire_stale_records(cur, table, expiration):
    if "'" in table: raise ValueError("Single quotes not allowed in table names")
    cur.execute(f"DELETE FROM '{table}' WHERE timestamp  < ?", [str(expiration)])
```

`str(datetime)` = `"YYYY-MM-DD HH:MM:SS.ffffff"` (microseconds only if non-zero) -> compared **as strings** with
`"YYYY-MM-DD HH:MM:SS"`; lexicographic order is correct for this fixed-width format. Port: compute the cutoff as
`DateTime.Now.AddDays(-7).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)` (never culture-dependent
formatting!), or better switch the port's schema to UTC (`datetime('now')` + `DateTime.UtcNow`) - the port has its own
DB file, so it does not need to be compatible with an existing ComicTagger cache.

| Read method | expires before reading |
|---|---|
| `get_search_results(..., expire_stale=True)` | `SeriesSearchCache` older than 7 days **and** `Series` older than 365 days |
| `get_series_info(..., expire_stale=True)` | `Series` older than 365 days |
| `get_series_issues_info(..., expire_stale=True)` | `Issues` older than 365 days |
| `get_issue_info(..., expire_stale=True)` | `Issues` older than 365 days |

Expiry is a side effect of reads (a DELETE inside the read transaction). With `expire_stale=False` nothing is deleted.

### 5.7 `upsert(cur, tablename, data: dict)`

Builds an insert from the non-`None` items of `data`, in dict order:

```
keys      = "k1, k2, ..."           (only keys whose value is not None)
ins_slots = "?, ?, ..."
set_slots = "k1 = ?, k2 = ?, ..."
sql = f"INSERT OR REPLACE INTO {tablename} ({keys}) VALUES ({ins_slots})"
if not data.get("complete", True):
    sql += f" ON CONFLICT DO UPDATE SET {set_slots} WHERE complete != ?"
    vals = vals + vals + [True]
execute(sql, vals)
```

Verified behaviour (SQLite 3.50, see bug list for older SQLite):

| existing row | new `complete` | result |
|---|---|---|
| none | any | row inserted, `timestamp` = now |
| complete=0 | False | `DO UPDATE` path: all given columns overwritten, **`timestamp` NOT refreshed** |
| complete=0 | True | `INSERT OR REPLACE`: row deleted and re-inserted, `timestamp` = now |
| complete=1 | False | `DO UPDATE ... WHERE complete != 1` -> **nothing changes** (complete data is never downgraded) |
| complete=1 | True | replaced, `timestamp` = now |

Table names used: `"series"` and `"issues"` (SQLite identifiers are case-insensitive -> `Series`, `Issues`).

Port SQL (explicit, no dynamic SQL):

```sql
-- complete = true
INSERT INTO Series(id, source, data, complete, timestamp) VALUES($id,$src,$data,1,$now)
  ON CONFLICT(id, source) DO UPDATE SET data=excluded.data, complete=1, timestamp=excluded.timestamp;
-- complete = false
INSERT INTO Series(id, source, data, complete, timestamp) VALUES($id,$src,$data,0,$now)
  ON CONFLICT(id, source) DO UPDATE SET data=excluded.data, timestamp=excluded.timestamp WHERE Series.complete = 0;
```
(same for `Issues` with `series_id`). Refreshing the timestamp on incomplete updates is a deliberate fix (5.7 row 2).

### 5.8 Public methods

| method | behaviour |
|---|---|
| `add_search_results(source, search_term, series_list: list[Series], complete: bool)` | one transaction: `DELETE FROM SeriesSearchCache WHERE search_term = ? AND source = ?` with `search_term.casefold()`; for each series: `INSERT INTO SeriesSearchCache (source, search_term, id) VALUES(?, ?, ?)` (casefolded term) and `upsert("series", {id, source, data, complete})`. Duplicate ids in `series_list` -> `sqlite3.IntegrityError` (PK violation) -> whole transaction rolled back, exception propagates (see bugs). |
| `add_series_info(source, series: Series, complete)` | `upsert("series", {id, source, data, complete})` |
| `add_issues_info(source, issues: list[Issue], complete)` | for each: `upsert("issues", {id, series_id, data, source, complete})` |
| `get_search_results(source, search_term, expire_stale=True) -> list[CacheResult[Series]]` | (expire) then `SELECT * FROM SeriesSearchCache INNER JOIN Series on SeriesSearchCache.id=Series.id AND SeriesSearchCache.source=Series.source WHERE search_term=? AND SeriesSearchCache.source=?` with casefolded term; result `CacheResult(Series(id=row["id"], data=row["data"]), row["complete"])`. **No ORDER BY** -> order is whatever SQLite returns; the planner scans `Series` (rowid order) and probes `SeriesSearchCache` by PK, so results come back in `Series` insertion order (verified), which differs from CV relevance order whenever a series row existed before the search or was re-inserted by `INSERT OR REPLACE` (new rowid). `SELECT *` yields duplicate column names (`timestamp`, `id`, `source`); `row["id"]` returns the first one (identical value). |
| `get_series_info(series_id, source, expire_stale=True) -> CacheResult[Series] | None` | (expire) `SELECT * FROM Series WHERE id=? AND source=?` |
| `get_series_issues_info(series_id, source, expire_stale=True) -> list[CacheResult[Issue]]` | (expire) `SELECT * FROM Issues WHERE series_id=? AND source=?` (no ORDER BY) |
| `get_issue_info(issue_id, source, expire_stale=True) -> CacheResult[Issue] | None` | (expire) `SELECT * FROM Issues WHERE id=? AND source=?` |
| `clear_cache()` | close (errors ignored), delete DB file (errors ignored), delete version file (errors ignored), `create_cache_db()` |

`row["complete"]` is returned as int 0/1 (or `None` if NULL) - Python truthiness is used by callers. Port: `bool`
(`NULL` -> false).

Casefold pitfall: Python `str.casefold()` is full Unicode case folding (`"Straße".casefold() == "strasse"`); .NET
`ToLowerInvariant()` is *not* the same (`"straße"`). For the port use a helper `CaseFold(string)` = `ToLowerInvariant()`
after replacing `ß`->`ss` and the few other full-folding expansions, **or** simply define the port's cache key as
`ToLowerInvariant()` (the port has its own DB, compatibility with Python keys is not required; only consistency matters).

Test vectors: `testdata/talker-cache-cases.json` (from `tests/comiccacher_test.py`).

### 5.9 Port design for the cache

* `IComicCache` singleton (thread-safe because each call opens its own pooled connection).
* DB path: `<CacheRoot>/comic_cache.db`; `CacheRoot` from app configuration (not under any library root).
* Schema version table instead of `cache_version.txt`: `PRAGMA user_version` = schema version constant; on mismatch drop &
  recreate tables. Clearing on *every app version* is unnecessary churn but harmless; keep it configurable.
* Make TTLs configurable (`SearchTtl = 7 days`, `SeriesTtl`, `IssueTtl`); see bug list for why `SeriesTtl = 365 days`
  is too long for ongoing series (recommend 7 days for incomplete-able data, keep 365 days for issue details).
* Expire in a background `IHostedService` once per hour instead of on every read (reads become pure SELECTs).
* "Clear cache" admin action: delete rows in one transaction (no file deletion while connections may be open; on
  Windows a file in use cannot be deleted - the original silently fails there).

---

## 6. Rate limiting (vendored `pyrate_limiter`, patched)

### 6.1 Configuration in `comicvine.py` (module globals, shared by all talker instances in the process)

```python
# https://comicvine.gamespot.com/forums/api-developers-2334/api-rate-limiting-1746419/
# "Space out your requests so AT LEAST one second passes between each and you can make requests all day."
custom_limiter  = Limiter(RequestRate(10, 10), RequestRate(200, 1 * 60 * 60))   # personal API key
default_limiter = Limiter(RequestRate(1, 10),  RequestRate(100, 1 * 60 * 60))   # built-in shared default key
```

`RequestRate(limit, interval_seconds)`. Meaning: personal key = max 10 requests in any 10 s window and max 200 per
hour **per rate-limit key** (= per CV resource, see 7.5); default key = max 1 request per 10 s and 100 per hour for
*all* requests (single key `"cv"`). Rates must be given in strictly increasing order of limit and interval (else
`InvalidParams`).

### 6.2 Algorithm (`Limiter.try_acquire(*identities)`, sliding log)

* One bucket per identity (FIFO queue of timestamps, `maxsize = last rate's limit`, i.e. 200 / 100).
* `now = round(monotonic(), 3)`.
* For each rate (in order), for each identity:
  * `volume = bucket.size()`; if `volume < rate.limit` -> this rate is fine, continue.
  * `item_count, remaining_time = bucket.inspect_expired_items(now - rate.interval)`: walk the items oldest->newest; at the
    first item `t > now - interval`: `item_count = volume - index` (= number of items inside the window),
    `remaining_time = round(t - (now - interval), 3)` (= seconds until that oldest in-window item leaves the window).
  * If `item_count >= rate.limit` -> raise `BucketFullException(identity, rate, remaining_time)`.
  * If this is the last (largest) rate: drop the expired items (`bucket.get(volume - item_count)`).
* If nothing raised: append `now` to every identity's bucket.

Note: `MemoryQueueBucket.lock_acquire()` is a no-op, so check-then-put is not atomic across threads (two threads may both
pass). Port must lock per bucket.

### 6.3 Waiting (`LimitContextDecorator.delayed_acquire`, used via `with limiter.ratelimit(key, delay=True, on_rate_limit=cb)`)

```
loop:
    try try_acquire() -> success: break
    except BucketFullException as err:
        full = delay = float(err.remaining_time)        # max_delay = 0 -> never re-raise when delay=True
    if cb:
        if cb.interval > 0 and delay > cb.interval: delay = cb.interval
        cb.callback(full, delay)
    log warning "Rate limit reached; %.0f seconds remaining before next request. Sleeping for %.0f seconds"
    time.sleep(delay)
```

`Limiter.ratelimit(... on_rate_limit=cb)` passes `self.on_rate_limit or on_rate_limit` (the limiter-level callback, which
CV never sets, would win). The context manager's `__exit__` does nothing (the slot is consumed at *entry*, i.e. at
request start, not at response).

### 6.4 Port design

```csharp
public sealed class SlidingWindowRateLimiter {               // one instance per (apiKeyKind) - registered as singleton
    public SlidingWindowRateLimiter(params (int Limit, TimeSpan Interval)[] rates);
    public async Task AcquireAsync(string key, IProgress<RateLimitWait>? progress, TimeSpan? reportInterval, CancellationToken ct);
}
```
* Per key: `Queue<long>` of `Stopwatch.GetTimestamp()` values + `SemaphoreSlim(1,1)` (or `lock` around check+enqueue).
* Same check algorithm as 6.2; when full compute `remaining` and `await Task.Delay(min(remaining, reportInterval ?? remaining), ct)`; report via progress before each delay.
* Two singleton instances: `Default` (1/10 s, 100/h) and `Custom` (10/10 s, 200/h). Select by "is the configured key the
  default key". Because the web app is multi-user, all users share the limiter (the CV quota is per API key) - this is
  the desired behaviour; a long wait for one user must be visible in that user's UI (progress) and cancellable.
* `System.Threading.RateLimiting.SlidingWindowRateLimiter` from .NET is *segment based* and not equivalent (it cannot
  report "seconds until next slot" per key); use the custom implementation above (≈80 lines) and unit-test it with a
  fake `TimeProvider` (.NET 8+ `TimeProvider` + `Microsoft.Extensions.TimeProvider.Testing.FakeTimeProvider`).

---

## 7. `ComicVineTalker` (`comictalker/talkers/comicvine.py`)

### 7.1 Constants and class attributes (verbatim)

```python
TWITTER_TOO_MANY_REQUESTS = 420

class CVTypeID(StrEnum):
    Volume = "4050"  # CV uses volume to mean series
    Issue = "4000"

name    = "Comic Vine"
id      = "comicvine"
website = "https://comicvine.gamespot.com"
logo_url    = f"{website}/a/bundles/comicvinesite/images/logo.png"
attribution = f"Metadata provided by <a href='{website}'>{name}</a>"
about = (f"<a href='{website}'>{name}</a> has the largest collection of comic book data available through "
         f"its public facing API. "
         f"<p>NOTE: Using the default API key will severely limit access times. A personal API "
         f"key will allow for a <b>10 times increase</b> in online search speed. See the "
         "<a href='https://github.com/comictagger/comictagger/wiki/UserGuide#comic-vine'>Wiki page</a> for "
         "more information.</p>")

default_api_url = api_url = "https://comicvine.gamespot.com/api/"          # f"{website}/api/"
default_api_key = api_key = "27431e6787042105bd3e47e169a624521f89f3a4"     # shared ComicTagger key
use_series_start_as_volume = False
total_requests_made = DefaultDict(default=lambda x: 0)   # per rate-limit key, debug logging only
custom_url_parameters = {}
limiter = default_limiter
```

Port: the default API key belongs to the ComicTagger project; the port must **not** ship it. Require the admin to
configure a personal key (settings page with a link to `https://comicvine.gamespot.com/api/`). Keep the
"default key" code path (slow limiter) only for a key configured as "shared".

Other CV type ids (not used by the original, useful for the port when parsing `api_detail_url`s): 4005 character,
4010 publisher, 4015 concept, 4020 location, 4040 person, 4045 story arc, 4055 object, 4060 team.

### 7.2 Settings (`register_settings`, `parse_settings`)

| CLI flag | settngs key | default | display name | help |
|---|---|---|---|---|
| `--cv-use-series-start-as-volume` / `--no-cv-use-series-start-as-volume` (BooleanOptionalAction) | `cv_use_series_start_as_volume` | `False` | "Use series start as volume" | "Use the series start year as the volume number" |
| `--comicvine-key` | `comicvine_key` | unset (`None`) | "API Key" | `f"Use the given Comic Vine API Key. (default: {default_api_key})"` |
| `--comicvine-url` | `comicvine_url` | unset (`None`) | "API URL" | `f"Use the given Comic Vine URL. (default: {default_api_url})"` |
| `--comicvine-custom-parameters` | `comicvine_custom_parameters` | unset (`None`) | "Custom URL Parameters" | "Custom url parameters to add to the url, must already be url encoded. (eg. refresh_cache=true)" |

"The default needs to be unset or None. This allows this setting to be unset with the empty string, allowing the default to change."

`parse_settings(settings)`:
1. `settings = super().parse_settings(settings)` (key/url handling, see 3.3).
2. `self.use_series_start_as_volume = settings["cv_use_series_start_as_volume"]`.
3. `self.custom_url_parameters = dict(parse_qsl(settings["comicvine_custom_parameters"]))` - `parse_qsl(None)` -> `[]`;
   blank values are dropped (`keep_blank_values=False`), `+` and `%xx` are decoded, duplicate keys -> last wins.
4. `self.limiter = default_limiter if self.api_key == self.default_api_key else custom_limiter`.
5. Return settings.

### 7.3 `check_status(settings) -> (str, bool)`

```
url = fix_url(settings["comicvine_url"]) or default_api_url
try:
    test_url = urljoin(url, "team/1/")
    total_requests_made[test_url] += 1
    cv_response = GET test_url, headers={"user-agent": "comictagger/" + version},
                  params={"api_key": settings["comicvine_key"] or default_api_key, "format": "json"}, timeout=10
                  .json()
    # Bogus request, but if the key is wrong, you get error 100: "Invalid API Key"
    if cv_response["status_code"] != 100: return ("The API key is valid", True)
    else:                                  return ("The API key is INVALID!", False)
except Exception:
    return ("Failed to connect to the URL!", False)
```
No rate limiter, no custom parameters, no cache, no HTTP status check (CV answers invalid keys with HTTP 401 and a JSON
body containing `status_code: 100`; `.json()` works regardless of HTTP status).

Port: `status_code == 1` -> valid; `100` -> "The API key is INVALID!"; `107` -> "Rate limit exceeded, the key could not be
verified"; anything else / non-JSON / network error -> "Failed to connect to the URL!" (+ detail). Use the rate limiter.

### 7.4 HTTP layer

#### `_get_url_content(url, params, on_rate_limit=None) -> Any` (parsed JSON)

```
limit_counter = 0
final_params = custom_url_parameters.copy(); final_params.update(params)    # request params win over custom ones
for tries in 1..4:
    try:
        ratelimit_key = _get_ratelimit_key(url)
        with limiter.ratelimit(ratelimit_key, delay=True, on_rate_limit=on_rate_limit):   # may sleep (6.3)
            log "Requesting: %s?%s" (params without api_key, urlencoded)
            total_requests_made[ratelimit_key] += 1
            resp = GET url, params=final_params, headers={"user-agent": "comictagger/" + version}, timeout=60
        if resp.status_code == 200:            return resp.json()
        elif status in (500, 502, 503):        log "Try #%d: %d"   -> next iteration immediately (no back-off)
        elif status in (429, 420):
            log info "%s rate limit encountered. Waiting for 10 seconds"; time.sleep(10)
            limit_counter += 1
            if limit_counter > 3:
                raise TalkerNetworkError(name, 3, "Rate Limit Error: Check your current API usage limit at https://comicvine.gamespot.com/api/")
        else:
            log error "Unknown status code: %d, %s"; break
    except requests.exceptions.Timeout:            if tries > 3: raise TalkerNetworkError(name, 4)        # else retry
    except requests.exceptions.RequestException as e: raise TalkerNetworkError(name, 0, str(e))
    except json.JSONDecodeError:                   raise TalkerDataError(name, 2, "ComicVine did not provide json")
    except TalkerError as e:                       raise e
    except Exception as e:                         raise TalkerNetworkError(name, 5, str(e))
raise TalkerNetworkError(name, 5, "Unknown error occurred")
```

Observed consequences (all reproduced in the bug list):
* 4 attempts total. `limit_counter > 3` can only trigger on the 4th attempt, so 4x 429 -> sub_code 3; mixed 5xx/429 -> "Unknown error occurred" (sub 5).
* Any other status (400, 401 invalid key, 404, 403 blocked UA ...) -> `break` -> "Unknown error occurred" (sub 5); the JSON error body (`status_code` 100 "Invalid API Key", 101 "Object Not Found") is never read.
* `requests.exceptions.JSONDecodeError` derives from `RequestException`, so a 200 with HTML body is reported as a *network* error (sub 0) and the `TalkerDataError` branch is dead code.
* `str(e)` of a `ConnectionError` contains the request URL including `api_key=...` -> the key ends up in the exception text shown in the UI/logs.

#### `_get_cv_content(url, params, *, on_rate_limit) -> CVResult`

Calls `_get_url_content`; if `cv_response["status_code"] != 1`: log debug "%s query failed with error #%s:  [%s]." and
raise `TalkerNetworkError(name, 0, f"{status_code}: {error}")`. Returns the whole envelope.

CV response envelope (`CVResult`):

| key | type | notes |
|---|---|---|
| `error` | str | `"OK"` on success |
| `limit` | int | page size applied |
| `offset` | int | |
| `number_of_page_results` | int | |
| `number_of_total_results` | int | |
| `status_code` | int | 1 OK; 100 Invalid API Key; 101 Object Not Found; 102 Error in URL Format; 103 'jsonp' format requires a 'json_callback' argument; 104 Filter Error; 105 Subscriber only video is for subscribers only; 107 Rate limit exceeded |
| `results` | object (detail endpoints) or array (list/search endpoints); `[]` on 101 | |
| `version` | str | `"1.0"` |

#### Port HTTP client (`ComicVineClient`)

* `IHttpClientFactory` typed client, `BaseAddress = ApiUrl` (always ends with `/`), `Timeout` 60 s (10 s for status check),
  header `User-Agent: ComicBaeqqer/<version>` (CV blocks generic user agents; keep it unique).
* Query building: `api_key`, `format=json`, then endpoint params; values escaped with `Uri.EscapeDataString`
  (CV accepts `%7C`/`%3A`/`%2C` for `|`, `:`, `,` as produced by Python `urlencode`; spaces become `%20` instead of `+`, also accepted).
* Retry policy: attempts = 4; 500/502/503/504 and `HttpRequestException`/timeouts -> exponential back-off (1 s, 2 s, 4 s);
  429/420 -> wait `Retry-After` header if present else 10 s, through the rate limiter's progress reporting; 401 or body
  `status_code == 100` -> `TalkerNetworkException(ApiKey)` immediately (no retry); body `status_code == 107` -> treat like 429;
  101 -> `TalkerDataException(Missing)` (callers that look up by id convert to "not found"/empty result).
* Always try to parse the JSON body for non-200 responses to extract `status_code`/`error`.
* Never put the API key in exception messages or logs (redact `api_key=[^&]*` in any URL string).
* Honour `CancellationToken` everywhere (Blazor circuit disposal must stop running searches).
* `Microsoft.Extensions.Http.Resilience` (Polly v8) can implement the retry; the custom limiter must run *inside* each attempt.

### 7.5 `_get_ratelimit_key(url) -> str`

```
if api_key == default_api_key: return "cv"
key = url.removeprefix(api_url)
for x in CVTypeID:                 # "4050", then "4000"
    key = key.partition(f"/{x}-")[0]
return key
```
=> `search/`, `issues/`, `volumes/`, `volume`, `issue`, `team/1/`. Vectors: `testdata/talker-ratelimit-keys.json`.

### 7.6 Endpoints used (exact)

All requests: `GET`, query `api_key=<key>&format=json` + endpoint parameters + custom parameters (lowest priority).

| purpose | relative URL (joined to api_url) | parameters |
|---|---|---|
| status check | `team/1/` | (only api_key, format) |
| series search | `search/` | `resources=volume`, `query=<search name>`, `field_list=volume,name,id,start_year,publisher,image,description,count_of_issues,aliases,site_detail_url`, `page=<1..>`, `limit=100` |
| series detail | `volume/4050-{series_id}/` | - |
| bulk series | `volumes/` | `filter=id:{id1}|{id2}|...` (<= 100 ids) |
| issue detail | `issue/4000-{issue_id}/` | - |
| bulk issues | `issues/` | `filter=id:{id1}|{id2}|...` (<= 100 ids) |
| issues of a series | `issues/` | `filter=volume:{series_id}`, `offset=<0..>` |
| issue by number | `issues/` | `field_list=id,volume,issue_number,name,image,cover_date,site_detail_url,description,aliases,associated_images`, `filter=volume:{id1}|{id2}...,issue_number:{n}[,cover_date:{Y}-1-1|{Y+1}-12-31]`, `offset=<0..>` (first request has no offset) |

Paging rules:
* `search/` is paged by `page` (1-based) with `limit=100`.
* `issues/` is paged by `offset`: `offset += number_of_page_results` of the previous response (CV default page size 100).
* `volumes/`, `issues/` with `filter=id:` are *not* paged: ids are sent in chunks of <= 100 (CV max page size), see 7.11.

### 7.7 `search_for_series(series_name, callback=None, refresh_cache=False, literal=False, series_match_thresh=90, *, on_rate_limit=None) -> list[ComicSeries]`

1. `search_series_name = utils.sanitize_title(series_name, basic=literal)`; if `literal`: `search_series_name = series_name` (raw).
   `sanitize_title` (comicapi.utils, spec 03): NFKD + casefold, remove `'` and `"`; non-basic additionally keeps only
   Unicode categories L/Z/N/P, replaces every P (punctuation) char with `-`, removes articles
   (`& a am an and as at be but by for if is issue it it's its itself of or so the with`) and strips.
2. Log info "%s searching: %s".
3. If not `refresh_cache` and not `literal`: `cached = cache.get_search_results("comicvine", series_name)` (**raw** name as
   key, casefolded by the cache). If non-empty -> return `_format_search_results([json.loads(x.data.data) for x in cached])`.
4. Request page 1 (`search/`, params of 7.6) via `_get_cv_content`.
5. `current = number_of_page_results`, `total = min(number_of_total_results, 500)` (max 5 pages);
   `search_results = list(results)`; `page = 1`; `callback(current, total)` if given (else debug log "Found %s of %s results").
6. `while current < total`:
   * if not `literal`: if **any** record of the *last fetched page* fails
     `utils.titles_match(search_series_name, record["name"], series_match_thresh)` -> stop (results are relevance sorted).
     `titles_match` sanitizes both strings again and compares `difflib.SequenceMatcher` ratios
     (`real_quick_ratio`, `quick_ratio`, `ratio`, each must be `>= threshold/100`).
   * `page += 1`, request again with `page`, extend results, `current += number_of_page_results`, `callback(current, total)`.
7. `formatted = _format_search_results(search_results)` (= `_format_series` for each record, order preserved).
8. `cache.add_search_results("comicvine", series_name, [Series(str(x["id"]), json.dumps(x).encode()) ...], complete=False)`
   (also for literal searches).
9. Return `formatted`.

Port notes: CV relevance order must be preserved (the port's cache must store a `rank` column and `ORDER BY rank`);
de-duplicate ids across pages (keep first); stop when a page returns 0 results; the cache key should include
`literal` (`"L:" + name` vs `"S:" + name`) - see bugs.

### 7.8 `fetch_comic_data(issue_id=None, series_id=None, issue_number="", on_rate_limit=None) -> GenericMetadata`

```
if issue_id:                        return _fetch_issue_data_by_issue_id(issue_id)
elif issue_number and series_id:    return _fetch_issue_data(int(series_id), issue_number)
return GenericMetadata()
```

#### `_fetch_issue_data(series_id: int, issue_number: str) -> GenericMetadata`

1. `issues = _fetch_issues_in_series(str(series_id))` -> list of `(GenericMetadata, complete)`.
2. For each record (in list order): if `IssueString(issue_number).as_string()` is empty -> `issue_number = "1"`;
   if `IssueString(record.md.issue).as_string().casefold() == IssueString(issue_number).as_string().casefold()` -> take it, break.
   (Empty issue number means "#1": vector `(23437, "") -> cv_md`.)
3. If found and `not md.is_empty and complete` -> return it (cache had the full record).
4. If found (`issue_id is not None`) -> return `_fetch_issue_data_by_issue_id(md.issue_id)`.
5. Else -> `GenericMetadata()` (vector `(23437, "0") -> empty`).

#### `_fetch_issue_data_by_issue_id(issue_id) -> GenericMetadata`

1. `cached = cache.get_issue_info(issue_id, "comicvine")` (expires Issues > 1 year).
2. If cached and `cached.complete` -> `_map_comic_issue_to_metadata(json.loads(cached.data.data), _fetch_series_data(int(cached.data.series_id)))`.
3. Else request `issue/4000-{issue_id}/`; `issue = results`;
   `cache.add_issues_info("comicvine", [Issue(str(issue["id"]), str(issue["volume"]["id"]), json.dumps(issue).encode())], complete=True)`.
4. Return `_map_comic_issue_to_metadata(issue, _fetch_series_data(int(issue["volume"]["id"])))`.

Request count for an uncached issue: 2 (issue detail + volume detail).

### 7.9 Series fetching

#### `fetch_series(series_id: str) -> ComicSeries` = `_fetch_series_data(int(series_id))[0]`

#### `_fetch_series_data(series_id: int) -> (ComicSeries, bool)`

1. `cached = cache.get_series_info(str(series_id), "comicvine")` (expires Series > 1 year).
2. If cached and complete -> `(_format_series(json.loads(cached.data.data)), cached.complete)`.
3. Else request `volume/4050-{series_id}/`; `results = response["results"]`; if truthy ->
   `cache.add_series_info("comicvine", Series(str(results["id"]), json.dumps(results).encode()), complete=True)`.
4. Return `(_format_series(results), True)` (falsy `results` -> `KeyError` in `_format_series`).

#### `_fetch_series(series_ids: list[int]) -> list[(ComicSeries, bool)]` (bulk)

1. For each id: cached complete -> append `(_format_series(data), complete)`; else add `str(id)` to `needed`.
2. If nothing needed -> return cached list.
3. `while needed`: `flt, used = _get_id_list(list(needed))` -> request `volumes/` with `filter=flt`; extend
   `series_results`; `retrieved = {str(x["id"]) for x in series_results}`; `used -= retrieved` (log missing ids
   "%s series ids %r do not exist anymore"); `needed = needed - retrieved - used`; upsert **all** `series_results` with complete=True.
4. Append `(_format_series(s), True)` for every fetched series; return (cached first, then fetched; **not** in input order).

`_get_id_list(needed: list[str]) -> (str, set[str])`: `used = set(needed[:min(len(needed), 100)])`;
`flt = "id:" + "|".join(used)` (set iteration order = arbitrary but irrelevant).

### 7.10 `fetch_issues_in_series(series_id: str) -> list[GenericMetadata]` / `_fetch_issues_in_series`

1. `cached = cache.get_series_issues_info(series_id, "comicvine")` (expires Issues > 1 year).
2. `series = _fetch_series_data(int(series_id))[0]`.
3. Debug log uses `series.count_of_issues - len(cached)` (TypeError if `count_of_issues is None`).
4. If `len(cached) == series.count_of_issues` -> return `[(_map(json.loads(x.data.data), series), x.complete) ...]` (DB order).
5. Else page through `issues/` with `filter=volume:{series_id}` and `offset` (7.6), collecting all results.
6. Map each issue with `_fetch_series_data(x["volume"]["id"])[0]` (normally cached -> 0 requests).
7. `cache.add_issues_info("comicvine", [Issue(str(x["id"]), series_id, json.dumps(x).encode()) ...], complete=False)`
   (the list endpoint does not return credits).
8. Return `[(md, False) ...]` in CV order.

`fetch_issues_in_series` returns only the `GenericMetadata` parts. The GUI filters out entries with `issue_id is None`.

### 7.11 `fetch_issues_by_series_issue_num_and_year(series_id_list, issue_number, year, on_rate_limit=None) -> list[GenericMetadata]`

Used by the issue identifier with the candidate series ids after series filtering.

1. `cached_results = []`, `needed_volumes = set()`.
2. For each `series_id` in `series_id_list`:
   * `series = cache.get_series_info(series_id, "comicvine", expire_stale=False)`; `issues = []`;
     `cvseries = {"id": int(series_id), "count_of_issues": -1}`.
   * If cached: `cvseries = json.loads(series.data.data)`; `issues = cache.get_series_issues_info(series_id, "comicvine", expire_stale=True)`.
   * For each cached issue: `cvissue = json.loads(...)`; if `cvissue.get("issue_number") == issue_number` (**exact string
     equality**, no IssueString normalisation): `comicseries = _fetch_series([int(cvissue["volume"]["id"])])[0][0]`;
     append `_map_comic_issue_to_metadata(cvissue, comicseries)`; `issue_found = True`; break.
   * If `not issues` -> `needed_volumes.add(int(series_id))`.
   * If not found and `cvseries.get("count_of_issues") != len(issues)` -> `needed_volumes.add(int(series_id))`
     ("we don't have all issues, so we don't know whether it exists").
3. If nothing needed -> return `cached_results` (negative caching: a cached complete issue list without the number => `[]`).
4. Build filter: `"volume:" + "|".join(ids) + f",issue_number:{issue_number}"`; if `utils.xlate_int(year)` is not None:
   `+ f",cover_date:{y}-1-1|{y + 1}-12-31"` (note: two-year window, unpadded month/day).
5. Request `issues/` with `field_list` of 7.6 and the filter; page with `offset` while `current < total`.
6. `cache.add_issues_info(..., [Issue(str(x["id"]), str(x["volume"]["id"]), json) ...], complete=False)`.
7. Result = `[_map(x, _fetch_series_data(x["volume"]["id"])[0]) for x in fetched] + cached_results`.

Unit-test expectations (`tests/comicvinetalker_test.py`): first call with `([23437], "1", None)` makes exactly 2 HTTP
requests (issues list + volume detail); the second identical call makes 0 more; a call with issue `"2"` also makes 0
(negative caching because the cached series says `count_of_issues == 1` and 1 issue is cached).

### 7.12 `fetch_comics(*, issue_ids: list[str], on_rate_limit=None) -> list[GenericMetadata]` (bulk, used by quick-tag)

1. `needed = set(issue_ids)`; `cached_issues = [get_issue_info(id) for id in issue_ids if not None]` (expires); remove their ids from `needed`.
2. For each cached issue (complete or not!): `issue = json.loads(...)`; `series = issue["volume"]` (the small embedded
   volume object); if the series is cached **complete** -> use the full series JSON. Append `_map(issue, _format_series(series))`.
3. If nothing needed -> return.
4. `while needed`: `flt, used = _get_id_list(list(needed))`; request `issues/` with `filter=flt` (no field_list); extend
   `issue_results`; `retrieved = {str(x["id"]) for x in this page}`; `used -= retrieved` (log missing);
   `needed = needed - retrieved - used`; upsert **all** `issue_results` so far with complete=False ("The /issues/ endpoint
   never provides credits"); upsert `Series(str(issue["volume"]["id"]), json.dumps(issue["volume"]))` complete=False
   where `issue` is **the loop variable left over from the previous for-loop** (see bugs).
5. For each fetched issue: series = embedded volume, replaced by the cached complete series if present; append mapped md.
6. Return (cached first, then fetched).

Note: when only the embedded volume object is available, the mapped metadata has `publisher=None`, `issue_count=None`,
`series_aliases=set()` (embedded volume has only `api_detail_url,id,name,site_detail_url`).

### 7.13 Mapping CV JSON -> `ComicSeries` (`_format_series(record: CVSeries)`)

| ComicSeries field | value |
|---|---|
| `id` | `str(record["id"])` |
| `name` | `record["name"]` |
| `aliases` | `set(utils.split(record.get("aliases") or "", "\n"))` (split on `\n`, each item stripped, empty items dropped) |
| `count_of_issues` | `record.get("count_of_issues")` (may be None) |
| `count_of_volumes` | `None` |
| `description` | `record.get("description", "")` (raw HTML, may be None when CV sends null) |
| `image_url` | `""` if `record.get("image") is None` else `record["image"].get("super_url", "")` |
| `publisher` | `""` if `record.get("publisher") is None` else `record["publisher"].get("name", "")` |
| `start_year` | `utils.xlate_int(record.get("start_year", ""))` |
| `format` | `None` |
| `web_links` | `[parse_url(site_detail_url)]` if `utils.xlate(site_detail_url)` is truthy and parsable, else `[]` |

`utils.xlate_int(x)` (comicapi): `None`/blank -> None; int/float -> int; otherwise **keeps only the characters
`0-9` and `.`** of `str(x)` and parses as float -> int (`"2007"`->2007, `"c. 2007"`->0 (".2007"), `"2007-2008"`->20072008,
`"1.2.3"`->None). Port: for CV `start_year` use a strict parse: first `\d{4}` match, else null.

### 7.14 Mapping CV issue -> `GenericMetadata` (`_map_comic_issue_to_metadata(issue: CVIssue, series: ComicSeries)`)

| GenericMetadata field | value |
|---|---|
| `data_origin` | `MetadataOrigin("comicvine", "Comic Vine")` |
| `issue_id` | `utils.xlate(issue.get("id"))` -> `"140529"` |
| `series_id` | `series.id` |
| `title_aliases` | `set(utils.split(issue.get("aliases"), "\n"))` |
| `publisher` | `utils.xlate(series.publisher)` (`""` -> None) |
| `description` | `issue.get("description")` - **raw CV HTML**, cleaned later by `md.prepare_metadata` (4.3) |
| `issue` | `utils.xlate(IssueString(issue.get("issue_number")).as_string())` (normalised: `"001"`->`"1"`, `"1.00"`->`"1"`, None -> None) |
| `issue_count` | `utils.xlate_int(series.count_of_issues)` |
| `format` | `utils.xlate(series.format)` (always None for CV) |
| `volume_count` | `utils.xlate_int(series.count_of_volumes)` (always None) |
| `title` | `utils.xlate(issue.get("name"))` |
| `series` | `utils.xlate(series.name)` |
| `series_aliases` | `series.aliases` (same set object!) |
| `web_links` | `[parse_url(site_detail_url)]` if non-blank and parsable |
| `_cover_image` | if `issue.get("image") is not None`: `ImageHash(URL=image.get("super_url", ""), Hash=0, Kind="")` |
| `_alternate_images` | for each `associated_images[]`: `ImageHash(URL=alt["original_url"], Hash=0, Kind="")` |
| `characters` | set of `character_credits[].name` |
| `locations` | set of `location_credits[].name` |
| `teams` | set of `team_credits[].name` |
| `story_arcs` | list of `story_arc_credits[].name` (order kept, duplicates kept) |
| `credits` | for each `person_credits[]`: for each `role` in `utils.split(person.get("role", ""), ",")`: `md.add_credit(person["name"], role.title(), primary=False)` |
| `volume` | `utils.xlate_int(issue.get("volume"))` -> the volume is a *dict*, so this is effectively always None (see bugs); if `use_series_start_as_volume`: `series.start_year` |
| `day, month, year` | if `issue.get("cover_date")`: `utils.parse_date_str(cover_date)` (split on `-`, `xlate_int` each of year, month, day); `elif series.start_year`: `year = xlate_int(series.start_year)` |
| (not mapped) | `concept_credits`, `object_credits`, `store_date`, `deck`, `first_appearance_*`, `has_staff_review`, `date_added`, `date_last_updated` |

`md.add_credit(person, role, primary)` (comicapi): ignores empty person; de-duplicates by
`(norm_fold(person), norm_fold(role))` where `norm_fold = NFKD + casefold`, merging `primary` with OR; otherwise appends.

**Role title-casing** (`role.title()`): Python `str.title()` uppercases the first cased character after every
non-cased character and lower-cases the rest: `"co-writer"`->`"Co-Writer"`, `"3d artist"`->`"3D Artist"`,
`"penciler/inker"`->`"Penciler/Inker"`, `"OTHER"`->`"Other"`, `"inker's"`->`"Inker'S"` (!). .NET
`TextInfo.ToTitleCase` differs (keeps all-caps words, culture rules). Port helper:

```csharp
static string PyTitle(string s, bool fixApostrophe = true) {
    var sb = new StringBuilder(s.Length); bool prevCased = false; char prev = '\0';
    foreach (var ch in s) {
        bool cased = char.IsLetter(ch);     // approximation of Unicode "cased" (Lu/Ll/Lt)
        if (cased) sb.Append(prevCased || (fixApostrophe && (prev == '\'' || prev == '’') && sb.Length > 1 && char.IsLetter(sb[^2]))
                             ? char.ToLowerInvariant(ch) : char.ToUpperInvariant(ch));
        else sb.Append(ch);
        prevCased = cased; prev = ch;
    }
    return sb.ToString();
}
```
The port deliberately lower-cases a letter that follows an apostrophe which itself follows a letter (`"inker's"` ->
`"Inker's"`). Vectors (with `expected_roles` = Python, `expected_roles_port` = port): `testdata/talker-cv-role-titlecase.json`.

Expected mapping for the fixtures: `testdata/talker-comicvine-fixtures.json` (`expected.cv_md__fetch_comic_data_issue_id_140529`
for the full detail issue incl. 6 credits; `expected.comic_issue_result__fetch_issues_by_series_issue_num_and_year` for the
list-endpoint issue without credits; `expected.comic_series_result` for `_format_series(cv_volume_result.results)`).

### 7.15 Interactions

| caller (comictaggerlib) | talker call |
|---|---|
| `issueidentifier._search_for_issues` | `search_for_series(series, callback, series_match_thresh=config.series_match_search_thresh, on_rate_limit)` then `fetch_issues_by_series_issue_num_and_year(ids, issue_number, year)`; afterwards cover URLs (`_cover_image`, `_alternate_images`) are downloaded via `ImageFetcher(...).fetch(url, blocking=True)` and hashed |
| CLI / auto-tag / tag.py | `fetch_comic_data(issue_id=...)` for the chosen match, then `md.prepare_metadata` (overlay + `cleanup_html`) |
| quick_tag | `fetch_comics(issue_ids=...)` when > 1 id (and `hasattr(talker, "fetch_comics")`), else `fetch_comic_data` per id |
| series selection window | `search_for_series(..., refresh_cache, literal)`, `fetch_series(id)` |
| issue selection window | `fetch_issues_in_series(series_id)`, then `fetch_comic_data(issue_id=...)` for the selected row |
| settings window | `check_status(settings)` |

All talker exceptions are `TalkerError` subclasses except programming errors (`KeyError`, `ValueError` from `int()`,
`sqlite3.Error`) which escape to the caller (see bugs).

---

## 8. Image fetching and caching (`comictaggerlib/imagefetcher.py`)

### 8.1 Purpose

Downloads cover images by URL (CV `super_url` covers, `original_url` alternate covers, talker logos), validates them with
Pillow and caches them on disk. Used by:
* `coverimagewidget.CoverImageWidget` (GUI, non-blocking Qt path) for series/issue selection covers and logos;
* `issueidentifier._get_remote_hashes` (blocking path) to hash alternate covers during identification
  (a new `ImageFetcher(config.cache_dir)` per URL);
* `settingswindow.clear_cache` (constructs one to recreate the folder/DB).

### 8.2 Files

* `<cache_folder>/image_url_cache.db` - SQLite
* `<cache_folder>/image_cache/` - one file per image, named by `tempfile.mkstemp(dir=..., prefix="img")` -> `img<random8>`
  (no extension). The **absolute** path is stored in the DB.

Schema (verbatim): `CREATE TABLE Images(url TEXT,filename TEXT,timestamp TEXT,PRIMARY KEY (url))`
(`timestamp` = `datetime.now()` bound through the sqlite3 adapter -> with comiccacher's registered adapter
`isoformat()` = `"YYYY-MM-DDTHH:MM:SS.ffffff"`; never read).

### 8.3 Class `ImageFetcher`

Class attributes: `image_fetch_complete: Callable[[str, bytes | QByteArray], None] = fetch_complete` (no-op default;
the GUI widget replaces it with a Qt signal emitter), `qt_available = True`.

`ImageFetcherException(Exception)` - raised only for network errors in the blocking path, message `"Network Error!"`.

`__init__(cache_folder)`:
1. `db_file = cache_folder / "image_url_cache.db"`, `self.cache_folder = cache_folder / "image_cache"`, `user_data = None`, `fetched_url = ""`.
2. If `qt_available`: try `import PyQt6.QtNetwork` -> else `qt_available = False` (instance attribute).
3. If the DB file does not exist -> `create_image_db()`.
4. `image_cache` folder `mkdir(parents=True, exist_ok=True)`.
5. If Qt: create `QNetworkAccessManager`, connect `finished` -> `finish_request`.

`create_image_db()`: truncate/create the DB file (`open(db, "wb")`), `rmtree` the image folder, recreate it, create the table.

`clear_cache()`: `os.unlink(db_file)`; `rmtree(image_cache)`; recreate folder. **Does not recreate the DB/table.**

`fetch(url, blocking=False) -> bytes`:
1. `self.fetched_url = url` (instance state!).
2. `image_data = get_image_from_cache(url)`; if non-empty, validate with `Image.open(BytesIO(data)).verify()`;
   `UnidentifiedImageError` -> log error "Unable to identify cached image from %s", treat as miss; any other exception ->
   log "Unknown exception validating cached image from: %s", treat as miss. (The bad entry is **not** deleted.)
3. Blocking (or no Qt): if miss:
   * `image_data = requests.get(url, headers={"user-agent": "comictagger image fetcher/" + version}).content` (no timeout, no status check);
   * verify with Pillow; `add_image_to_cache(self.fetched_url, image_data)`;
   * `UnidentifiedImageError` -> log, return `b""`; `requests.RequestException` -> log, raise `ImageFetcherException("Network Error!")`;
     other exceptions (including DB errors from `add_image_to_cache`) -> log, return `b""`.
   * Return `image_data`.
4. Non-blocking (Qt): cached -> call `image_fetch_complete(url, QByteArray(data))` immediately and return `b""`;
   otherwise issue `QNetworkRequest(QUrl(url))` with the same User-Agent and return `b""`; `finish_request(reply)` later:
   `url = reply.request().url().toString()`, read all bytes, verify, `add_image_to_cache(url, data)`,
   `image_fetch_complete(url, data)`; errors are only logged (no callback on failure, reply errors not checked).

`add_image_to_cache(url, data)`: opens a new connection, writes `data` to a new `mkstemp` file in `image_cache`, then
`INSERT or REPLACE INTO Images VALUES(?, ?, ?)` `(url, filename, datetime.now())`, commit, close.
`get_image_from_cache(url) -> bytes`: `SELECT filename FROM Images WHERE url=?`; no row -> `b""`; read the file
(`OSError` -> `b""`).

### 8.4 Port design (`ImageCache` service)

* Singleton service with `Task<ImageResult> GetAsync(string url, CancellationToken ct)`; `ImageResult` = bytes + content type
  or a failure reason (`NotFound`, `NotAnImage`, `Network`, `TooLarge`, `Blocked`).
* Only `http`/`https`; host allow-list from configuration (default: `comicvine.gamespot.com` and its image CDN hosts) to
  prevent SSRF - the server fetches URLs that came from a remote API.
* `HttpClient` via `IHttpClientFactory`, timeout 30 s, `User-Agent: ComicBaeqqer image fetcher/<version>`, require 2xx,
  max body size (e.g. 25 MB, stream with a counting limit), validate with `SixLabors.ImageSharp` `Image.DetectFormat`/`Identify`
  (supports JPEG/PNG/GIF/BMP/TIFF/WebP; add `SixLabors.ImageSharp` WebP is built-in).
* Storage: file name = lowercase hex SHA-256 of the URL + extension from the detected format, under
  `<CacheRoot>/image_cache/<first two hex chars>/`; write to `*.tmp` then `File.Move(..., overwrite: true)` (atomic);
  SQLite (or a JSON sidecar) table `Images(url TEXT PRIMARY KEY, file TEXT /*relative*/, content_type TEXT, size INTEGER,
  fetched_utc TEXT, last_access_utc TEXT)`.
* Corrupt or missing file -> delete row + file and refetch (self-healing). Missing table -> recreate schema (never crash).
* In-flight de-duplication: `ConcurrentDictionary<string, Lazy<Task<ImageResult>>>` so concurrent requests for the same URL
  download once; no shared mutable "current url" field.
* Eviction: background job removes entries not accessed for N days (default 90) or when total size exceeds a configured
  cap (LRU by `last_access_utc`); also removes orphan files.
* Blazor: serve covers through a minimal API endpoint (`GET /images/cover?url=...` with allow-list check, or better
  `/images/cv/issue/{issueId}`) returning the cached bytes with `Cache-Control`; components bind the `<img src>` to the
  issue id they display (fixes the "wrong cover shown" race of the Qt widget).

---

## 9. Result types (`comictaggerlib/resulttypes.py`)

Plain data holders used by identification, CLI/GUI batch processing and result reporting.

```python
class Score(NamedTuple):            # cover-hash comparison result for one candidate
    score: int                      # hamming distance (lower is better); 100 = "no usable image" placeholder
    url: str                        # remote image URL that produced the best score ("" for the placeholder)
    remote_hash: int
    local_hash_name: str            # local image variant compared: the cover name, "double page", the border-cropped
                                    # variant (issueidentifier._process_cover); "0" for the placeholder
    local_hash: int

class IssueResult(NamedTuple):
    score: Score
    series: ComicSeries
    md: GenericMetadata
    @property
    def distance(self) -> int: return 100 if self.score.score is None else self.score.score

class Action(StrEnum):      gui, print, delete, copy, save, rename, export, save_config, list_plugins
class MatchStatus(StrEnum): good_match, no_match, multiple_match, low_confidence_match
class Status(StrEnum):      success, match_failure, write_failure, fetch_data_failure, existing_tags,
                            read_failure, write_permission_failure, rename_failure
```
`StrEnum` + `auto()` -> the value is the lower-case member name (`Action.save_config == "save_config"`); lookups by value
are case-insensitive (`utils.StrEnum._missing_` casefolds).

```python
@dataclass
class OnlineMatchResults:
    good_matches, no_matches, multiple_matches, low_confidence_matches,
    write_failures, fetch_data_failures: list[Result]          # all default to []

@dataclass
class Result:
    action: Action
    status: Status | None
    original_path: pathlib.Path
    renamed_path: pathlib.Path | None = None
    online_results: list[IssueResult] = []
    match_status: MatchStatus | None = None
    md: GenericMetadata | None = None
    tags_read: list[str] = []
    tags_deleted: list[str] = []
    tags_written: list[str] = []

    def __str__(self):
        matches = None if not online_results else
                  str(online_results[0]) if len(online_results) == 1 else
                  "\n" + "".join(f" -  {x}" for x in online_results)        # NOTE: no newline between entries
        return f"{utils.path_to_short_str(original_path, renamed_path)}: {matches}"
```

`str(IssueResult)` is the NamedTuple repr (e.g. `IssueResult(score=Score(score=0, url='...'...), series=ComicSeries(...), md=GenericMetadata(...))`),
so the multi-match output is one huge line; the CLI prints it with `--json` alternatives elsewhere (spec 08).

Port (C#):
```csharp
public sealed record Score(int? Value, string Url, ulong RemoteHash, string LocalHashName, ulong LocalHash);
public sealed record IssueResult(Score Score, ComicSeries Series, GenericMetadata Md) { public int Distance => Score.Value ?? 100; }
public enum ResultAction { Gui, Print, Delete, Copy, Save, Rename, Export, SaveConfig, ListPlugins }
public enum MatchStatus { GoodMatch, NoMatch, MultipleMatch, LowConfidenceMatch }
public enum ResultStatus { Success, MatchFailure, WriteFailure, FetchDataFailure, ExistingTags, ReadFailure,
                           WritePermissionFailure, RenameFailure, Cancelled, RateLimited /* port additions, see 10-known-github-issues KI-REQ-04 */ }
public sealed class Result { ... same fields; paths are server paths validated against the configured roots ... }
```
Hashes are 64-bit image hashes -> use `ulong` (Python ints are unbounded; negative values never occur). Serialise enums
as the snake_case strings above for JSON output compatibility (`JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)`).
Implement a readable `ToString()` (one candidate per line) instead of the NamedTuple repr.

---

## 10. Libraries and porting pitfalls

### 10.1 Python -> .NET library mapping

| Python | used for | .NET replacement |
|---|---|---|
| `requests` / `niquests` | HTTP to CV and image hosts | `System.Net.Http.HttpClient` via `IHttpClientFactory`; optional `Microsoft.Extensions.Http.Resilience` for retry/back-off |
| `json` | CV responses, cache payloads | `System.Text.Json` (`JsonNode`/`JsonElement` for raw cache payloads; DTO records with `JsonNamingPolicy.SnakeCaseLower`, all members nullable, `JsonNumberHandling.AllowReadingFromString`) |
| `sqlite3` | metadata + image URL cache | `Microsoft.Data.Sqlite` (bundled native SQLite, >= 3.35 so `ON CONFLICT ... DO UPDATE` works); `Dapper` optional |
| vendored `pyrate_limiter` | CV request throttling | custom `SlidingWindowRateLimiter` (6.4) + `TimeProvider` (`Microsoft.Extensions.TimeProvider.Testing` for tests) |
| `bs4` (BeautifulSoup) + `re` | HTML description cleanup | `AngleSharp` |
| `PIL` (Pillow) `Image.open().verify()` | image validation | `SixLabors.ImageSharp` `Image.DetectFormat` / `Image.Identify` |
| `urllib.parse.urlsplit/urljoin/parse_qsl/urlencode` | URL handling | custom `UrlSplit` for `fix_url` (4.1); `new Uri(baseUri, relative)` for joins (base ends with `/`); `Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery` for custom parameters; `Uri.EscapeDataString` for values |
| `difflib.SequenceMatcher` (via `utils.titles_match`) | search paging stop criterion | own port of SequenceMatcher (specified in spec 03 / identification spec; vectors `gui-dialogs-sequencematcher-ratio.json`) |
| `unicodedata.normalize("NFKD")`, `casefold()` | sanitising, cache keys | `string.Normalize(NormalizationForm.FormKD)`; casefold helper (see 5.8) |
| `tempfile.mkstemp` | image files | deterministic hash file names + `File.Move` (8.4) |
| `functools.cache` on `cacher()` | one cache per talker | DI singleton `IComicCache` |
| Qt `QNetworkAccessManager` | async cover download | `async`/`await` + Blazor `<img>` endpoint |
| xUnit test tooling | - | `xunit`, `RichardSzalay.MockHttp` (route table of `talker-comicvine-fixtures.json` `mock_http_routing`), `FakeTimeProvider` |

### 10.2 Pitfalls

* **`dict.get(key, default)` with JSON `null`**: returns `None`, not the default (`issue.get("character_credits", set())`
  -> `None` -> `TypeError`). In C# treat missing and `null` identically (`?? []`).
* **Truthiness**: `if issue_id:` is false for `""`, `None`, `0`; `if cached_search_results:` false for empty list;
  `if not f_record[0].is_empty and f_record[1]` - `complete` may be `0/1/None` from SQLite.
* **`int(series_id)`** raises `ValueError` for non-numeric ids (user typed an id / foreign talker id) -> must become a
  `TalkerDataException` in the port (validate `^\d+$`).
* **`xlate_int`** semantics (keep digits and dots only) differ from `int.TryParse`; see 7.13 and SRC-16 of spec 10.
* **Python `str.title()`** != `TextInfo.ToTitleCase` (7.14).
* **`casefold()`** != `ToLowerInvariant()` for a few characters (`ß`, `ﬁ`, Greek final sigma ...).
* **`str.strip()`/`split()`** strip/split on all Unicode whitespace; `utils.split(s, c)` = `s.strip().split(c)`, items stripped, empties dropped.
* **Sets**: `aliases`, `characters`, `teams`, `locations` are Python sets -> order not defined; tests compare as sets.
  The port should use ordered, de-duplicated collections (insertion order) so UI/ComicInfo output is deterministic.
* **Shared mutable objects**: `md.series_aliases` *is* `series.aliases` (same set). Copy in C#.
* **Local time** in the cache timestamps (`datetime('now','localtime')`, `datetime.today()`); format cut-offs with
  `CultureInfo.InvariantCulture`; prefer UTC in the port.
* **URL joining**: `urljoin(base, rel)` and `new Uri(base, rel)` agree only when the base path ends with `/` (vectors in
  `talker-urljoin.json`); `fix_url` guarantees it - do not drop that step.
* **Query encoding**: Python `urlencode` uses `quote_plus` (space -> `+`, `/` -> `%2F`); .NET `EscapeDataString` gives `%20`.
  CV accepts both. Mock-based tests must not compare raw query strings; parse them.
* **Threading**: the Python code assumes one user; Blazor Server runs many circuits concurrently. Every service
  (talker, cache, limiter, image cache) must be thread-safe and stateless per request (no `fetched_url`-style fields).
* **Cancellation**: `time.sleep` waits (rate limiter, 429 back-off) are uncancellable in Python; in the port every wait
  takes the circuit's `CancellationToken`.
* **Paths**: cache directories come from configuration; use `Path.Combine`; store relative file names in DBs; file names
  never derived from URLs directly (hash them) - URLs contain `/ ? : *` which are invalid on Windows.

---

## 11. Known bugs & fixes

Confidence: **high** = verified by reading/executing the code path; **medium** = mechanism certain, real-world trigger
depends on CV behaviour; **low** = plausible. IDs `SRC-nn`/`#nnn` refer to `10-known-github-issues.md`.

| # | Location | Defect | Failing scenario | Fix in the port | Severity / confidence |
|---|---|---|---|---|---|
| T1 | `comiccacher.py:301-304`, `comicvine.py:444-471,833-846` | Complete series rows are never refreshed by newer (incomplete) data and live 365 days; `count_of_issues` is frozen. Both the cached issue list (`len(cached) == count_of_issues`) and the negative cache in `fetch_issues_by_series_issue_num_and_year` trust it. (#846) | Ongoing series cached with 5 issues in January; in March issue #8 exists on CV. `fetch_issue_data(series, "8")` and auto-tag find nothing (cached count 5 == 5 cached issues) for up to a year. | Short TTL for series detail (configurable, default 1 day) and for "issue list complete" decisions; when an issue number is not found in cache, query online once (negative-cache entry with TTL <= 1 day); "Refresh from source" button bypasses cache. | high / high |
| T2 | `comicvine.py:978-988`, `comiccacher.py:258-262` | Issue details cached as complete for 365 days even if CV data was incomplete at that time (no credits yet). (#826) | New release tagged on release day before CV volunteers add credits: credits never appear for a year unless the cache is cleared. | Issue detail TTL configurable (default 7 days for issues whose `date_last_updated` is < 30 days old, 180 days otherwise); manual refresh. | medium / high |
| T3 | `comicvine.py:449-471` vs `482-484` | Cached path ignores the `year` filter and compares `issue_number` as raw strings; online path filters `cover_date` year..year+1 and CV matches its own number format. (SRC-23) | Second identification run of the same file returns a candidate from a different year that the first (online) run had excluded; `"01"` from a filename never matches cached `"1"`. | Apply the same predicate to cached and online data: normalised `IssueString` equality and `cover_date` year in `[year, year+1]` (configurable tolerance). | high / high |
| T4 | `comicvine.py:588-621` | `fetch_comics`: `add_series_info` uses the leaked loop variable `issue` (last element of the previous loop); `UnboundLocalError` when no requested id exists and none was cached; all accumulated issues re-upserted on every batch (O(n^2)). (SRC-22) | Quick-tag with 2 hash hits whose CV issues were deleted -> crash (not a `TalkerError`, escapes to UI). | Upsert each batch's issues and each distinct embedded volume once; missing ids -> reported as not found. | high / high |
| T5 | `comicvine.py:344-370, 507-519, 868-880` | Paging loops `while current < total` never terminate when CV returns an empty page (current does not grow). | CV announces `number_of_total_results` larger than what it delivers (deleted rows, search index lag) -> endless requests (throttled to 1/10 s with the default key), UI hangs. | Stop when a page returns 0 results or when `offset >= total`; hard cap on pages. | high (mechanism) / medium (trigger) |
| T6 | `comiccacher.py:151-161` | `add_search_results` inserts duplicate ids with a plain `INSERT` -> `sqlite3.IntegrityError` (PK `(id, source, search_term)`), not caught anywhere. | Result order shifts between page requests and a volume appears on two pages -> whole search fails with a raw SQLite error after all pages were downloaded. | De-duplicate ids (keep first) before caching; `INSERT OR IGNORE`. | medium / high (mechanism) |
| T7 | `comiccacher.py:199-205` | Search rows expire after 7 days, series rows after 365 days; complete series rows are not touched by later searches (T1), so a series row can expire while search rows referencing it are fresh. The `INNER JOIN` then silently drops it and the truncated list is served as a cache hit. | Series detail fetched 360 days ago; user searches; 6 days later the series row expires -> the series is missing from the cached search results for that term until the search row expires. | Store search results with their own payload/rank, or delete search rows whose series row is missing (treat as cache miss). Use `LEFT JOIN` and treat any missing row as a miss. | medium / high |
| T8 | `comiccacher.py:203-207` | No `ORDER BY` -> cached search results lose CV relevance order (returned in `Series` rowid order). | Second search for "Batman" lists results in a different order than the first; auto-select/heuristics depending on order change. | `rank` column, `ORDER BY rank`. | low / high (verified) |
| T9 | `comiccacher.py:301-306` | Incomplete updates (`ON CONFLICT DO UPDATE`) do not refresh `timestamp`. (SRC-25) | Search results refreshed daily still expire 365 days after the *first* insert. | Set `timestamp = excluded.timestamp` in the update. | low / high (verified) |
| T10 | `comiccacher.py:302` | `ON CONFLICT DO UPDATE` without a conflict target requires SQLite >= 3.35 (2021). | Python linked against an older system SQLite: every incomplete upsert raises a syntax error. | Port uses bundled SQLite; always name the conflict target. | low / medium |
| T11 | `comiccacher.py:95-103` | Per-thread connection replaced without closing; `self.db`/`self.local` races between threads (thread A can receive thread B's connection -> `ProgrammingError`). (SRC-25) | GUI worker thread and main thread alternately use the talker -> leaked connections, occasional "SQLite objects created in a thread can only be used in that same thread". | One pooled connection per operation; no shared connection field. | medium / medium |
| T12 | `comiccacher.py:112-113` | Cache folder must already exist; `cache_version.txt` write fails otherwise. | Talker constructed with a fresh cache path -> `FileNotFoundError` -> talker not loaded. | `Directory.CreateDirectory`. | low / high |
| T13 | `comicvine.py:282-299` | Search cache key is the raw name only: literal searches (unsanitised query, no threshold paging stop, cached too) and searches with a different `series_match_thresh` share the key. | Literal search for "X-Men" cached; later normal search for "X-Men" returns the literal result set from cache. | Key = `(literal ? "L:" : "S:") + name` (+ threshold if it influences paging). | low / high |
| T14 | `comicvine.py:719-771` | Retry/HTTP handling: 401/403/404 -> generic "Unknown error occurred"; CV JSON error body ignored for non-200; 5xx retried immediately without back-off; 429 wait (`time.sleep(10)`) not cancellable and not reported to `on_rate_limit`; no `Retry-After`. (SRC-24, #692) | Invalid key in settings -> every search fails with "Number of retries exceeded / Unknown error occurred" instead of "Invalid API key". | Mapping table in 7.4 (port HTTP client). | medium / high (mapping), medium (CV status codes) |
| T15 | `comicvine.py:760-765` | `requests.exceptions.JSONDecodeError` is a subclass of `RequestException`, so non-JSON 200 responses become `TalkerNetworkError(0)`; the `TalkerDataError("ComicVine did not provide json")` branch is unreachable. | CV maintenance page (HTML, 200) -> "General network error" with a JSON decoder message. | Parse JSON separately; non-JSON -> `TalkerDataException(Malformed, "Comic Vine did not provide JSON")`. | low / high |
| T16 | `comicvine.py:761-762` | `str(e)` of `requests` connection errors contains the full URL including `api_key=...`; it becomes the user-visible error text and is logged. | DNS failure -> dialog shows the personal API key; in a multi-user web app other users would see the server's key. | Redact `api_key=[^&\s]*` in every message/log; never include URLs with keys in exceptions. | medium / high |
| T17 | `comicvine.py:702-709` | CV `status_code` errors all mapped to `TalkerNetworkError` sub_code 0 (100 invalid key, 101 not found, 107 rate limit are indistinguishable). | Deleted issue id -> "Network error. 101: Object Not Found" although the network is fine. | 100 -> ApiKey, 107 -> RateLimit (retry/wait), 101 -> not-found result / `TalkerDataException(Missing)`, others -> General. | medium / high |
| T18 | `comicvine.py:256-262` | `check_status` reports "valid" for every response whose `status_code != 100` (107 rate limited, 101, any JSON with a `status_code` key) and ignores HTTP status. | Rate-limited default key -> "The API key is valid" although nothing was verified. | Valid only for `status_code == 1` (7.3). | low / high |
| T19 | `comicvine.py:1046-1064` | `issue.get("associated_images", [])` / `*_credits` crash with `TypeError` when CV sends `null`. (#688, SRC-21) | Issue list record with `"associated_images": null` -> identification aborts. | Null-safe DTOs (`?? []`). | medium / high |
| T20 | `comicvine.py:1066` | `md.volume = xlate_int(issue.get("volume"))` converts the volume *dict* via its string representation (digits and dots only). Normally `None` (URLs contain dots), but a volume object without URLs yields its id or name digits as volume. (SRC-21) | Volume `{"id": 23437, "name": "Batman"}` -> `volume = 23437`. | `Volume = useSeriesStartAsVolume ? series.StartYear : null`. | low / high |
| T21 | `comicvine.py:1070-1073` | When `cover_date` is missing, `year` is set to the series' start year - fabricated data written into tags. | Issue #120 of a series started 2011 without cover date gets `Year=2011`. | Leave year null (optional setting "fallback to series start year", default off). | low / high |
| T22 | `comicvine.py:801`, `utils.xlate_int` | `start_year` parsed by stripping non-digits: `"c. 2007"` -> 0, `"2007-2008"` -> 20072008. | Odd CV `start_year` values produce absurd years/volumes. | Strict parse (`\b\d{4}\b`, else null). | low / medium |
| T23 | `comicvine.py:1071` | Cover dates with `00` day/month (`"2007-10-00"`) produce `day = 0`. | Invalid `Day=0` written to ComicInfo. | Treat 0 as null. | low / medium |
| T24 | `comicvine.py:1064` | `role.title()` capitalises after apostrophes (`"inker's"` -> `"Inker'S"`). | Odd role names stored in credits. | `PyTitle` with apostrophe fix (7.14). | low / high |
| T25 | `comicvine.py:457` | `_fetch_series([...])[0][0]` -> `IndexError` if the volume no longer exists on CV (`volumes/` filter returns nothing). | Cached issue whose series was deleted on CV -> identification crash (not a `TalkerError`). | Handle missing series (skip candidate, log). | low / medium |
| T26 | `comicvine.py:843` | Debug log computes `count_of_issues - len(cached)` eagerly -> `TypeError` when `count_of_issues` is `None`. | Volume JSON without `count_of_issues` -> `fetch_issues_in_series` crashes. | Null-safe arithmetic. | low / high |
| T27 | `comicvine.py:395-405,414,436,447` | `int(series_id)` / `CVSeries(id=int(series_id))` raise `ValueError` for non-numeric ids. | Id from another talker or malformed user input -> uncaught `ValueError`. | Validate ids, throw `TalkerDataException`. | low / high |
| T28 | `comicvine.py:480` | Issue number inserted unescaped into the CV filter syntax (`,` `|` `:` are separators). | Issue number `"1,5"`/`"1|2"` -> CV filter error 104 or wrong results. | Reject/escape such numbers (skip the online filter, match locally after fetching the series' issue list). | low / medium |
| T29 | `comictalker.py:140-150` | `parse_settings` only applies non-`None` values: resetting a key to default (None) leaves the previous custom key in memory; keys/URLs are not trimmed. | Admin clears the custom key -> talker keeps using the old one until restart; key pasted with trailing newline -> "Invalid API Key". | Recompute from settings every time; trim. | low / high |
| T30 | `talker_utils.py:49-52` | Only bare `<br>`, `<li>`, `<hN>` are converted; `<br/>`, `<br />`, `<li class=..>`, `<h4 id=..>` lose their line breaks/markers. (SRC-20) | CV descriptions (which use `<br/>`) become one run-on line. | AngleSharp based conversion (4.3.1). | medium / high |
| T31 | `talker_utils.py:56` | Table regex without `DOTALL`/`IGNORECASE` -> multi-line or upper-case tables are not removed and their cell text is concatenated (`"AB\n12"`). | `remove_html_tables=True` does not remove a table written across lines. | DOM based (4.3.1). | medium / high |
| T32 | `talker_utils.py:64` | Generic tag stripper `<[^<]*?>` removes any text between a literal `<` and the next `>`. Combined with `md.py:39` it runs on the *merged* description, including text that came from the archive. | Existing summary `"5 < 6 and 7 > 3"` + any online apply -> `"5  3"` (data loss on save). | HTML5 parser; only run on talker-provided HTML (track origin), not on user text. | medium / high |
| T33 | `talker_utils.py:67-69` | Only `&nbsp;`, `&amp;`, `&#039;` decoded. (SRC-20) | `&quot;`, `&rsquo;`, `&#39;`, `&lt;` stay encoded in ComicInfo `Summary`. | Full entity decoding. | medium / high |
| T34 | `talker_utils.py:82,92,94,115,120` | Table rebuild crashes for cells with nested tags (`.string is None`), tables without `<th>` (`IndexError`), rows wider than the header; braces in the text break `str.format` (`{{b}}` -> `{b}`); the fallback `newstring.replace("{}", "")` discards its result, so literal `{}` placeholders remain. (SRC-20) | CV cover table with `<a>` in a cell -> summary ends with `{}`. | DOM based table rendering (4.3.1). | medium / high (vectors in `talker-cleanup_html.json`) |
| T35 | `imagefetcher.py:112-114` | No timeout, no HTTP status check, no size limit on image download. (SRC-26) | Stalled CDN connection blocks identification forever; HTML 404 page is fetched and only rejected by Pillow. | 30 s timeout, 2xx required, size cap (8.4). | medium / high |
| T36 | `imagefetcher.py:93,119` | `self.fetched_url` instance state used as the cache key in the blocking path. | Two threads share one fetcher -> image of URL B stored under URL A (wrong cover shown/hashed). In the Python app instances are mostly per call, but the port must not copy this. | Pass the URL explicitly; in-flight de-duplication per URL. | low (orig) / high (mechanism) |
| T37 | `imagefetcher.py:96-106,187-191` | Corrupt cache entries are detected but never removed; `INSERT OR REPLACE` with a new temp file leaves the old file orphaned; absolute file paths stored; no eviction. (SRC-26, #843) | Cache grows forever; moving the cache dir invalidates every entry and leaves all files orphaned. | Self-healing, relative paths, eviction (8.4). | low / high |
| T38 | `imagefetcher.py:71-72,79-83,193-196` | Schema only created when the DB file is missing; `clear_cache()` deletes the DB without recreating it; `get_image_from_cache` is outside any try block. (#832, #41) | DB file exists but has no `Images` table (interrupted creation, external clear) -> every fetch raises `sqlite3.OperationalError: no such table: Images`, identification aborts. | `CREATE TABLE IF NOT EXISTS` on every start; catch DB errors -> treat as miss. | medium / high |
| T39 | `imagefetcher.py:119,126-128` | A failure in `add_image_to_cache` (disk full, DB locked) is reported as "Unknown exception validating image" and the successfully downloaded image is discarded (`b""`). | Locked DB during batch identification -> covers treated as missing -> no match. | Return the downloaded bytes even if caching fails. | low / high |
| T40 | `imagefetcher.py:147-166` | Qt path: network errors are not checked and the listener is never notified on failure; cache key taken from `QUrl.toString()` (normalised) instead of the requested URL. | Cover spinner never ends; URL with encoded characters cached under a different key -> always re-downloaded. | Port: `async` method returning a result for every request. | low / medium |
| T41 | `resulttypes.py:95` | Multi-match `__str__` joins entries without newlines. | CLI output of multiple matches is one unreadable line. | One candidate per line. | low / high |
| T42 | `comicvine.py:310-315, 742` | Default key limiter `1 request / 10 s, 100 / h`, waits are silent unless a callback is passed (CLI passes `None`). (#692) | CLI auto-tag of 50 files appears frozen for minutes. | Report waits via `IProgress<RateLimitWait>` everywhere (UI and logs); configurable limits (KI-REQ-06). | medium / high |

---

## 12. Test plan (xUnit)

| Test class | Source test / vectors | Notes |
|---|---|---|
| `FixUrlTests` | `talker-fix_url.json` | Theory over all rows; row with `note` "port should reject" -> separate validation test |
| `UrlJoinTests` | `talker-urljoin.json` | `new Uri(new Uri(base), rel)` |
| `HtmlCleanupTests` | `talker-cleanup_html.json` | assert `expected_port` for both `remove_html_tables` values |
| `RoleTitleCaseTests` | `talker-cv-role-titlecase.json` | `expected_roles_port` |
| `RateLimitKeyTests` | `talker-ratelimit-keys.json` | |
| `ComicCacheTests` | `talker-cache-cases.json` (`tests/comiccacher_test.py`) | temp directory per test; steps executed in order |
| `ComicVineTalkerTests` | `talker-comicvine-fixtures.json` (`tests/comicvinetalker_test.py`) | MockHttp routes from `mock_http_routing`; limiter replaced by 100/s; assert request counts from `test_cases` |
| `SlidingWindowRateLimiterTests` | spec 6.2 | FakeTimeProvider: 1/10 s -> second acquire waits 10 s; 10/10 s burst; 100/h cap; per-key isolation; cancellation |
| `ImageCacheTests` | spec 8.4 | non-2xx, HTML body, oversize, corrupt cached file self-heal, concurrent same-URL fetch downloads once |
| Regression tests for T1-T42 | section 11 | one test per fixed bug where feasible (e.g. empty page terminates paging, duplicate search ids, null credit lists) |
