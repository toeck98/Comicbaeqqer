# 10 - Known GitHub issues of ComicTagger and requirements for the port

Status: collected 2026-10-13 from the GitHub issue tracker of `comictagger/comictagger`
(REST API + issue pages) and cross-checked against the local reference source in
`reference/comictagger` (develop branch, 1.6.0 beta line: ComicVine is the only talker,
`cr` = ComicRack/ComicInfo.xml is the only built-in tag format).

Scope of this document:

* Section 1 - every **open** issue that is a bug (crash, data loss, wrong metadata, wrong
  parsing, rename/archive/Comic Vine problems), with cause analysis and port requirement.
* Section 2 - **closed** bugs whose root cause is a trap the C# port must not re-introduce
  (grouped by area, condensed into regression requirements).
* Section 3 - additional defects found in the reference source while analysing the issues
  (not, or not yet, reported upstream). IDs `SRC-xx`.
* Section 4 - cross-cutting requirements derived from all of the above (IDs `KI-REQ-xx`),
  to be referenced from the other spec documents.
* Section 5 - cheap and clearly valuable feature requests.
* Section 6 - open items deliberately ignored.

Method notes / limitations:

* Open issues: complete list (44 items incl. 9 PRs; PRs were skipped except where their
  description documents a bug: #855, #850, #848, #838, #847, #844).
* Closed issues: all ~100 issues with label `bug`, plus all closed issues created since
  2023-01-01 (194). Issue bodies were read in summarized form; GitHub's anonymous API
  rate limit was hit during collection, the remaining bodies were read from the HTML pages.
* "Cause analysis" marked *(source)* is our own analysis of the local code; marked
  *(maintainer)* is the upstream maintainer's statement. File references are relative to
  `reference/comictagger/`.

Priority legend: **P1** = data loss, archive corruption or crash; **P2** = wrong result /
wrong metadata / operation silently not done; **P3** = usability.

Port context reminder (from the user request): the port is a Blazor Server app that works
on files the **server** can access; the set of accessible paths will be restricted by a
configuration file. Requirements touching file-system access must respect those roots
(see KI-REQ-07).

---

## 1. Open bug issues

| GH | Title | Area | Prio | Cause analysis | Requirement for the port |
|---|---|---|---|---|---|
| [#845](https://github.com/comictagger/comictagger/issues/845) | `-m` metadata is lost when "clear tags during metadata download" is enabled | Metadata merge | P1 | *(source)* `comictaggerlib/md.py:19-20`: `prepare_metadata()` replaces the complete local metadata with an empty `GenericMetadata()` whenever `Auto_Tag__clear_tags` is set, even when no online data was fetched. `cli.py:534-545` calls `prepare_metadata(md, GenericMetadata(), ...)` for every plain save, so existing tags **and** user supplied `-m` values are wiped; only the "Tagged with ComicTagger" note survives. In addition the explicit user values are overlaid *before* the online data (`cli.py:286-290`, then `tag.py:112`), so online data silently overrides explicit user input. Upstream PR #848 only adds an opt-in flag `--keep-cli-tags`. | Fixed merge pipeline (KI-REQ-01): existing tags -> filename data (per setting) -> online data (only when a match was actually applied; "clear existing" applies to this step only) -> explicit user edits / bulk-set values **always last, always win**. A save without online data must never clear anything. Unit tests for every combination of the merge settings. |
| [#846](https://github.com/comictagger/comictagger/issues/846) | Metadata lookup not showing all issues in series | Comic Vine / cache | P2 | *(maintainer)* cache retention raised to one year (commit 930515f), fix attempt in open PR #850. *(source)* `comiccacher.py:77-78,199-200,222,242,262` expire series/issues after 365 days. `comicvine.py:833-846` returns the cached issue list when `len(cached) == series.count_of_issues`, but `series` comes from the same one-year cache (`comicvine.py:911-915`), so `count_of_issues` is stale and newly published issues never appear. | Per-entity, configurable TTLs (KI-REQ-05) with short defaults for volatile data (search results, series, issue lists); "refresh from source" in every lookup dialog; if a requested issue number is missing from a cached issue list, re-query online once before reporting "not found". |
| [#826](https://github.com/comictagger/comictagger/issues/826) | Credit metadata intermittently not importing from Comic Vine | Comic Vine / cache | P2 | *(maintainer)* issue data was cached while Comic Vine still had no credits; clearing the cache fixes it. *(source)* complete issue records are served from cache for a year (`comicvine.py:978-988`); partial upserts do not refresh the timestamp (`comiccacher.py:300-306`). | Same as #846. Issue details without person credits get a short TTL; per-issue "refresh" action; timestamp updated on every cache write. |
| [#841](https://github.com/comictagger/comictagger/issues/841) | Auto-Tag "remove archives after successful tagging" removes all archives | Batch auto-tag | P2 | *(source)* `autotagprogresswindow.py:88-93`: `identify_and_tag_single_archive()` returns `(Result, OnlineMatchResults)`; the `Result` object is bound to `success` and is always truthy, so every processed archive is removed (regression of closed #799). | Batch results use an explicit status enum (KI-REQ-04). "Remove from list after success" only for status `Success` (tags written and verified). Unit test for each status. |
| [#815](https://github.com/comictagger/comictagger/issues/815) | Low-confidence matches: tags not saved after selecting manually; file disappears from list; busy cursor never ends | Batch auto-tag / UI | P1 | Not confirmed upstream (4 "me too" reports). *(source)* `autotagmatchwindow.py:238-294`: the archive is appended to `matched_comics` (and therefore removed from the list) even when writing failed; `ComicRack.write_tags` swallows all exceptions and returns `False` (`comicapi/tags/comicrack.py:123-131`) so the reason is lost; the override cursor set in line 280 is only restored inside the tag loop (never restored with zero write formats or on exception). Filename parsing is called with fewer options than in the batch run (line 259-264). | Manual match resolution must use the same "apply match" service as auto-tag, return a per-file status with reason, remove a file from the pending list only after a verified write, release any busy state in `finally`, apply the same filename-parsing options everywhere. |
| [#836](https://github.com/comictagger/comictagger/issues/836) | Crash when saving a duplicate credit entry | Metadata / UI | P2 | *(source)* `GenericMetadata.add_credit` silently drops duplicates (normalized person + role, `comicapi/genericmetadata.py:456-485`) while the Qt credit table still contains the row; model and view diverge and `update_credit_colors` (`taggerwindow.py:1390-1406`) dereferences a `None` item -> `AttributeError` -> crash. | Credits are edited on a single list model bound to the UI; duplicates (NFKD + case-insensitive person+role) are detected when entered and either merged (OR the "primary" flag) or rejected with a message. Never crash. |
| [#854](https://github.com/comictagger/comictagger/issues/854) | App shuts down while saving (macOS 27 beta) | Save / infrastructure | P1 | Unknown. Maintainer suspects a third-party talker plugin that fails to load; reporter says it also crashes without plugins. | Saving is crash-safe (KI-REQ-02, KI-REQ-03): exceptions are caught per file, logged with path and stack trace, shown to the user; the original archive stays intact (temp file + atomic replace). Failure of an optional component (metadata source) must not affect saving. Blazor: use error boundaries and server-side handling so one failed operation never terminates the circuit. |
| [#843](https://github.com/comictagger/comictagger/issues/843) | 1.6.0b6-b9 freeze/crash when opening settings | Settings / images | P2 | Not confirmed. Log shows `imagefetcher` "unable to identify cached image" for the Comic Vine logo. *(source)* the settings window loads source logos through `ImageFetcher`; corrupt cache entries are reported but never deleted (`imagefetcher.py:96-106`); `requests.get` without timeout (`imagefetcher.py:112-114`). | Settings page performs no blocking network or image work (logos are static assets). All HTTP calls have timeouts. Corrupt cache entries are purged automatically (KI-REQ-14). |
| [#819](https://github.com/comictagger/comictagger/issues/819) | Overlapping dialogs during first run | UI | P3 | Qt modal dialogs opened concurrently; upstream PRs #844/#847 add a dialog queue. | One modal service with a queue; first-run notices sequenced; informational messages as non-blocking toasts. |
| [#717](https://github.com/comictagger/comictagger/issues/717) | Filename too long should fail gracefully and move on | Rename | P2 | *(source)* `filerenamer.py:405-416`: every template component is sanitized with `pathvalidate` (truncated to 255) and the extension is appended **afterwards**, so the basename can exceed NAME_MAX (255 bytes on Linux) or Windows MAX_PATH. The OSError is shown in a modal dialog per file, the batch becomes unresponsive. | Length budget per platform including extension and (Windows without long-path support) the full path; truncate the variable part on a grapheme boundary, measuring UTF-8 bytes on Linux. Preview flags over-long names before executing. Batch rename isolates per-file errors, continues and shows a summary (KI-REQ-03). |
| [#701](https://github.com/comictagger/comictagger/issues/701) | ".cbr is not a comic archive" error | Archive | P2 | *(maintainer)* old version without required RAR dependencies. *(source)* when no archiver accepts the file, every reason (missing RAR tool, corrupt file, no images) ends in the same message (`cli.py:689-691`, `comicapi/comicarchive.py:147-157,208-216`). | Built-in managed RAR/CBR reading (no external unrar). Distinct error messages: unsupported format / corrupt or unreadable archive / archive contains no images / permission denied / file vanished (KI-REQ-10, KI-REQ-11). |
| [#692](https://github.com/comictagger/comictagger/issues/692) | Stuck at auto-identify when the Comic Vine API limit is reached | Comic Vine | P2 | *(source)* the vendored pyrate-limiter is used with `delay=True` (`comicvine.py:722`) and 100 requests/hour for the default key (`comicvine.py:164-165`); once the bucket is empty every request sleeps silently; HTTP 429/420 is retried with 10 s sleeps up to 4 times (`comicvine.py:739-751`); `IssueIdentifier` converts every `TalkerError` into "no match" (`issueidentifier.py:573-575,599-601`). | One process-wide rate limiter per API key shared by all users/sessions (KI-REQ-06); UI shows "waiting for rate limit (n s)" with cancel; configurable maximum wait after which the item ends with status `RateLimited` (not `NoMatch`); honour `Retry-After`; never report network or rate-limit errors as "no match". |
| [#318](https://github.com/comictagger/comictagger/issues/318) | Improve unicode handling when searching (label bug) | Search / identification | P2 | *(source)* `comicapi/utils.py:500-518` `sanitize_title`: NFKD + drop combining marks works for accents, but letters without decomposition (ae-ligature, o-slash, l-stroke, d-stroke) stay, non-Latin scripts are sent unchanged, and article removal (`utils.py:462-497`) can reduce titles such as "It" or "The" to an **empty** query. Matching is difflib ratio on sanitized strings; aliases are only checked in the identifier (`issueidentifier.py:485-488`). | One normalization function for query and comparison (KI-REQ-09): NFKD, remove `Mn`, casefold, transliterate common Latin special letters/ligatures, normalize punctuation/whitespace. Never send an empty query (fall back to the raw title). Match against name **and** aliases. Tests with accented, CJK and Cyrillic titles. |
| PR [#855](https://github.com/comictagger/comictagger/pull/855) (no issue) | Crash on corrupt page image during identification | Identification / images | P1 | *(PR description, confirmed in source)* `Image.open` is lazy; the real decode happens in `_crop_border` -> `im.convert("RGB")` (`issueidentifier.py:248`) outside any try/except; the `OSError` aborts the whole CLI run (same family as closed #817). | Decode images completely inside the error-handled block; a corrupt page is skipped with a warning; identification of the other pages/files continues (KI-REQ-03). |
| [#820](https://github.com/comictagger/comictagger/issues/820) (labelled feature, maintainer: "an issue on at least some code") | ZIP files with `.cbr` extension are not renamed to `.cbz` on export | Archive / export | P3 | *(source)* `ComicArchive.export_as_zip` returns `True` without doing anything when the content already is ZIP (`comicapi/comicarchive.py:462-465`); CLI `export` logs "Archive is already a zip file" (`cli.py:632-634`); the wrong extension stays. Only rename with "auto extension" fixes it. | Detect the format by content, never by extension; show a "extension does not match content" marker; one-click "fix extension" (.cbr -> .cbz for ZIP content), applied automatically during rename and export (respecting KI-REQ-07). |

Open issues with label `bug` that are pure GUI/packaging matters are covered above only
where a generic lesson exists (#819). Feature-like open issues are in Section 5/6.

---

## 2. Closed bugs - regression requirements for the port

Each row condenses one or more closed issues into a requirement the port must satisfy.
These are fixed upstream (or closed as "not planned"), but the same traps exist for any
re-implementation.

### 2.1 Archives (ZIP / RAR / 7z / folders)

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #818 (closed *not planned*), #788 | Malformed RAR crashes the app (`ValueError` from `rarfile` not caught, wrong exception class name). Still present in source: `comicapi/archivers/rar.py:353-356` only catches `OSError`/`rarfile.Error`. | Every exception thrown by an archive library while opening/listing/reading is mapped to "corrupt archive" for that file only (KI-REQ-03/-11). Fuzz test with truncated/corrupt CBZ/CBR/CB7. |
| #817, #732, #6 | Corrupt or empty image data crashes identification/cover widget; one PIL error aborted a whole batch. | Image decoding is always guarded; placeholder image for undecodable pages; batch continues. |
| #752, #781, #569, #649 | Archives containing only BMP (or WebP/AVIF/JXL) pages were "not a comic archive". | Page detection by a documented extension list (jpg, jpeg, png, gif, webp, avif, bmp, tif, tiff, jxl, heic/heif as far as decodable); an archive with page files that cannot be decoded is still a comic archive, the page just shows a placeholder. |
| #710 | CBZ with images inside a sub-folder became unreadable after saving tags ("filename mismatch" between central directory and local header). | Adding/replacing ComicInfo.xml must not touch other entries (names, flags incl. UTF-8 flag, timestamps, compression); round-trip tests with nested folders, non-ASCII names (CP437 vs UTF-8 flag) and ZIP64. |
| #478 | Repeated saves produced multiple `ComicInfo.xml` entries (cause in thread was a NAS permission problem, but duplicate entries are possible: see SRC-08). | ComicInfo.xml entry lookup is case-insensitive and root-only; an existing entry is replaced, never duplicated; if several exist, read the root one and remove the duplicates on write (with log). |
| #548 | CBZ with a ZIP archive comment crashed on load. | Archive comment reading is tolerant (any encoding, any length); failures only produce a warning. |
| #461 (not planned) | Users reported CBZs "corrupted after tagging" and asked for not rewriting archives. | Writes are atomic (KI-REQ-02); optional sidecar mode (Section 5, #851). |
| #696 | Export CBR to ZIP failed on macOS ("no readable archives") although tagging the CBR worked. | Export works for every archive the app can read; it is a pure copy of all entries (with sanitized names, KI-REQ-07) plus verification of the result before an optional delete of the original. |
| #753, #742, #741, #655, #657, #596, #584, #535, #3, #25 | Endless problems with the external `rar` binary (not detected, path not saved, wrong syntax, exit code 9, read-only CBR, temp files flagged by antivirus #697). | No external RAR tool. CBR/RAR (and CB7 if write support is not implemented) are **read-only**; writing tags to such files requires an explicit, user-confirmed conversion to CBZ (KI-REQ-10). |
| #60 | Page files with apostrophes in their names did not load. | Archive entry names are used verbatim, never passed through a shell, glob or regex. |
| #449, #571, #777 | `[e-b]` in folder names crashed folder loading (glob/regex interpretation); wildcards did not work on Windows. | Paths are never interpreted as patterns unless the user explicitly enters a pattern in a dedicated filter field; pattern matching implemented in-app (not shell). |
| #187, #19 | Selecting a file that was moved/renamed outside the app crashed it; auto-tag hung on such a file. | The file list tolerates vanished/renamed files (status "missing", re-scan action); a missing file in a batch yields `ReadFailed` and the batch continues. |
| #705, #695 (not planned), #694 | Cover could not be placed first because of filename sorting; page order changes were lost on save; reordering was allowed when it should be disabled. | Deterministic natural sort for archive order (SRC-19); display order stored in ComicInfo `<Pages>` and preserved on every save; the page editor only offers reordering where the target format can store it. |
| #126 | Unparseable XML crashed the app without naming the file. | Every error message names the file (KI-REQ-11). |

### 2.2 ComicInfo.xml mapping (ComicRack / Anansi ComicInfo 2.x)

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #185 | Saving removed unknown elements (incl. foreign namespaces) from an existing ComicInfo.xml. | Writer starts from the existing document and preserves unknown elements, attributes and namespaces. |
| #232, #36 | Page type spelled "Advertisment" in the ComicInfo schema vs. "Advertisement" in code; crash / false "unsaved changes". | Reader accepts both spellings (and unknown page types as raw strings); writer uses the schema spelling. |
| #805, #761, #261 (open FR), #621 | `<Tags>` not written; GTIN missing; StoryArcNumber missing; "Other tags" written but not read back. The built-in `cr` writer in the reference source still has no `Tags`, `GTIN`, `Translator`, `StoryArcNumber` mapping (`comicapi/tags/comicrack.py:39-82`). | Implement ComicInfo 2.1 (Anansi) completely, incl. `Tags`, `GTIN`, `Translator`, `StoryArcNumber`, `MainCharacterOrTeam`, `Review`, `Count`, `AlternateCount`; round-trip test for **every** field (write -> read -> equal). |
| #525 | Written ComicInfo.xml failed schema validation. *(source)* new elements are appended at the end (`ET.SubElement`), ignoring the `xs:sequence` order. | Writer emits elements in XSD sequence order and valid enum values (`Manga`, `BlackAndWhite`, `AgeRating`); validation test against the official XSD. |
| #617 | Values containing commas (e.g. "Infinity, Inc.") are split on read. Maintainer: ComicRack only supports commas. | Keep comma separation for compatibility, but warn in the UI when a list value contains a comma; never silently split values that came from a single online field when writing. |
| #853, #509 | `-m web_links` appended instead of replacing; source URL written both to `Web` and into the summary. | Explicit edits of list fields replace the list (merge only when the user selects "add"); source URL only in `Web`. |
| #470 | "Tagged with ComicTagger" note missing when overwrite was enabled (Mylar relies on it). | The tagging note (source, issue id, timestamp) is always written to `Notes` when an online match is applied; format documented; user text in Notes is preserved (see SRC-18). |
| #810, #822 | Quick-tag saved a ComicInfo.xml from which only Notes was readable; "Save complete" although nothing usable was saved; "list index out of range" when loading. | After every write the file is re-read and compared with what was intended (verification step); mismatch = `WriteFailed`. |
| #614, #644, #183 | HTML formatting stripped on manual save; `remove_html_tables` ignored during auto-tag; enumerations flattened. | One HTML-to-text conversion (KI-REQ-14) applied consistently in all paths (manual, auto-tag, batch); conversion is idempotent so re-saving does not change text. |
| #1, #2, #795, #602, #587, #11 | Credits not shown / lost; one person with multiple roles lost roles; duplicate credits with Comic Vine id suffixes; crashes on `None` credits. | Credit model: (person, role, primary, language); one entry per person+role; multi-role persons produce multiple entries; null-safe; credits round-trip through ComicInfo (Writer, Penciller, Inker, Colorist, Letterer, CoverArtist, Editor, Translator). |
| #21 | Tags written by other tools were not read. | Tolerant reader: BOM, encoding declaration, whitespace, mixed case booleans, empty elements. |

### 2.3 Metadata merge and saving semantics

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #524, #780 | Auto-tag overwrote existing values although users expected "keep existing"; `add_missing` still changed the series name (linked to "ignore leading numbers" mutating the series, see SRC-01). | KI-REQ-01. Identification may transform the search terms but **never** the metadata that is written. |
| #499, #498, #739 | Series start year / series name missing after CLI auto-tag; summary showed issue id as series id. | Applying a match always fills series name, series id, issue id, start year (if setting), publisher; result summary shows correct ids. Integration test against recorded Comic Vine responses. |
| #658 | `--skip-existing-tags` logic reversed. | Boolean options have positive names and tests for both values. |
| #26, #38, #562, #563 | Read-only files or permission-denied (OneDrive) produced silent failures or misleading errors. | Writability (file and directory) is checked before identification/writing; status `WriteFailed` with the OS error text. |

### 2.4 Filename parsing and issue numbers

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #639 | Complicated parser: "1/2" character caused an infinite loop and unbounded memory. | Parser must be total: bounded loops, every rune consumed; fuzz test with random Unicode filenames and a timeout. |
| #672, #652, #542, #543 | Leading apostrophes dropped, `+` mishandled, trailing period added, "Karl May" split into series and title, letter-prefixed numbers (#S01) put into series. | Regression test corpus (port the upstream `testing/filenames.py` cases plus these). |
| #496, #45, #454, #523, #13 | 4-digit issue numbers not found; empty/int issue numbers crashed; year compared as str vs int; start year `None` crashed formatting; `KeyError publish_year`. | Strongly typed model (issue number = string with parsed numeric part; years = int?), null-safe everywhere. |
| #15, #30, #22, #758 | Year ranges "(2011-)", periods in series names ("A.I."), roman numerals, special chars such as infinity sign broke search or downstream readers. | Covered by KI-REQ-09 normalization and parser test corpus; renamer replaces characters that common readers cannot handle (configurable replacement table). |
| #475 | Sorting by issue number was lexical (7, 67, 62, 6). | All issue-number sorting uses the parsed numeric value plus suffix (natural order). |

### 2.5 Rename

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #184, #68 | Quotes and other characters invalid on Windows crashed / stopped batch rename. | Sanitization for the **server's** platform, plus optional "strict/universal" mode. |
| #7, #513, #574, #590, #423, #446, #447 | Month == 3 not renamed; empty zero-padding crashed; preview showed raw template; CLI rename did nothing; missing settings crashed the rename window. | Template engine validated on input (unknown fields rejected with message, SRC-06); numeric settings validated with defaults; preview = exactly what will be executed. |

### 2.6 Comic Vine, cache, images

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #688, #13 | `'NoneType' object is not subscriptable` in the Comic Vine talker when fields are `null`. | Null-safe DTOs for every Comic Vine field (SRC-21). |
| #51, #613, #677 | Rate-limit errors; users asked for a configurable delay. | KI-REQ-06. |
| #501, #689, #434, #485, #514, #515 | Comic Vine blocked the user agent; API key reported invalid; empty key/URL not applied; talker settings not saved. | API key and base URL configurable (empty = default), validation via a "test key" call that distinguishes invalid key / blocked / network error; a proper User-Agent with version. |
| #455, #507, #801, #807, #675 | Wrong cover shown in issue selection; covers not loading (new image URL format not decodable). | Image cache keyed by URL, content-type checked, decode errors logged with URL; UI binds cover to the issue id it was requested for (no race between async loads). |
| #41, #832, #517 | "no such table: Images" after cache problems; "Clear cache" deleted the image folder without recreating it (DB file still open on Windows). | Cache clear closes all handles, recreates schema and folders; cache self-heals if schema missing (KI-REQ-05/-14). |
| #448, #638 | Auto-tag picked the wrong of two "#0" issues; year matching too strict (cover date vs store date). | Year tolerance configurable (default +/-1); duplicates of the same issue number in one series are always reported as `MultipleMatches` unless cover score decides clearly. |
| #9, #456, #755, #480 | CLI found no match where the GUI did; auto-tag found nothing although manual search worked. | Exactly one identification service used by UI, batch and any API; same defaults everywhere. |

### 2.7 Infrastructure, settings, concurrency

| GH | Problem upstream | Requirement for the port |
|---|---|---|
| #772, #445 | Parallel instances crashed on log rotation (file locked). | Server-wide thread-safe logging (Serilog/Microsoft.Extensions.Logging with shared file sink); no per-operation log files. |
| #572, #768, #516 | Segfaults / threading warnings / missing attribute during online search (worker threads touching UI objects). | All long-running work in background services; UI updates only via the Blazor dispatcher (`InvokeAsync`); no shared mutable state between user sessions (KI-REQ-12). |
| #687, #32, #567, #700 | Old settings referencing a removed tag format prevented start; settings file of null bytes crashed; `Path` not serializable; settings warnings in CLI. | Config loading is tolerant: unknown keys ignored with a warning, invalid values replaced by defaults, corrupt file -> defaults + warning, never a crash (KI-REQ-13). |
| #813, #811, #127 | CLI crashed with `AssertionError` when no match was found; unclear "CLI mode failed"; Windows CLI returned before finishing. | No assertions on user data paths; every outcome is a status with message; if a CLI/HTTP API is offered it returns only after completion with meaningful exit/status codes. |

---

## 3. Additional defects found in the reference source

Found while locating the causes above. Not (or not in this form) reported upstream; the port
must not copy them.

| ID | Location | Defect | Requirement |
|---|---|---|---|
| SRC-01 | `comictaggerlib/tag.py:61-64`, `autotagprogresswindow.py:142-151` | `identify_comic` sets `md.year = None` and strips leading digits from `md.series` **on the caller's metadata**; the same object is later merged and written, so the file loses its year / gets a changed series name (explains #780). | Identification works on a copy of the search terms. |
| SRC-02 | `tag.py:105-119` + `md.py:36-37` | When fetching the issue details fails, `ct_md` is empty, but `prepare_metadata` always returns `is_empty=False`, so the `is_empty` check never triggers: the file is written with only local data plus the "Tagged with" note; with "clear tags" enabled the existing tags are wiped. | A failed detail fetch ends with status `FetchFailed` and nothing is written. |
| SRC-03 | `cli.py:503-515` | "Assume issue 1" sets `query_md.issue` but `md` is passed to `identify_comic`, so the option has no effect in the CLI. | Option applied to the search terms in every code path. |
| SRC-04 | `cli.py:640,672-676,691`; `cli.py:97-107` | `export` returns `Status.success` also when the export failed; not-a-comic result reports `Action.rename` for any command; `self.output` called with printf-style args; `print` with no files ignores its own return code. | Honest status/exit codes; tests per command. |
| SRC-05 | `filerenamer.py:346-362` | `md_dict = vars(md)` is the live `__dict__`: rendering a file name zero-pads `md.issue` and injects helper keys (`month_name`, `credit_*`) into the metadata object. | Renderer works on an immutable view/copy. |
| SRC-06 | `filerenamer.py:331-335,368-369,405-416` | Unknown template fields produce literal `{field}` in file names; invalid dates (month 13, 31 Feb) raise and abort the rename; components `.`/`..` produced from metadata (e.g. series "..") are not rejected, so a rename can leave the target directory. | Template validated before use; invalid dates degrade to empty values; every resulting path is normalized, must not contain `.`/`..` components and must stay inside the allowed roots (KI-REQ-07). |
| SRC-07 | `cli.py:609-617`, `comicapi/utils.py:548-555` | Case-only renames on case-insensitive file systems (Windows, macOS) produce "name (1).cbz" because `unique_file` sees the source file itself. | Detect same-file targets (case-insensitive compare / file id) and perform a two-step rename. |
| SRC-08 | `comicapi/archivers/zip.py:69-82`, `comicapi/tags/comicrack.py:94` | ComicInfo.xml is written in place (append + repack) - not atomic, a crash or full disk corrupts the archive; the entry lookup is case-sensitive, so an existing `comicinfo.xml` is kept and a second `ComicInfo.xml` added. | KI-REQ-02; case-insensitive entry handling. |
| SRC-09 | `comicapi/archivers/zip.py:33-34` | Encoding detection for ZIP comments compares chardet confidence (0..1) with `> 60`, so it is never used and non-UTF-8 comments become mojibake. | Comment decoding: UTF-8 if valid, else detected/legacy code page; preserve raw bytes when re-writing. |
| SRC-10 | `comicapi/archivers/rar.py:241-246` (also `zip.py:128-136`) | Copying/exporting archives writes entry names unsanitized below a temp directory; names containing `../` or absolute paths escape it (zip-slip). | All entry names normalized; entries resolving outside the target are rejected and reported (KI-REQ-07). |
| SRC-11 | `comicapi/archivers/rar.py:353-356` | Only `OSError`/`rarfile.Error` caught when opening RAR files (root cause of #818). | See 2.1. |
| SRC-12 | `comicapi/comicarchive.py:379` | Archive hash is computed with the file opened read/write (`"b+r"`): fails on read-only files and shares, locks the file on Windows. | Open read-only, shared read. |
| SRC-13 | `comicapi/comicarchive.py:236-244,392-410` | `write_tags` mutates the caller's metadata and re-reads and decodes every page (for size/double-page detection) for each tag format written; very slow on large archives (cf. #728 slow scan). | Page info computed once per archive version and cached; decoding header-only where possible; metadata passed by value. |
| SRC-14 | `comicapi/tags/comicrack.py:103-111,172-185,329`; `comicapi/utils.py:444-459` | Any exception while reading (e.g. an unparsable URL in `<Web>`) is swallowed and the **whole** document is returned as empty. A later save starts from the existing XML and `assign()` deletes every element whose value is empty, wiping the file's metadata. | Per-field tolerant parsing (invalid value kept as raw string + warning); if reading failed, writing is blocked until the user confirms; never delete elements because a read failed. |
| SRC-15 | `comicapi/tags/comicrack.py:123-131,172-185` | Write errors are swallowed (`except Exception: ...`) and return `False` without a reason (explains "save seemed to fail" reports such as #811/#586); falsy values (0, 0.0, False) delete the element; `BlackAndWhite` can only be "Yes" or absent. | Errors propagate with message; zero values are valid values; booleans written as schema enums. |
| SRC-16 | `comicapi/utils.py:403-427` | `xlate_int`/`xlate_float` drop every character except digits and `.`: "-1" -> 1, "1/2" -> 12, "1,5" -> 15. Used for Count, Volume, Year, Day, Month, ratings. | Strict, culture-invariant number parsing; invalid input -> null + warning. |
| SRC-17 | `comicapi/issuestring.py:56-60` | `IssueString("-")`, `"+"` or `"A-"` raise `IndexError`. | Total issue-number parser with tests for sign-only, fractions (1/2 char), suffixes, prefixes, very long digit strings (no float precision loss). |
| SRC-18 | `comicapi/utils.py:294-299` | `combine_notes` keeps only the text before the last "Tagged with ComicTagger" marker; anything the user wrote after it is deleted. | Replace only the tool's own note line/block; keep all other user text. |
| SRC-19 | `comicapi/utils.py:188-194,358-367` | Page order depends on the platform (ICU, Windows sort or natsort fallback); because ComicInfo `<Pages>` maps by index, page attributes can shift when a file is processed on another OS. | One deterministic, documented natural sort (culture-invariant, case-insensitive, numeric-aware), identical on every OS. |
| SRC-20 | `comictalker/talker_utils.py:49,56,67-69,94,115-120` | HTML cleanup: `<br/>` and `<br />` not converted; table regex without DOTALL; tables without `<th>` raise `IndexError`; the fallback `newstring.replace("{}", "")` result is discarded, leaving literal `{}` in descriptions; braces in text break `str.format`; only three HTML entities decoded. | KI-REQ-14 (real HTML parser, full entity decoding). |
| SRC-21 | `comictalker/talkers/comicvine.py:1030,1046-1066` | `issue.get("character_credits", set())` etc. crash when the key exists with `null` (cf. #688); `md.volume = xlate_int(issue["volume"])` converts a dict; `issue_count` is set from the current `count_of_issues` of an ongoing series and written as ComicInfo `Count`, which readers (Komga, Kavita) interpret as "series complete". | Null-safe DTOs; no volume from the volume object; writing `Count` from Comic Vine is an option (default off for ongoing series). |
| SRC-22 | `comictalker/talkers/comicvine.py:603-621` | In `fetch_comics`, `issue` is unbound when none of the requested ids exists (crash); series info is cached only for the last issue of the batch. | Correct batching; deleted ids reported as "not found". |
| SRC-23 | `comictalker/talkers/comicvine.py:449-471,482-484` | Lookup by series + number: the cached path ignores the year filter and compares raw strings, while the online path filters `cover_date` year..year+1; first run and cached run return different candidates; no tolerance for year-1. | Same filter semantics for cached and online data; normalized issue-number comparison; configurable year tolerance (2.6). |
| SRC-24 | `comictalker/talkers/comicvine.py:719-771` | 401/403/404 end in "Unknown error occurred"; 5xx retried immediately without backoff; 60 s timeout per request. | Error mapping (invalid key, blocked, not found, rate limited, server error) with exponential backoff and cancellation tokens. |
| SRC-25 | `comictalker/comiccacher.py:95-103,300-306` | SQLite connection per thread, never closed; not designed for concurrent multi-user access; timestamp not refreshed on partial upsert. | Thread-safe cache (Microsoft.Data.Sqlite with WAL or EF Core, short-lived connections), timestamp updated on every write. |
| SRC-26 | `comictaggerlib/imagefetcher.py:79-83,112-114,187-191` | No HTTP timeout and no status check (an HTML error page is "an image"); replaced cache entries leave orphan files; `clear_cache` deletes the DB without recreating the table; absolute paths stored. | Bounded, self-healing image cache (KI-REQ-14). |
| SRC-27 | `comictaggerlib/issueidentifier.py:284-288,535-543,566-601` | One failing candidate (e.g. a missing alternate cover) discards **all** candidates; network errors become "no match". | Per-candidate error isolation; distinct statuses (KI-REQ-04). |
| SRC-28 | `comicapi/comicarchive.py:221-229` | `read_tags` returns the cached metadata instance; callers mutate it (SRC-01), corrupting the cache. | Metadata objects returned by value / immutable records. |

---

## 4. Cross-cutting requirements (KI-REQ)

| ID | Requirement | Derived from |
|---|---|---|
| KI-REQ-01 | **Merge order and "clear" semantics**: existing tags -> filename (setting: add-missing or overlay) -> online match (setting: overlay / add-missing, lists merge or replace; optional "clear existing" applies only to this step and only when a match is applied) -> explicit user edits/bulk values (always last). Search-term transformations never touch the metadata that is written. | #845, #524, #780, SRC-01, SRC-02 |
| KI-REQ-02 | **Atomic, verified writes**: write to a temp file in the same directory, flush, verify (re-open and re-read ComicInfo), then atomic replace; on failure the original is untouched. Optional preservation of the original modification time. | #854, #461, #710, #810, #822, SRC-08 |
| KI-REQ-03 | **Per-file error isolation** in every batch (auto-tag, rename, export, bulk edit): one failing file never aborts the batch; summary at the end; cancel supported. | #6, #717, #817, #818, #855, #19 |
| KI-REQ-04 | **Explicit result status** per file: `Success`, `NoMatch`, `LowConfidence`, `MultipleMatches`, `FetchFailed`, `RateLimited`, `ReadFailed`, `WriteFailed`, `Skipped`, `Cancelled` - with message. UI actions (remove from list, retry, manual selection) depend only on this status. | #841, #815, #692, #813, SRC-02, SRC-27 |
| KI-REQ-05 | **Cache** with configurable TTL per entity, "refresh from source" bypass, timestamp on every write, self-healing schema, safe "clear cache" while the app runs. | #846, #826, #832, #41, SRC-25 |
| KI-REQ-06 | **Rate limiting**: one shared limiter per API key across all sessions; visible waiting state with cancel; max-wait setting; `Retry-After` honoured; limits configurable (custom URL / mirror may disable). | #692, #51, #613, #839 |
| KI-REQ-07 | **File-system safety**: every path the app reads, writes, renames to or exports to must resolve (after normalization and symlink resolution) inside the roots configured in the config file; archive entry names and rename templates cannot escape a target directory; case-only renames supported. | user requirement, SRC-06, SRC-07, SRC-10 |
| KI-REQ-08 | **Robust parsing**: null-safe source DTOs, tolerant ComicInfo reader that never discards a document because of one bad field, strict number parsing, total issue-number and filename parsers (fuzz tested). | #688, #13, #45, #639, SRC-14, SRC-16, SRC-17 |
| KI-REQ-09 | **Unicode normalization** for search and matching (see #318 row); never an empty query. | #318, #34, #30, #22 |
| KI-REQ-10 | *(amended by `docs/plans/01-7zip-integration.md`: RAR/CBR, 7z/CB7, TAR/CBT through the admin-configured 7-Zip console tool instead of a managed library; 7z/TAR writable through 7-Zip; RAR read-only -> confirmed conversion to CBZ (default) or CB7; missing 7-Zip -> status `Unsupported`)* **Archive support**: ZIP/CBZ read+write; RAR/CBR and 7z/CB7 read via managed library; writing to non-ZIP formats only via explicit conversion to CBZ; format detected by content; extension mismatch shown and fixable. | #701, #753 ff., #820, #752 |
| KI-REQ-11 | **Error messages** always name the file and the concrete reason (OS error, parser error with position, HTTP status). | #126, #811, #701, SRC-15 |
| KI-REQ-12 | **Concurrency**: multi-user server; background work via hosted services/queues; UI updates through the Blazor dispatcher; no shared mutable per-user state; one archive is never written by two operations at the same time (per-path lock). | #572, #768, #772, #445 |
| KI-REQ-13 | **Configuration robustness**: unknown/removed keys ignored with warning, invalid values -> defaults, corrupt file -> defaults + warning, never a startup crash. | #687, #32, #567 |
| KI-REQ-14 | **HTML and image handling**: descriptions converted with a real HTML parser (paragraphs, `<br>` variants, lists, headings, tables as text or removed per setting, all entities); idempotent. Image fetches with timeout, status/content-type check, corrupt entries purged, bounded cache size. | #614, #644, #183, #509, #843, #801, SRC-20, SRC-26 |

---

## 5. Feature requests worth taking (cheap and clearly valuable)

| GH | Request | Why / how in the port |
|---|---|---|
| [#851](https://github.com/comictagger/comictagger/issues/851) | Export ComicInfo as an external XML file instead of modifying the archive | Very relevant for server-side, possibly read-only or archival shares. Option "sidecar mode": write `<archive name>.xml` (or `ComicInfo.xml` per folder) next to the archive; reading prefers embedded tags, falls back to sidecar (configurable). Must respect KI-REQ-07. |
| [#820](https://github.com/comictagger/comictagger/issues/820) | Automatically rename ZIP files with `.cbr` extension to `.cbz` | See Section 1; cheap once format detection is by content. |
| [#233](https://github.com/comictagger/comictagger/issues/233), [#612](https://github.com/comictagger/comictagger/issues/612), #31 | Populate by a known Comic Vine id; reuse the id stored in existing tags | Fetch-by-issue-id already exists in the talker. Offer an "Issue ID / Comic Vine URL" field in the search dialog, and in auto-tag use the id found in Notes (`[Issue ID n]`) or in the `Web` link to re-fetch without search. |
| [#726](https://github.com/comictagger/comictagger/issues/726) | Check presence of tags | File list column "has ComicInfo" + filter; per-file status in any API. |
| [#839](https://github.com/comictagger/comictagger/issues/839) | Disable/raise the rate limiter (e.g. for a local Comic Vine mirror) | Configuration only (KI-REQ-06). Default limits stay for the official API. |
| [#603](https://github.com/comictagger/comictagger/issues/603) | Use publisher when auto-tagging | The existing publisher filter is an exclusion list; add an optional "preferred/required publisher" (from the file's existing Publisher or user input) as a filter or score bonus. |
| [#234](https://github.com/comictagger/comictagger/issues/234) | Populate series name only | Generalize: when applying an online match the user can choose which fields to take (per-field checkboxes, remembered as a preset). |
| #638 (closed) | Year tolerance in auto-tag | Configurable +/- years (default 1) - see 2.6. |
| [#576](https://github.com/comictagger/comictagger/issues/576) | Renaming templates | Several named rename templates in the configuration, selectable per run. |
| [#23](https://github.com/comictagger/comictagger/issues/23), [#757](https://github.com/comictagger/comictagger/issues/757) | Bulk/batch editing, copy metadata between files | Natural fit for a web UI: select files, set/clear fields, apply (goes through KI-REQ-01 step "explicit user edits" and KI-REQ-03). Medium effort, high value. |
| [#261](https://github.com/comictagger/comictagger/issues/261) | StoryArcNumber (ComicInfo 2.1) | Part of full ComicInfo 2.1 support (2.2). |
| derived from #851 | Preserve file modification time on write | Cheap option in KI-REQ-02. |

## 6. Open items deliberately ignored

| GH | Title | Reason |
|---|---|---|
| #856 | Making an official release | Project management. |
| #783 | Metron support removal | Announcement; Metron was removed upstream because the tool caused load problems for the free service. The port does not include a Metron source. |
| #765 | How to sponsor? | Not technical. |
| #725 | Universal dmg for macOS | Packaging. |
| #668 | scaling support | Qt-specific. |
| #678 | New syntax for CLI | Port has no CLI in scope (may be revisited). |
| #625 | Scraper for bedetheque | New metadata source, not cheap. |
| #748 | Generate tags for sequences on the grid in one query | Unclear/large. |
| #751 | Pull issue cover from Comic Vine into the archive | Possible later (cover images are already cached); modifies page content, not cheap to do safely. |
| #702 | Jump to next series if not found | Covered partially by manual selection; not cheap. |
| #519 | Checkbox for auto-tag "search online or not" | Web UI separates "apply filename/edits" from "auto-tag online" anyway. |
| #438 | Store date | Not part of ComicInfo 2.1; would need a non-standard field. |
| #367 | Process low-confidence covers a second time | Algorithmic research. |
| #76 | Store upstream raw API feeds within cbz | Pollutes archives; not cheap. |
| #75 | Export/import average-hash database | Large feature. |
