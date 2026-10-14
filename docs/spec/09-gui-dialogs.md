# 09 - GUI dialogs (online search, auto-tag, rename, settings, template help)

Status: porting specification for the Blazor Server port of ComicTagger.
Source files covered (relative to `reference/comictagger`):

| Python / Qt source | Purpose |
|---|---|
| `comictaggerlib/seriesselectionwindow.py` + `ui/seriesselectionwindow.ui` | Online search: list of series matching a search string, cover preview, description, auto-identify |
| `comictaggerlib/issueselectionwindow.py` + `ui/issueselectionwindow.ui` | List of issues of one series, cover preview, pre-selects the wanted issue number |
| `comictaggerlib/matchselectionwindow.py` + `ui/matchselectionwindow.ui` | Choose among several identifier candidates for ONE archive (used by "Auto-Identify" in the series window) |
| `comictaggerlib/autotagstartwindow.py` + `ui/autotagstartwindow.ui` | Options dialog before a batch auto-tag |
| `comictaggerlib/autotagprogresswindow.py` + `ui/autotagprogresswindow.ui` | Batch auto-tag worker thread + progress dialog |
| `comictaggerlib/autotagmatchwindow.py` + `ui/autotagmatchwindow.ui` | Post-batch review of archives with multiple/low-confidence matches |
| `comictaggerlib/renamewindow.py` + `ui/renamewindow.ui` | Rename preview + execution |
| `comictaggerlib/settingswindow.py` + `ui/settingswindow.ui` + `ui/TemplateHelp.ui` | Settings dialog (all tabs), filename-parser test, rename template test, template help |
| `comictaggerlib/ui/talkeruigenerator.py` | Generates the per-metadata-source settings tabs from the talker's settngs definitions |
| `comictaggerlib/progresswindow.py` + `ui/progresswindow.ui` | Simple "Issue Identification" progress/log dialog (used by the series window's Auto-Identify) |

Conventions used in this document:

* "Original" = the Python/Qt behaviour. "Port" = required behaviour of the C# / Blazor implementation.
* Where the original is buggy the port MUST implement the fixed behaviour described under **Port requirement** and in the
  "Known bugs & fixes" section at the end. Anything not called out as a bug must be reproduced faithfully.
* Settings are referred to by their settngs dest name, e.g. `Issue_Identifier__series_match_search_thresh`
  (group `Issue Identifier`, setting `series_match_search_thresh`). The settings model itself is specified in the
  settings spec; this document lists every setting that a dialog reads or writes.
* Test vectors live in `docs/spec/testdata/gui-dialogs-*.json` (see section 14).

---

## 0. Web-UI architecture mapping (applies to every dialog)

The Qt app is a single-user desktop app that uses modal `QDialog`s, `QThread` worker threads that emit signals into the
GUI thread, and `QApplication.processEvents()` to keep the UI alive. The Blazor Server port must map this to:

| Qt concept | Port |
|---|---|
| Modal `QDialog` (`exec()` / `open()`) | A Blazor modal component (or routed page) bound to a scoped *session state* object. The result is returned via an `EventCallback`/`TaskCompletionSource<TResult>`. Do not block the circuit thread. |
| `QThread` + `pyqtSignal` | `Task.Run` / `BackgroundService` work item + `IProgress<T>` / event callbacks marshalled with `InvokeAsync(StateHasChanged)`. Every long operation MUST accept a `CancellationToken`. |
| `QProgressDialog` cancel | `CancellationTokenSource.Cancel()`; the worker must actually stop (the original often only hides the dialog, see bugs). |
| `QApplication.setOverrideCursor(WaitCursor)` | A per-component "busy" indicator (spinner) - never global. |
| `OptionalMessageDialog.information/critical/question` | Toast / modal message component. "Don't show again" style checkboxes (when used) persist to the per-user settings. |
| `QSystemTrayIcon` / toast for rate limiting | A toast notification in the browser (see 1.9). |
| `QTableWidget` sorted by click on a header | Sortable grid component (e.g. QuickGrid or MudBlazor `MudDataGrid`); sorting must be on the *data model*, never on displayed strings unless stated. |
| Cover image widget in URL mode | `<img>` pointing to a server endpoint that proxies + caches remote cover URLs (never hot-link the remote URL directly from the browser: API keys may be embedded in URLs, and CORS/mixed content issues). |
| Description `QWebEngineView` / `QTextEdit` | Sanitised HTML rendering (use an HTML sanitizer such as `HtmlSanitizer` (Ganss.Xss) NuGet). Links open in a new tab with `rel="noopener noreferrer"`. |
| File system paths | Server-side paths, restricted to the configured allowed roots. All rename / write operations validate that source and destination are inside an allowed root. |
| Multi-user | Blazor Server can have several users at once. Dialog state is per circuit/session. Batch operations on the same archive must be serialized (per-file lock), see 5.10. |

Threading rule of the original that MUST NOT be copied: several worker threads in the original call Qt GUI functions
(`OptionalMessageDialog.critical`, `QMessageBox`) from the worker thread, which is undefined behaviour in Qt. In the
port, workers never touch UI; they report results/errors through a result object or callback marshalled to the UI.

---

## 1. Online search flow - overview

Entry points (in `taggerwindow.py`, gui-main area; summarised here because they drive the dialogs):

| Main-window action | Call |
|---|---|
| "Search Online" | `query_online(autoselect=False, literal=False)` |
| "Literal Search" | `query_online(autoselect=False, literal=True)` |
| "Auto-Identify" (single comic) | `auto_identify_search()` -> requires a loaded comic, else warning `Automatic Identify Search` / `You need to load a comic first!`; then `query_online(autoselect=True)` |

`query_online(autoselect, literal)`:

1. `issue_number = leIssueNum.text().strip()`.
2. If `autoselect` and `issue_number == ""`: information box, title `Automatic Identify Search`, text
   `Can't auto-identify without an issue number. The auto-tag function has the 'If no issue number, assume "1"' option if desired.`; stop.
3. `series_name = leSeries.text().strip()`; if empty: information box `Online Search` / `Need to enter a series name to search.`; stop.
4. `year = utils.xlate_int(lePubYear.text())`, `issue_count = utils.xlate_int(leIssueCount.text())`
   (`xlate_int`: strip, `""`/None -> null, otherwise remove every char that is not in `1234567890.`, empty -> null, `float()` then
   truncate to int; unparsable (e.g. `"1.2.3"`) -> null).
5. Create `SeriesSelectionWindow(parent, config, current_talker, series_name, issue_number, comic_archive, year, issue_count, autoselect, literal)`,
   window title `Search: '{series_name}' - Select Series`, connect `finished` -> `finish_query`, then `perform_query()`.
   NOTE: the window is NOT shown by `query_online`; it shows itself in `search_complete` when results arrive (see 1.5).
6. `finish_query(result)`: if the dialog was rejected (result code 0) do nothing. Otherwise start a background fetch
   `talker.fetch_comic_data(issue_id=selector.issue_id, series_id=selector.series_id, issue_number=selector.issue_number, on_rate_limit=RLCallBack(..., 60))`
   and on success merge it into the editor form (`prepare_metadata` - metadata area). On `TalkerError` the original shows
   a critical box `"{e.source} {e.code_name} Error"` / `str(e)` from the worker thread (GD-24).

Port flow (functional requirement):

```
[Editor form] --Search Online / Literal / Auto-Identify-->
  [Series Search dialog]  (search runs in background, progress + cancel)
      |-- select row -> lazy-load series details (description, cover, link)
      |-- "Show Issues" / double click -> [Issue Selection dialog]
      |        |-- OK / double click -> result {seriesId, issueId, issueNumber} -> fetch issue -> merge into form
      |        |-- Cancel -> back to Series Search
      |-- "Auto-Identify" -> [Identify progress dialog] -> (single good match -> Issue Selection pre-selected)
      |                                                   (several -> [Match Selection dialog] -> Issue Selection)
      |-- "Re-Search" -> repeat search bypassing cache
      |-- "Filter Publishers" toggle -> re-run filter + ranking on the loaded result
      |-- OK -> (original) result {seriesId, issueId = "", issueNumber}  (see 1.8 / GD-05)
      |-- Cancel -> nothing changes
```

### 1.1 `SearchThread` (background series search)

Constructor inputs: `talker`, `series_name: str`, `refresh: bool`, `literal: bool = False`, `series_match_thresh: int = 90`.

`run()`:
1. `ct_error = False`.
2. `ct_search_results = talker.search_for_series(series_name, callback=prog_callback, refresh_cache=refresh, literal=literal, series_match_thresh=series_match_thresh, on_rate_limit=RLCallBack(on_ratelimit, 10))`.
3. On `TalkerError e`: `ct_search_results = []`, `ct_error = True`, `error_e = e`.
4. `finally`: emit `searchComplete`.

`prog_callback(current, total)` -> emits `progressUpdate(current, total)`.
`on_ratelimit(full_time, sleep_time)` -> emits `ratelimit(full_time, sleep_time)`.
`RLCallBack(callback, interval)` is a NamedTuple `(callback: (float, float) -> None, interval: float)`; the talker calls the
callback when it has to wait for its rate limiter (interval = minimum seconds between two notifications; talker area).

Port: `Task<SeriesSearchResult> SearchSeriesAsync(string seriesName, bool refreshCache, bool literal, int threshold, IProgress<(int current,int total)>, Action<double,double> onRateLimit, CancellationToken ct)`.
The result carries either the list or the `TalkerException`. Non-`TalkerError` exceptions must also be caught and reported
(the original lets them escape the thread - they end up in the global "Oops" box).

### 1.2 `IdentifyThread` (auto-identify one archive)

Constructor: `(ca: ComicArchive, config, talker, md: GenericMetadata)`. Builds
`IssueIdentifierOptions(series_match_search_thresh=Issue_Identifier__series_match_search_thresh, series_match_identify_thresh=Issue_Identifier__series_match_identify_thresh, use_publisher_filter=Auto_Tag__use_publisher_filter, publisher_filter=Auto_Tag__publisher_filter, quiet=Runtime_Options__quiet, cache_dir=Runtime_Options__config.user_cache_dir, border_crop_percent=Issue_Identifier__border_crop_percent, talker=talker, tpb_detection=Issue_Identifier__tpb_detection)`
and `IssueIdentifier(iio, on_rate_limit=RLCallBack(on_ratelimit, 10), output=log_output, on_progress=progress_callback)`.

* `log_output(text)` -> emit `identifyLogMsg(str(text))`.
* `progress_callback(cur, total, image: bytes)` -> emit `identifyProgress(cur, total)` (the image is ignored).
* `run()` -> `identifyComplete.emit(*identifier.identify(ca, md))` i.e. `(Result, list[IssueResult])`.
* `cancel()` -> `identifier.cancel = True`. The identifier then raises `IssueIdentifierCancelled`, which `run()` does NOT
  catch (GD-02).

`issueidentifier.Result` values: `single_good_match`, `no_matches`, `single_bad_cover_score`, `multiple_bad_cover_scores`,
`multiple_good_matches`. `IssueResult` = `(score: Score, series: ComicSeries, md: GenericMetadata)` with
`Score = (score:int, url:str, remote_hash:int, local_hash_name:str, local_hash:int)`; `IssueResult.distance` = `score.score`, or 100 if None.

### 1.3 Series Search dialog - layout (`seriesselectionwindow.ui`, class `SelectSeries`)

Default size 950x600, title `Select Series` (overwritten by the caller with `Search: '{series_name}' - Select Series`).
Resizable, maximizable. Escape = Cancel. The main window's Exit action is attached so the global exit shortcut works.

Left column (fixed 300 px wide):
* `coverImageContainer` 300x450: cover image of the selected series (CoverImageWidget URL mode, cached in `user_cache_dir`).
* horizontal line.
* `lblIssuesSourceName` (rich text, external links clickable): initially `Data Source:`, set to `talker.attribution`
  (base-class default `Metadata provided by <a href='{website}'>{name}</a>`; actual string comes from the talker).
* `lblSeriesLink`: initially `Series Link:`, then `<a href="{escaped url}">Link To Series</a>` or empty (see 1.6).
* `imageSourceLogo` (300 wide, min height 100): talker logo from `talker.logo_url`, no navigation controls.

Right column:
* `leFilter` - line edit, placeholder `Filter`.
* vertical splitter (children not collapsible): `twList` (stretch 7) above `teDescription` (stretch 3, read-only, links clickable).
  If a WebEngine is available `teDescription` is replaced by a web view (port: always render sanitised HTML).
* `twList`: single selection, row selection, 4 columns: `Series`, `Year`, `Issues`, `Publisher`; last column stretches;
  no vertical header; sortable by clicking headers after population.
* Button row: `Auto-Identify` (`btnAutoSelect`), `Re-Search` (`btnRequery`), `Show Issues` (`btnIssues`),
  checkbox `Filter Publishers` (`cbxPublisherFilter`, tooltip `Filter the publishers based on the publisher filter.`),
  `OK` / `Cancel` button box (OK -> accept, Cancel -> reject).

Initial state: `cbxPublisherFilter` = `Auto_Tag__use_publisher_filter`; `update_buttons()` disables Re-Search, Show Issues,
Auto-Identify and OK while the series list is empty (`enabled = bool(series_list)`).

Column sizing after population: columns 1-3 sized to contents, the Series column gets the remaining width and rows grow
in height to show the full (wrapped) series name. In a web grid: let the Series column flex and wrap.

### 1.4 `perform_query(refresh=False)`

1. Create `SearchThread(talker, series_name, refresh, literal, Issue_Identifier__series_match_search_thresh)`; connect
   `searchComplete -> search_complete`, `progressUpdate -> search_progress_update`, `ratelimit -> self.ratelimit`; start it.
2. Create a modal progress dialog: label `Searching Online`, cancel button `Cancel`, range 0..100, title `Online Search`,
   minimum duration 300 ms; `canceled -> search_canceled`.
3. If `refresh` or the thread is still running: open it; else discard it (`progdialog = None`).

`search_progress_update(current, total)`: if a progress dialog exists: `setMaximum(total)`, `setValue(min(current + 1, total))`; all exceptions ignored.

`search_canceled()` (only if a progress dialog exists): log `query cancelled`; disconnect the thread's `searchComplete`
and `progressUpdate`; reject the progress dialog; after 200 ms `reject()` the whole Series dialog (so cancelling the search
closes the series dialog too). The thread itself keeps running (GD-07).

Port: show a progress indicator `Searching Online` with determinate progress when `total > 0`; Cancel cancels the
`CancellationToken` AND closes the Series Search dialog with result "cancelled". Late results of a cancelled/superseded
search must be ignored (compare a search generation counter, GD-11).

### 1.5 `search_complete()` - filtering, ranking, population

Executed in the UI thread when the search finishes.

1. Close/dispose the progress dialog if present.
2. If the search failed (`ct_error`): show a critical message with title `f"{e.source} {e.code_name} Error"` (e.g.
   `Comic Vine Network Error`), text `str(e)` = `f"{source} encountered a {code_name} error. {desc}"`, details = Python
   traceback; return. The Series dialog is never shown in this case and `finished` is never emitted.
   Port: show the error inside the search dialog with a "Retry" button (= Re-Search) (GD-08).
3. `series_list = {x.id: x for x in results}` (ordered dict; a later duplicate id overwrites the earlier value but keeps
   the earlier position - Python dict semantics).
4. **Publisher filter** (only when `use_publisher_filter`, i.e. the dialog checkbox state):
   `publisher_filter = { s.strip().casefold() for s in Auto_Tag__publisher_filter }`; keep a series iff
   `("" if publisher is None else str(publisher).casefold())` is NOT in the set. Exact (case-folded) equality, no
   substring matching, the series' publisher is not stripped. Any exception -> logged `bad data error filtering publishers`, list unchanged.
   Note: if the filter list contains an empty/blank entry, series with no publisher are filtered out.
5. **Ranking**: see 1.5.1.
6. `update_buttons()`.
7. Disable sorting, clear rows, insert one row per series in ranked order (`update_row`, 1.6), re-enable sorting,
   select row 0, size columns (see 1.3).
8. If the list is empty: information box `Search Result` / `No matches found!\nSeriesSelectionWindow` (the
   `\nSeriesSelectionWindow` is a debug leftover - port text: `No matches found!`) and return WITHOUT showing the dialog
   (port: show the dialog with an empty-state message, GD-08).
9. Else if `immediate_autoselect` (the dialog was opened via "Auto-Identify"): show the dialog, then after 10 ms call
   `do_immediate_autoselect()` (sets `immediate_autoselect = False`, calls `auto_select()`).
10. Else show the dialog.

#### 1.5.1 Ranking algorithm

Helper `sanitize_title(text, basic)` (`comicapi/utils.py`, utils area - repeated here because ranking depends on it):

```
text = NFKD(text).casefold()
text = text.replace("'", "").replace('"', "")
if not basic:
    # keep only chars whose Unicode general category starts with L, Z, N or P; replace every P* char by '-'
    text = "".join(c if category(c)[0] != "P" else "-" for c in text if category(c)[0] in "LZNP")
    text = remove_articles(text).strip()
return text
```
`remove_articles(text)`: casefold, split on whitespace (`str.split()` - any Unicode whitespace, runs collapsed), drop words
contained in `["&","a","am","an","and","as","at","be","but","by","for","if","is","issue","it","it's","its","itself","of","or","so","the","the","with"]`
(exact word compare), join remaining words with single spaces. Note: `&` is punctuation (Po), so in full mode it has
already become `-` and is not removed by the article list; `it's` cannot occur after apostrophe removal.

.NET notes: `string.Normalize(NormalizationForm.FormKD)`; Python `casefold()` is not identical to `ToLowerInvariant()`
(casefold maps `ß`->`ss`, `ﬁ`->`fi`, final sigma, etc.) - implement casefold as `ToLowerInvariant()` plus the Unicode
CaseFolding.txt "F" (full) mappings for the handful of affected characters. Category: `CharUnicodeInfo.GetUnicodeCategory`
iterating by `Rune` (not `char`) to handle surrogate pairs. Python `str.split()` whitespace = `char.IsWhiteSpace` plus
`\x1c-\x1f`. Vectors: `testdata/gui-dialogs-sanitize-title.json` (`full` = basic false, `basic` = basic true).

`difflib.SequenceMatcher(None, a, b).ratio()` must be ported exactly (Ratcliff/Obershelp longest-matching-block recursion,
`ratio = 2*M/T` with `T = len(a)+len(b)`, `1.0` when both are empty) including the default `autojunk=True` heuristic:
when `len(b) >= 200`, characters occurring more than `len(b)//100 + 1` times in b are treated as junk ("popular").
Ties in `find_longest_match` are resolved like CPython (earliest i, then earliest j, then extension by junk-adjacent equal chars).
Vectors incl. `quick_ratio`/`real_quick_ratio`/matching blocks: `testdata/gui-dialogs-sequencematcher-ratio.json`.
Implement it once in a shared utility (also used by `titles_match` in the talker / identifier areas).

Original algorithm (reproduced to explain the bugs):

```
sanitized_full  = sanitize_title(series_name, False).casefold()
sanitized_basic = sanitize_title(series_name, True).casefold()
matcher_full  = SequenceMatcher(None, sanitized_basic)   # BUG: swapped (GD-03)
matcher_basic = SequenceMatcher(None, sanitized_full)    # BUG: swapped (GD-03)

score(s)      = matcher_full(seq2 = sanitize_title(s.name, False).casefold()).ratio()
series_list   = stable sort by score DESC

if Issue_Identifier__sort_series_by_year:
    series_list = natsorted(series_list, key=(str(start_year), str(count_of_issues)), reverse=True)   # stable
    #   "None" for missing values; natsort splits digit runs into ints: "2016" -> ("", 2016), "None" -> ("None",)
    #   => ("None",) > ("", n), so series WITHOUT a start year are put FIRST in the descending sort (GD-04)
    # categorisation is (wrongly) nested in this if-block (GD-01):
    category(s):
        ratio_full  = matcher_full (seq2 = sanitize_title(s.name, False).casefold()).ratio()
        ratio_basic = matcher_basic(seq2 = sanitize_title(s.name, True ).casefold()).ratio()
        log "%s: %.3f, %.3f"
        if ratio_basic > 0.9: return 0
        if ratio_full  > 0.9: return 1     # "ensures 'The Joker' is near the top even if you search 'Joker'"
        return 2
    series_list = concat(stable partition by category 0,1,2); log "Length: %d, %d, %d"
```
`Issue_Identifier__exact_series_matches_first` is never read anywhere (GD-01).

**Port requirement - ranking (fixed):**

```
searchFull  = SanitizeTitle(search, basic:false)
searchBasic = SanitizeTitle(search, basic:true)
for each series s (in API order):
    nameFull  = SanitizeTitle(s.Name ?? "", false); nameBasic = SanitizeTitle(s.Name ?? "", true)
    s.RatioFull  = SequenceMatcher(searchFull,  nameFull ).Ratio()
    s.RatioBasic = SequenceMatcher(searchBasic, nameBasic).Ratio()
    s.Category   = s.RatioBasic > 0.9 ? 0 : s.RatioFull > 0.9 ? 1 : 2
order = stable sort by RatioFull DESC                     (ties keep API order)
if sort_series_by_year:
    order = stable sort by StartYear DESC (nulls LAST), then CountOfIssues DESC (nulls LAST)   (ties keep previous order)
if exact_series_matches_first:
    order = stable partition by Category 0, 1, 2
```
* Both settings are independent (each checkbox does what its label says).
* Year/count comparisons are numeric on the integer values.
* `> 0.9` is strict.
* Test vectors: `testdata/gui-dialogs-series-ranking.json` - `expectedOrder` (port, algorithm above) and
  `originalBehaviour` (Python), `expectedScores` per id (`ratioFull`, `ratioBasic`, `category` of the port algorithm,
  ratios rounded to 6 decimals).

### 1.6 Row rendering `update_row(row, series)` and lazy details `_fetch(row)`

| Column | Text | Tooltip | Sort data |
|---|---|---|---|
| 0 Series | `series.name` | same | text; row also stores `series.id` (UserRole) |
| 1 Year | `f"{start_year:04}"` (zero padded to 4, e.g. `0999`) or `""` if null | same | text (zero padding makes text sort = numeric for <= 4-digit years) |
| 2 Issues | DisplayRole is set to the integer `count_of_issues` (the text `f"{n:04}"` is overwritten by it), null -> empty | `f"{n:04}"` or `""` | numeric |
| 3 Publisher | `publisher` or `""` | same | text |

Port: grid sorting by Year and Issues must be numeric with nulls last; the default (unsorted) order is the ranking order.

Selecting a row (`current_item_changed(curr, prev)`): ignore if `curr` is None or same row as `prev`; then `_fetch(row)`,
restore the cursor, and `update_row(row, fetched)` (GD-12: in Qt this writes into a sorted table by row index).

`_fetch(row)`:
1. `series_id = row's UserRole id`; `series = series_list[series_id]`.
2. If ANY of `name, start_year, count_of_issues, publisher, description, image_url` is falsy (None, "", 0) ->
   `talker.fetch_series(series_id, on_rate_limit=RLCallBack(on_ratelimit, 10))` (busy cursor); `TalkerError` is swallowed
   (keep the partial record).
3. Description: `set_description(teDescription, series.description or "")`: for a QTextEdit the HTML is used after
   replacing `</figure>` by `</div>` and `<figure` by `<div`; for the web view `setHtml(html, base=QUrl(talker.website))`.
4. Link: if `series.web_links` non-empty -> `<a href="{url}">Link To Series</a>` where url = `web_links[0].url` with
   `& < > ' "` replaced by `&amp; &lt; &gt; &apos; &quot;` (in that order, `&` first); else empty string.
5. Cover: `cover_widget.set_url(series.image_url)`.
6. Return the (possibly fetched) series. The fetched record is not written back into `series_list`, so every
   re-selection re-fetches (cache makes it cheap) - port: store it back.

Port: details are loaded asynchronously; a newer selection cancels/ignores older detail loads. Base URL for relative
links in descriptions = `talker.website`. Sanitize HTML (no scripts, no event handlers, no iframes; keep `img`, `a`, `p`,
lists, tables, `figure`->`div`).

### 1.7 Filter box `filter(text)`

Original: show all rows; if `text.strip()` is non-empty, keep only rows having at least one cell whose display text
contains `text` (Qt `findItems(text, MatchContains)`: case-insensitive, any column, NOT stripped - leading/trailing spaces
are significant). Port requirement: case-insensitive substring match over the displayed column texts using the TRIMMED
filter text (GD-17). Vectors: `testdata/gui-dialogs-list-filter.json` (`expectedVisibleRows` = port, `originalBehaviour` =
Python/Qt). The same filter behaviour applies to the Issue Selection list (columns Issue, Date, Title).

### 1.8 Buttons / actions

* `Re-Search` -> `perform_query(refresh=True)` then select row 0 (bypasses the talker cache).
* `Filter Publishers` toggled -> `use_publisher_filter = checked`; `perform_query(refresh=False)` (re-search from cache,
  then re-filter). The checkbox state is NOT persisted to the settings. Port: re-apply filtering/ranking to the already
  loaded raw result list without a new query.
* `Show Issues` / double click a row -> `show_issues()`:
  1. title = `f"{name} ({start_year:04}) - "` if `start_year` truthy else `f"{name} - "` for the series whose id ==
     `series_id` (the selected one), else `""`.
  2. Issue dialog title = title + `Select Issue`; `selector.series_id = series_id`; `selector.perform_query()`.
* `OK` -> accepts the series dialog directly. Result: `series_id` = selected series, `issue_number` = the one passed
  in (or the one chosen in an earlier issue selection), `issue_id` = `""` unless an issue was chosen before. The caller then
  fetches by `(series_id, issue_number)`. If the issue number is empty or does not exist, the talker returns an empty record
  and the main window shows `Could not find an issue {md} for that series` (GD-05).
  Port: OK behaves like "Show Issues" while no issue has been chosen; OK is only enabled when a series row is selected.
* `Cancel` / Escape -> reject.
* `issue_selected(result)` (Issue dialog `finished(int)`): if rejected (0) -> refresh the series cover widget and stay; if
  accepted -> `issue_number = selector.issue_number`, `issue_id = selector.issue_id`, accept the Series dialog.

The Series dialog keeps ONE Issue Selection dialog instance for its lifetime (created in `__init__` with `series_id=""` and
the wanted `issue_number`); it is re-queried for each Show Issues.

### 1.9 Rate limit notifications

Both dialogs forward the talker's rate-limit callback (`ratelimit(full_time, sleep_time)` signal) to the main window, which
shows a toast: title `Rate Limit Hit!`, text
`f"Rate limit reached: {full_time:.0f}s until next request. Waiting {sleep_time:.0f}s for ratelimit"`, duration
`abs(int(sleep_time * 1000) + 200)` ms. The series window additionally appends the same text to the identify log
(`ratelimit_message` -> `log_output`, only while the identify dialog exists).
Python `:.0f` uses round-half-to-even on the binary value (`2.5 -> "2"`, `3.5 -> "4"`, `0.5 -> "0"`): use
`Math.Round(x, MidpointRounding.ToEven).ToString("0", CultureInfo.InvariantCulture)`. `int(x)` truncates toward zero.
Vectors: `testdata/gui-dialogs-ratelimit-message.json`. Port: one toast component per circuit; the batch auto-tag shows
the same text in its log as well.

### 1.10 Auto-Identify from the series dialog (`auto_select`)

1. If no comic archive was passed: information `Auto-Select` / `You need to load a comic first!`; return.
2. If `issue_number` is None or "": information `Auto-Select` / `Can't auto-select without an issue number (yet!)`; return.
3. Open the identify progress dialog (section 4). Build `md = GenericMetadata(series=series_name, issue=issue_number, year=year, issue_count=issue_count)`.
4. Start `IdentifyThread(comic_archive, config, talker, md)`; `identifyLogMsg -> log_output`, `identifyProgress -> identify_progress`,
   `ratelimit -> ratelimit`, dialog `rejected -> id_thread.cancel`, `identifyComplete -> identify_complete`.

`log_output(text)`: append `text.rstrip()` to the dialog's log, scroll to end.
`identify_progress(cur, total)`: progress bar `max = total`, `value = cur`.

`identify_complete(result, issues)` (return early if the dialog or archive is gone):

| Result | Behaviour |
|---|---|
| `single_good_match` | `update_match(issues[0])` (no message) |
| `no_matches` | information `Auto-Select Result` / ` No matches found :-(` (leading space is in the original string); stop |
| `single_bad_cover_score` | information `Auto-Select Result` / ` Found a match, but cover doesn't seem the same. Verify before committing!`; when closed -> `update_match(issues[0])` |
| `multiple_bad_cover_scores` | create Match Selection dialog (section 3) with `issues`; information ` Found some possibilities, but no confidence. Proceed manually.`; when closed -> open the match dialog |
| `multiple_good_matches` | same with text ` Found multiple likely matches. Please select.` |
| (fallback text, unreachable) | ` Manual interaction needed :-(` |

The messages are parented to the identify dialog, which stays open behind them (it is only closed by `update_match`).

`update_match(match)`: close the identify dialog; `series_id = match.series.id`; `issue_number = match.md.issue`
(asserted non-empty); select the row with that series id in the list (`select_by_id`, first match); `show_issues()` -
i.e. the Issue Selection dialog opens with the matched issue pre-selected. If the matched series is not in the list
(e.g. filtered out by the publisher filter), no row is selected but the issue dialog still opens for the right series.

Port: identification runs as a background job with cancel; cancellation must end cleanly with a "Cancelled" state
(no error box, GD-02). Use the dialog's current publisher-filter checkbox state for the identifier (GD-16).

---

## 2. Issue Selection dialog (`issueselectionwindow.py`, `issueselectionwindow.ui`)

Layout: default 872x673, title `Select Issue` (caller sets `"{series} ({year:04}) - Select Issue"`). Left/top: `leFilter`
(placeholder `Filter`), vertical splitter with `twList` (3 columns `Issue`, `Date`, `Title`; single row selection; last
column stretches) and `teDescription` (read-only, selectable). Right column (300 px): `coverImageContainer` 300x450 in
**alt-cover mode** (cover + alternate covers with prev/next controls), line, `lblIssuesSourceName` (talker attribution),
`lblIssueLink` (initial text `Issue Link:`), `imageSourceLogo`. Button box OK/Cancel. Escape = Cancel. Shares the
`SelectionWindow` base class with the series dialog (filter, description rendering, rate-limit forwarding).

Constructor: `(parent, config, talker, series_id="", issue_number="")`; `issue_number` defaults to `"1"` when None/"".
`initial_id = ""`, `issue_list: dict[issue_id, GenericMetadata] = {}`.

### 2.1 `perform_query()`
1. Dispose an older progress dialog; create a window-modal progress dialog `Retrieving issues` / `Cancel`, range 0..100,
   title `Retrieving issues`, min duration 1000 ms, centred on parent, shown immediately (it never gets progress updates).
2. Background `QueryThread(talker, series_id)`: `issues = [x for x in talker.fetch_issues_in_series(series_id, on_rate_limit=RLCallBack(emit ratelimit, 10)) if x.issue_id is not None]`;
   emits `finish(issues)`. On `TalkerError`: logs `Failed to retrieve issue list: %s` and returns WITHOUT emitting (GD-06:
   the progress dialog stays open and the user gets no message).
3. `finish -> query_finished` and `finish -> progress.close`.

The progress dialog's Cancel only hides it; the query continues and the issue window still pops up later (GD-07).
Port: Cancel cancels the fetch and returns to the series dialog; errors are shown in the dialog.

### 2.2 `query_finished(issues)`
1. Clear the table (original uses `twList.clear()` which also wipes the header labels - GD-09), disable sorting.
2. `issue_list = {i.issue_id: i for i in issues if i.issue_id is not None}`.
3. For each issue (in API order): insert row (column 0 uses the issue-number sort item), `update_row`, and if
   `IssueString(issue.issue).as_string().casefold() == IssueString(self.issue_number).as_string().casefold()` then
   `initial_id = issue.issue_id or ""` (the LAST matching issue wins).
4. Enable sorting, sort by column 0 ascending.
5. If `initial_id`: select and scroll to the row whose UserRole id == `initial_id`.
6. Show the dialog (also when the list is empty).

Pre-selection vectors: `testdata/gui-dialogs-issue-preselect.json` (`effectiveWanted` shows the "1" default).
Port requirement: reset `initial_id` at the start of every query and match against the issue number that was originally
requested by the series dialog, not the number of the issue last clicked in a previously shown series (GD-10). If several
issues match, select the FIRST in sorted order. If none matches, select nothing and keep OK disabled until a row is
selected (or select the first row).

### 2.3 Issue number sort (`IssueNumberTableWidgetItem.__lt__`)
`key = IssueString(display_text).as_float() or 0` (None and 0.0 both -> 0); compare keys with `<`. Qt's table model sort
is stable, so equal keys keep insertion (API) order. Issue strings without a numeric part (`"A"`, `""`) sort as 0.
`IssueString.as_float()`: the numeric prefix as float; if the suffix is a single Unicode numeric char (e.g. `½`) its
numeric value is added (`"3½"` -> 3.5, `"½"` -> 0.5). (IssueString itself is specified in the metadata area.)
Vectors: `testdata/gui-dialogs-issue-sort.json` (`sortKeys`, `expectedAscending`).
Port: a C# comparer on `IssueString.AsFloat() ?? 0`, using a stable sort (`OrderBy`). Descending sort by header click is
the reverse comparison, stable for equal keys.

### 2.4 `update_row(row, issue)`
| Column | Text | Tooltip |
|---|---|---|
| 0 Issue | `issue.issue or ""`; UserRole = `issue.issue_id` | same as text |
| 1 Date | build `s = ""`; if year not None: `s += f"-{year:04}"`; if month not None: `s += f"-{month:02}"`; text = `s.strip("-")` | `s` (still with the leading `-`; cosmetic GD-18 - port uses the text) |
| 2 Title | `issue.title or ""` | same |

Date vectors: `testdata/gui-dialogs-date-column.json` (`issueWindowText`, `issueWindowTooltipOriginal`; the port tooltip
equals the text). Note: month without year gives just `"04"`. Python `f"{n:04}"` for negative numbers gives `-001` (sign
counts toward the width) - .NET `ToString("D4")` gives `-0001`; years/months are never negative in practice.

### 2.5 `_fetch(row)` (selection changed)
1. `issue_id = row UserRole`; `issue = issue_list[issue_id]`.
2. If any of `issue.issue, year, month, _cover_image, title` is falsy -> `talker.fetch_comic_data(issue_id=issue_id, on_rate_limit=RLCallBack(on_ratelimit, 10))`
   (busy cursor; `TalkerError` swallowed).
3. `self.issue_number = issue.issue or ""` (this is what the series dialog reads after OK).
4. Cover widget: `set_issue_details(issue_id, [cover_url, *alternate_urls])` where `cover_url = issue._cover_image.URL` or `""`
   (an empty first URL is passed when there is no cover - port: skip empty URLs, show placeholder).
5. Description via `set_description` (web view variant: `setContent(utf8 bytes, "text/html;charset=UTF-8", base=talker.website)`).
6. Link label: `<a href="{escaped}">Link To Issue</a>` (same escaping as 1.6) or `""`.

`cell_double_clicked` -> accept. Result for the caller: `issue_id` (selected row), `issue_number` (selected issue's number).

---

## 3. Match Selection dialog (`matchselectionwindow.py`, `matchselectionwindow.ui`)

Used by the series dialog's Auto-Identify when several candidates exist. (The batch auto-tag uses `AutoTagMatchWindow`, section 7.)

Constructor `(parent, matches: list[IssueResult], comic_archive, config, talker)`.
Layout 943x467, title set to `Select correct match: {file name of comic_archive.path}` (`os.path.split(path)[1]`).
Left: `archiveCoverContainer` 200x350 - the archive's own cover (ArchiveMode, page 0). Middle: vertical splitter with
`twList` (4 columns `Series`, `Publisher`, `Date`, `Title`, single row selection) and `teDescription`. Right:
`altCoverContainer` 200x350 - remote cover + alternates of the selected candidate (AltCoverMode). OK/Cancel. Escape = Cancel.

`populate_table()`: for each match (in given order):
* col 0: `match.series.name`; UserRole = the match object.
* col 1: `str(match.series.publisher)` or `Unknown` if None.
* col 2: `year_str + month_str` where `year_str = str(md.year)` if not None else `????`, `month_str = f"-{int(md.month):02d}"`
  if month not None else `""`. (No zero padding of the year - vectors `matchWindowText` in `gui-dialogs-date-column.json`.)
* col 3: `md.title or ""`.
Tooltips = text. Then sorting enabled and the table sorted by column 2 (Date) ascending as TEXT (so `????` sorts after
digits since `'?'` > `'9'`), row 0 selected.

Selecting a row: `altCoverWidget.set_issue_details(md.issue_id, [x.URL for x in [md._cover_image, *md._alternate_images] if x])`;
description: `teDescription.setText(md.description or "")` (rich text). The original asserts `_cover_image is not None`
and `issue_id` non-empty -> AssertionError for a candidate without cover (GD-19); port: show a placeholder.

OK / double click -> `accepted` -> emits `match_selected(current_match)`; the series dialog then runs `update_match`.
Cancel: nothing happens (the identify dialog stays open behind it).

---

## 4. Identify progress dialog (`progresswindow.py`, `progresswindow.ui`, class `IDProgressWindow`)

Title `Issue Identification Progress`, 650x287, maximizable. Contents: progress bar (`value 0`), read-only log text
area (font `Courier`, monospace), centred `Cancel` button (reject). Escape = Cancel. The app's Exit action is also
attached (global shortcut). Rejecting the dialog cancels the identifier (`IdentifyThread.cancel`).

Port: modal "Identify" panel with progress bar, monospace auto-scrolling log, Cancel button. Log lines are appended
with trailing whitespace stripped.

---

## 5. Batch Auto-Tag - overall flow

Entry: main window action "Auto-Tag" (`taggerwindow.auto_tag`, gui-main area):

1. `ca_list = fileSelectionList.get_selected_archive_list()`; `tag_names = ", ".join(tags[id].name() for id in Runtime_Options__tags_write)`.
2. If `ca_list` is empty: information `Auto-Tag` / `No archives selected!`; stop.
3. Dirty-form check: question `Auto-Tag` / `If you auto-tag now, unsaved data in the form will be lost.  Are you sure?`
   (two spaces after the full stop) with buttons Save / Cancel / Discard (default Cancel). Save -> write the form first,
   Discard -> continue, Cancel -> stop.
4. Open the **Auto-Tag start dialog** (section 6) with message
   `f"You have selected {len(ca_list)} archive(s) to automatically identify and write {tag_names} tags to.\n\nPlease choose config below, and select OK to Auto-Tag."`
5. On OK (`startAutoTag(AutoTagSettings)` -> `_start_auto_tag`):
   1. Persist into the live config (so they become the defaults next time; written to disk with the rest of the settings):
      `Auto_Tag__save_on_low_confidence`, `Auto_Tag__use_year_when_identifying`, `Auto_Tag__assume_issue_one`,
      `Auto_Tag__ignore_leading_numbers_in_filename`, `internal__remove_archive_after_successful_match`.
      (NOT persisted: auto imprint, split words, threshold, search string.)
   2. `ca_list` = selected archives again; open the **progress dialog** (section 8), title `Auto-Tagging`, progress max = `len(ca_list)`.
   3. `temp_config = auto_tag.new_settings(config)` (section 6.3) - a shallow copy of the config with the dialog values.
   4. Start `AutoTagThread(search_string, ca_list, temp_config, current_talker)`; `autoTagComplete -> auto_tag_finished(config=temp_config)`,
      `autoTagLogMsg -> auto_tag_log` (append `text.rstrip()` to the progress log, scroll), `autoTagProgress -> progress.on_progress`,
      `ratelimit -> toast`, progress `cancel -> thread.cancel`.
   5. Log `"=========================================================================="` (74 `=`) + `\n` and
      `f"Auto-Tagging Started for {len(ca_list)} items\n"`.
6. When the thread completes (`auto_tag_finished(match_results, archives_to_remove)`):
   1. Close the progress dialog; remove `archives_to_remove` from the file list; reload the current archive.
   2. Build an HTML summary:
      ```
      <p>{talker.attribution}</p>
      Successfully added {tag_names} tags to {len(good_matches)} archive(s)<br/>
      [Archives with multiple matches: {n}<br/>]                              if n > 0
      [Archives with one or more low-confidence matches: {n}<br/>]            if n > 0
      [Archives with no matches: {n}<br/>]                                    if n > 0
      [Archives that failed due to data fetch errors: {n}<br/>]               if n > 0
      [Archives that failed due to file writing errors: {n}<br/>]             if n > 0
      ```
      and append it to the log.
   3. If there are no multiple and no low-confidence matches: information dialog (no checkbox) titled `Auto-Tag Summary`
      with the summary. Done.
   4. Else append `"\n\nDo you want to manually select the ones with multiple matches and/or low-confidence matches now?"`
      and ask (Yes/No, default No, title `Auto-Tag Summary`). On Yes -> `open_auto_tag_match_window`:
      `multiple_matches.extend(low_confidence_matches)`; map each `Result.original_path` to the `ComicArchive` among the
      CURRENTLY selected archives (`KeyError` if it was removed - GD-13); open the **Auto-Tag match review dialog**
      (section 9) with `[(result, archive), ...]`, `temp_config` and the talker; `finished -> reload page`,
      `matched_files(list) -> fileSelectionList.remove_archive_list`.

Port requirements for the batch:
* The batch runs as a server-side background job (e.g. a `Channel`-fed `BackgroundService` or a per-circuit `Task`), with
  progress pushed to the UI. It must survive UI re-renders; if the browser disconnects the job may continue (configurable)
  and the result summary is available when the user reconnects (store the job result in a per-user job store).
* Keep each archive's `Result` together with its archive path (not a lookup through the current UI selection).
* Per-file exclusive lock while writing (two users / two jobs must not rewrite the same archive concurrently).
* The summary must also list read failures and read-only (skipped) archives (GD-14, GD-15).

---

## 6. Auto-Tag start dialog (`autotagstartwindow.py`, `autotagstartwindow.ui`)

### 6.1 Layout and controls (top to bottom)

Window title `Auto-Tag`, 519x448, modal, no context-help button, Escape = Cancel.

| # | Control (objectName) | Type | Label / text (verbatim) | Initial value | Tooltip |
|---|---|---|---|---|---|
| 0 | `label` | label (word wrap) | the message from the caller (see 5.4) | | |
| 1 | `cbxSaveOnLowConfidence` | checkbox | `Save on low confidence match` | `Auto_Tag__save_on_low_confidence` | |
| 2 | `cbxDontUseYear` | checkbox | `Don't use publication year in identification process` | `not Auto_Tag__use_year_when_identifying` | |
| 3 | `cbxAssumeIssueOne` | checkbox | `If no issue number, assume "1"` | `Auto_Tag__assume_issue_one` | |
| 4 | `cbxIgnoreLeadingDigitsInFilename` | checkbox | `Ignore leading (sequence) numbers in filename` | `Auto_Tag__ignore_leading_numbers_in_filename` | |
| 5 | `cbxRemoveAfterSuccess` | checkbox | `Remove archives from list after successful tagging` | `internal__remove_archive_after_successful_match` | |
| 6 | `cbxAutoImprint` | checkbox | `Auto Imprint` | `Auto_Tag__auto_imprint` | `Checks the publisher against a list of imprints.` |
| 7 | `cbxClearMetadata` | checkbox | `Clear Existing tags when downloading metadata` | never initialised (always unchecked) and never read - GD-20 | `Removes existing tags before applying downloaded metadata` |
| 8 | `cbxSplitWords` | checkbox | `Split words in filenames (e.g. 'judgedredd' to 'judge dredd') (Experimental)` | `False` (always) | |
| 9 | `cbxSpecifySearchString` | checkbox | `Specify series search for all selected archives:` | `False` | ss_tip |
| 10 | `leSearchString` | text box | | `""`, disabled; enabled iff #9 checked | ss_tip |
| 11 | `label_3` | label | `Adjust Name Match Ratio Threshold: Auto-Identify` | | |
| 12 | `sbNameMatchSearchThresh` | spin box 1..100, suffix `%`, width 60 | | `Issue_Identifier__series_match_identify_thresh` | nlmt_tip |
| 13 | `label_2` | empty spacer label | | | |
| 14 | `buttonBox` | OK / Cancel | | | |

Tooltip texts (HTML, verbatim; whitespace inside is collapsed by the HTML renderer):

`nlmt_tip`:
```html
<html>The <b>Name Match Ratio Threshold: Auto-Identify</b> is for eliminating automatic
                search matches that are too long compared to your series name search. The lower
                it is, the more likely to have a good match, but each search will take longer and
                use more bandwidth. Too high, and only the very closest matches will be explored.</html>
```

`ss_tip`:
```html
<html>
            The <b>series search string</b> specifies the search string to be used for all selected archives.
            Use this when trying to match archives with hard-to-parse or incorrect filenames.  All archives selected
            should be from the same series.
            </html>
```

Unused attributes set in `__init__` (no behaviour): `auto_save_on_low`, `dont_use_year`, `assume_issue_one`,
`ignore_leading_digits_in_filename`, `remove_after_success`, `search_string`, `name_length_match_tolerance` (=
`series_match_search_thresh`), `split_words`.

### 6.2 OK (`accept`)

Closes the dialog, then emits `startAutoTag(AutoTagSettings(...))`:

```
AutoTagSettings(
  settings = Auto_Tag(
     online                            = config.Auto_Tag__online,
     save_on_low_confidence            = cbxSaveOnLowConfidence.checked,
     use_year_when_identifying         = not cbxDontUseYear.checked,
     assume_issue_one                  = cbxAssumeIssueOne.checked,
     ignore_leading_numbers_in_filename= cbxIgnoreLeadingDigitsInFilename.checked,
     parse_filename                    = config.Auto_Tag__parse_filename,
     prefer_filename                   = config.Auto_Tag__prefer_filename,
     issue_id                          = None,
     metadata                          = GenericMetadata(),        # empty
     clear_tags                        = config.Auto_Tag__clear_tags,   # cbxClearMetadata ignored (GD-20)
     publisher_filter                  = config.Auto_Tag__publisher_filter,
     use_publisher_filter              = config.Auto_Tag__use_publisher_filter,
     auto_imprint                      = cbxAutoImprint.checked),
  remove_after_success          = cbxRemoveAfterSuccess.checked,
  series_match_identify_thresh  = sbNameMatchSearchThresh.value,     # int (annotated bool in the original)
  split_words                   = cbxSplitWords.checked,
  search_string                 = leSearchString.text())             # used even when the checkbox is OFF (GD-21)
```

Cancel / Escape: nothing happens.

### 6.3 `AutoTagSettings.new_settings(config)`

Shallow copy of the config namespace (`copy.copy`) with:
`internal__remove_archive_after_successful_match`, `Issue_Identifier__series_match_identify_thresh`,
`Filename_Parsing__split_words`, and all 13 `Auto_Tag__*` fields (`online, save_on_low_confidence, use_year_when_identifying,
assume_issue_one, ignore_leading_numbers_in_filename, parse_filename, prefer_filename, issue_id, metadata, clear_tags,
publisher_filter, use_publisher_filter, auto_imprint`) replaced by the dialog values. Note the shallow copy shares
mutable members (lists such as `publisher_filter`, `tags_read`) with the live config.

Port: an immutable `AutoTagOptions` record built from the dialog + a snapshot (deep copy) of the settings; the job never
mutates the live settings object.

Port requirements (fixed):
* "Clear existing tags" checkbox initialised from `Auto_Tag__clear_tags` and honoured (GD-20).
* Search string only used when "Specify series search" is checked, trimmed; an empty string means "no override" (GD-21).
* OK disabled when "Specify series search" is checked and the text is blank.

---

## 7. `AutoTagThread` - per-archive algorithm (`autotagprogresswindow.py`)

Constructor `(series_override: str, ca_list, config (temp_config), talker)`; `canceled = False`.

Signals: `autoTagComplete(OnlineMatchResults, list[ComicArchive])`, `autoTagLogMsg(str)`,
`autoTagProgress(cur|None, total|None, path|None, archive_image: bytes, remote_image: bytes)`, `ratelimit(float, float)`.

`log_output(text)`: if `canceled` -> raise `IssueIdentifierCancelled`; else emit `autoTagLogMsg(str(text))`.
`progress_callback(cur, total, path, archive_image, remote_image)` -> emit `autoTagProgress(...)`.
`on_rate_limit(full, sleep)`: if canceled -> raise `IssueIdentifierCancelled`; log
`f"Rate limit reached: {full:.0f}s until next request. Waiting {sleep:.0f}s for ratelimit"`; emit `ratelimit`.
`cancel()` -> `canceled = True`.

`run()`:
```
match_results = OnlineMatchResults(); archives_to_remove = []
try:
  for prog_idx, ca in enumerate(ca_list):              # prog_idx is 0-based
    if canceled: return
    log("==========================================================================\n")   # 74 '='
    log(f"Auto-Tagging {prog_idx} of {len(ca_list)}\n")    # 0-based: "Auto-Tagging 0 of 5" (GD-22)
    log(f"{ca.path}\n")
    try:   cover_idx = ca.read_tags(config.Runtime_Options__tags_read[0]).get_cover_page_index_list()[0]
    except Exception as e: cover_idx = 0; logger.error("Failed to load metadata for %s: %s", ca.path, e)
    image_data = ca.get_page(cover_idx)
    progress_callback(prog_idx, len(ca_list), ca.path, image_data, b"")
    if canceled: return
    if ca.is_writable():                                  # read-only archives silently skipped (GD-15)
        success, match_results = identify_and_tag_single_archive(ca, match_results)
        if canceled: return
        if success and config.internal__remove_archive_after_successful_match:   # BUG GD-13: `success` is a Result -> always truthy
            archives_to_remove.append(ca)
finally:
  emit autoTagComplete(match_results, archives_to_remove)
```

`identify_and_tag_single_archive(ca, match_results) -> (Result, OnlineMatchResults)`:
1. `ratelimit_callback = RLCallBack(on_rate_limit, 60)`.
2. `md, tags_used, error = read_selected_tags(config.Runtime_Options__tags_read, ca)` (default merge mode OVERLAY,
   merge_lists False - NOT the configured `Metadata_Options__tag_merge*`, GD-23).
3. If `error`: critical dialog (from the worker thread! GD-24) title `Aborting...`, text
   `f"One or more of the read tags failed to load for {ca.path}. Aborting to prevent any possible further damage. Check log for details."`;
   log error `Failed to load tags from %s: %s`; return `Result(Action.save, original_path=ca.path, status=Status.read_failure)`
   (NOT added to any `match_results` list - GD-14). Despite the text, the batch continues with the next archive.
4. If `md.is_empty`: `md = ca.metadata_from_filename(Filename_Parsing__filename_parser, remove_c2c, remove_fcbd, remove_publisher, split_words, allow_issue_start_with_letter, protofolius_issue_number_scheme)`;
   then if `Auto_Tag__ignore_leading_numbers_in_filename` and `md.series is not None`:
   `md.series = re.sub(r"(^[\d.]*)(.*)", r"\2", md.series)` (removes leading digits and dots; the following space stays).
5. If `series_override` (non-empty): `md.series = series_override`.
6. If not `Auto_Tag__use_year_when_identifying`: `md.year = None`.
7. If `(md.issue is None or md.issue == "") and not md.is_empty`: `md.issue = "1"` if `Auto_Tag__assume_issue_one`
   else `md.issue = utils.xlate(md.volume)` (volume as string, or None).
8. `on_progress(x, y, image)` -> `progress_callback(None, None, None, b"", image)` (only the remote cover candidate image).
9. If canceled: return `Result(Action.save, original_path, status=Status.read_failure)`.
10. `res, match_results = identify_comic(ca, md, tags_used, match_results, config, talker, log_output, on_rate_limit=ratelimit_callback, on_progress=on_progress)`;
    `IssueIdentifierCancelled` -> return `Result(..., status=Status.fetch_data_failure)` (not added to match_results).
11. If canceled: return `(res, match_results)`.
12. If `res.status == Status.success`: for each `tag_id` in `Runtime_Options__tags_write`: `ca.write_tags(res.md, tag_id)`;
    on the first failure log `f"{tags[tag_id].name()} save failed! Aborting any additional tag saves.\n"` and stop.
    All succeeded -> `good_matches.append(res)`, `res.tags_written = tags_write`, log `Save complete!\n`; else
    `res.status = Status.write_failure`, `write_failures.append(res)`. Then `ca.reset_cache()`.
13. Return `(res, match_results)`.

`identify_comic` (in `tag.py`, CLI/tag area - summarised because it decides the categories):
* Empty md -> `no_matches` (`Status.match_failure`, `MatchStatus.no_match`).
* Applies `md.year = None` again if not use-year, and `md.series = re.sub(r"^([\d.]+)", "", md.series)` when
  ignore-leading-numbers is on - for EVERY series (also from existing tags and from the search-string override, GD-25).
* `IssueIdentifier.identify(ca, md)`; map: `multiple_bad_cover_scores` -> `low_confidence_matches`;
  `single_bad_cover_score` and not `save_on_low_confidence` -> `low_confidence_matches`; `multiple_good_matches` ->
  `multiple_matches`; `no_matches` -> `no_matches`; otherwise fetch `talker.fetch_comic_data(issue_id=matches[0].md.issue_id)`
  (TalkerError -> empty), `prepare_metadata(md, ct_md, config)`, empty -> `fetch_data_failures`, else `Status.success`.

Leading-number vectors: `testdata/gui-dialogs-leading-numbers.json` (`afterAutoTagThread` = regex 1, `afterIdentifyComic`
= regex 2 applied after regex 1, `recommended` = port behaviour: strip leading `[\d.]+` then trim; if the result is
empty keep the original series). In .NET `\d` matches any Unicode decimal digit like Python 3 `str` regexes do (do not
use `RegexOptions.ECMAScript`).

**Port requirements (fixed):**
* Remove-from-list only when `res.Status == Success` (GD-13).
* Report every archive in the summary: add `read_failure` and `skipped (read-only)` categories (GD-14, GD-15).
* Progress text 1-based: `Auto-Tagging {i+1} of {n}` (GD-22).
* Read tags with the configured merge mode (GD-23).
* No UI calls from the worker (GD-24); errors become log lines + result entries.
* Apply "ignore leading numbers" exactly once, only to filename-derived series, never to the explicit search string
  (GD-25). Keep the identification hints (search series, assumed issue "1", year suppression) separate from the metadata
  that is merged and written (GD-26).
* Cancellation is checked between archives and inside identification; a cancel never raises out of the job (GD-27);
  an archive whose tags were already written is always reported as success.

---

## 8. Auto-Tag progress dialog (`AutoTagProgressWindow`, `autotagprogresswindow.ui`)

Layout 900x456 (default title from .ui `Issue Identification Progress`; the caller sets `Auto-Tagging`, later replaced
per archive by the archive path): grid with
* left: `archiveCoverContainer` 110x165 - the archive's cover page (DataMode, from bytes),
* middle column: `progressBar` (value 0), empty `label`, `textEdit` (read-only log, font `Courier`), bottom row
  `lblSourceName` (initial `Metadata source`, set to `talker.attribution`, rich text) and a centred `Cancel` button,
* right: `testCoverContainer` 110x165 - the remote cover currently being compared (DataMode).

`on_progress(x, y, title, archive_image, remote_image)`: if `x` and `y` not None -> `progressBar.setValue(x)`, `setMaximum(y)`;
if `title` truthy -> window title = `str(title)` (the archive path); non-empty `archive_image` -> left cover; non-empty
`remote_image` -> right cover.

`reject()` (Cancel button / Escape / window close) is overridden to ONLY emit `cancel` (the dialog stays open until the
thread finishes and `auto_tag_finished` closes it).

Port: job panel with: archive cover, candidate cover, progress `i / n` (1-based display), current file name (relative to
its allowed root, not the absolute server path), monospace log (auto-scroll, cap e.g. 10 000 lines), attribution HTML,
Cancel button that switches to "Cancelling..." until the job stops.

---

## 9. Auto-Tag match review dialog (`autotagmatchwindow.py`, re-uses `matchselectionwindow.ui`)

Purpose: after a batch, let the user pick the correct match for each archive that had multiple or low-confidence matches,
then write the tags.

Constructor `(parent, match_set_list: list[(Result, ComicArchive)], config (temp_config), talker)`.
* Same layout as section 3 (archive cover left, candidate table + description middle, candidate covers right).
* Extra button `Skip to Next` (ActionRole) added to the button box; the OK button text becomes `Accept and Write Tags`.
* Escape triggers `reject()` (confirmation, see below). App Exit action attached.
* On `finished` (any close) -> `comic_list_emit()`: emit `matched_files(copy of matched_comics)` and clear it.

`update_data()`:
1. `current_match_set = match_set_list[current_match_set_idx]`.
2. If this is the last set: skip button text becomes `Skip`.
3. Archive cover = page 0 of the archive; populate the candidates table from `Result.online_results` exactly like
   section 3 (`Series`, `Publisher` (`Unknown` if None), `Date` (`????`/`YYYY-MM`), `Title`), sorted by the Date text
   ascending, row 0 selected, columns sized.
4. Title: `"Select correct match or skip ({idx+1} of {len}): {file name of Result.original_path}"`.

Selecting a candidate: alt-cover widget gets `[cover, *alternates]` URLs (falsy entries removed) for `md.issue_id`
(asserted non-empty); description `md.description` or `""`.

Buttons:
* **Accept and Write Tags** / double click -> `accept()`: `save_match()`; `idx += 1`; if `idx == len` -> close (accepted)
  else `update_data()`.
* **Skip to Next / Skip** -> `idx += 1`; at the end close (rejected, WITHOUT confirmation) else `update_data()`.
* **Cancel / Escape / close** -> `reject()`: shows a message dialog (no checkbox, warning icon) titled `Cancel Matching`,
  text `Are you sure you wish to cancel the matching process?` - this dialog has only an `OK` button (style "message", not
  "question"); OK closes the match window (rejected); closing the message with the window X keeps matching (GD-28:
  port shows Yes/No).

`save_match()`:
1. `match = current_match()`, `ca = current archive`.
2. `md, _, error = read_selected_tags(Runtime_Options__tags_read, ca, Metadata_Options__tag_merge, Metadata_Options__tag_merge_lists)`.
   On error: log, critical `Read Failed!` / `f"One or more of the read tags failed to load for {ca.path}, check log for details"`; return
   (the caller still advances to the next set).
3. If `md.is_empty`: `md = ca.metadata_from_filename(filename_parser, remove_c2c, remove_fcbd, remove_publisher)` (only 4
   parameters - split_words / allow_issue_start_with_letter / protofolius are NOT passed here, GD-23).
4. `ct_md = talker.fetch_comic_data(issue_id=match.md.issue_id)` (synchronous in the UI thread, no rate-limit callback);
   also stored into `Result.md`. `TalkerError e` -> critical `f"{e.source} {e.code_name} Error"` / `str(e)`; return.
5. `ct_md` None or empty -> critical `Network Issue` / `Could not retrieve issue details!`; return.
6. Busy cursor; `md = prepare_metadata(md, ct_md, config)`; for each `tag_id` in `Runtime_Options__tags_write`:
   `ca.write_tags(md, tag_id)`; on failure warning `Write Error` / `f"Saving {tags[tag_id].name()} the tags to the archive seemed to fail!"`
   and stop writing further tag types.
7. `matched_comics.append(ca)` - ALSO after a write failure (GD-29); `ca.reset_cache()`.

The main window removes `matched_files` from the file list and reloads the current archive.

Port requirements:
* Run fetch + write asynchronously with a busy state; buttons disabled while saving.
* On read/fetch/write failure stay on the same archive and offer Retry / Skip (do not silently advance).
* Only successfully written archives are reported as matched.
* Show progress `n of m` and the archive's relative path.

---

## 10. Rename dialog (`renamewindow.py`, `renamewindow.ui`)

### 10.1 Entry (`taggerwindow.rename_archive`, gui-main area)
1. `ca_list` = selected archives; empty -> information `Rename` / `No archives selected!`.
2. Dirty check: `File Rename` / `If you rename files now, unsaved data in the form will be lost.  Are you sure?` (Save/Cancel/Discard).
3. Open `RenameWindow(parent, ca_list, Runtime_Options__tags_read, config, talkers)`; on `finished` (accepted OR
   rejected): reload the file list rows/current archive and copy back `rename_window.config` (the rename dialog can edit
   the settings).

### 10.2 Layout
Title `Archive Rename`, 801x360, maximizable, Escape = Cancel.
* `label`: initial ` Preview:`, set to `f"Preview (based on {', '.join(tags[t].name() for t in read_tag_ids)} tags):"`.
* `twList`: no selection, middle elide, 3 columns `Destination Folder`, `Old Name`, `New Name`; sortable after population.
* `btnSettings` `Rename Settings` -> opens the Settings dialog on the **Rename** tab (modal), on OK re-runs the preview.
* OK / Cancel. OK performs the rename; Cancel closes without changes.

### 10.3 Renamer configuration (`config_renamer(ca, md=GenericMetadata())`)
Constructed once in `__init__`: `FileRenamer(None, platform="universal" if File_Rename__strict_filenames else "auto", replacements=File_Rename__replacements)`
(the platform is never updated afterwards - GD-31). Per archive:
1. `renamer.set_template(File_Rename__template)`, `set_issue_zero_padding(File_Rename__issue_number_padding)`,
   `set_smart_cleanup(File_Rename__use_smart_string_cleanup)`, `replacements = File_Rename__replacements`,
   `move_only = File_Rename__only_move`.
2. `new_ext = ca.path.suffix` (including the dot); if `File_Rename__auto_extension`: `new_ext = ca.extension()`
   (archive-type based, e.g. `.cbz` for zip, `.cbr` for rar - archive area).
3. `md` is always the (empty) default -> `md, _, error = read_selected_tags(read_tag_ids, ca, Metadata_Options__tag_merge, Metadata_Options__tag_merge_lists)`;
   on error log `Failed to load tags from %s: %s`. If `md.is_empty` -> `ca.metadata_from_filename(filename_parser, remove_c2c, remove_fcbd, remove_publisher)`.
4. `renamer.set_metadata(md, ca.path.name)`; `renamer.move = File_Rename__move`. Return `(new_ext, error)`.

### 10.4 Preview (`do_preview`)
For every archive (in list order):
1. `new_ext, error = config_renamer(ca)`; `errors |= error is not None`.
2. `new_name = renamer.determine_name(new_ext)` (renamer area: template formatting, padding, cleanup, replacements,
   may contain `/` sub-directories).
   * `ValueError e` -> critical `Invalid format string!` with text
     `"Your rename template is invalid!\n\n{e}\n\nPlease consult the template help in the settings and the documentation on the format at https://docs.python.org/3/library/string.html#format-string-syntax"`; stop the preview (partial table).
   * Any other exception -> critical `The formatter had an issue!` with text
     `"The formatter has experienced an unexpected error!\n\n{type(e).__name__}: {e}\n\nPlease open an issue at https://github.com/comictagger/comictagger"`; stop.
3. `folder = get_rename_dir(ca, File_Rename__dir if File_Rename__move else None)`:
   `ca.path.parent.absolute()`, or, when a dir is given, `Path(dir.strip()).absolute()` (relative paths resolve against
   the PROCESS working directory).
4. Row: col0 `str(folder)`, col1 `ca.path.name`, col2 `new_name` - or, if reading tags failed, the text
   `f"Error reading tags: {error}"` with a red background (tooltip still the computed new name); tooltips = texts.
5. `rename_list.append(new_name)` (also for rows with read errors - GD-32; the list is never cleared - GD-30).
After the loop: size columns to contents, cap column 0 at 200 px, enable sorting; if any read error: warning
`Read Failed!` / `One or more of the read tags failed to load, check log for details`.

### 10.5 Rename (`accept`)
1. Progress dialog: label empty, `Cancel`, range `0..len(rename_list)`, title `Renaming Archives`, window-modal, min duration 100 ms.
2. For `idx, (ca, new_name)` in `enumerate(zip(comic_archive_list, rename_list), 1)` (zip truncates to the shorter list):
   1. Stop if the progress dialog was cancelled.
   2. `setValue(idx)`, label = `new_name`; every 5th item process UI events.
   3. `folder = get_rename_dir(...)` as above; `full_path = folder / new_name`.
   4. If `full_path == ca.path` (pathlib equality: case-INsensitive on Windows, case-sensitive on POSIX): log
      `%s: Filename is already good!`; continue.
   5. If not `ca.is_writable(check_archive_status=False)` (file AND parent dir writable, archive type known): skip
      silently (GD-33).
   6. `new_path = utils.unique_file(full_path)`: if the path exists, try `"{stem} (1){suffix}"`, `"{stem} (2){suffix}"`, ...
      (counter appended to the ORIGINAL stem each time) until a non-existing path is found.
   7. `ca.rename(new_path)`: absolute path; no-op if equal; `os.makedirs(parent, 0o777, exist_ok=True)`; `shutil.move`
      (cross-device moves copy+delete); update the archive's path. `OSError` -> collect
      `(path_to_short_str(ca.path), path_to_short_str(ca.path, new_path), e)`.
3. Any other exception aborts the loop: critical `There was an issue when renaming!` / `"Renaming failed!\n\n{type(e).__name__}: {e}\n\n"`.
4. If failures: critical titled `f"Failed to rename {n} files!"`, text
   `"Renaming failed for {n} files!\n\n" + "\n".join(f"- {a!r} -> {b!r}: {err}") + "\n\n"` (Python `repr` adds quotes).
5. Close progress; accept the dialog (also after cancel/failure).

### 10.6 Port requirements (rename)
* Rebuild the preview list from scratch on every preview; the executed renames are exactly the rows shown (GD-30).
* Rows with errors (tag read error, template error for that row) are excluded from renaming and clearly marked; a
  template error shows the message once and disables OK (GD-32).
* Re-create the renamer (platform from `strict_filenames`) on every preview (GD-31).
* `File_Rename__dir`: relative values are resolved against the archive's own folder (server CWD is meaningless); the
  final destination (after joining sub-directories from the template and normalising `..`) MUST be inside one of the
  configured allowed roots, otherwise the row is an error "Destination outside allowed folders".
* Case-only renames must work on case-insensitive file systems (rename via a temporary name); "already good" uses an
  ordinal comparison of the full path strings.
* Read-only / unwritable archives are listed as "skipped (not writable)" in the result.
* Never overwrite: keep the `unique_file` numbering (`name (1).cbz`), but create the target atomically
  (`File.Move(src, dst, overwrite:false)` and retry the next number on `IOException` "already exists") to avoid TOCTOU races
  between users.
* After renaming, show a result summary (renamed / unchanged / skipped / failed) instead of only failure boxes.
* The rename runs server-side as a job with progress and cancel (cancel stops after the current file).

---

## 11. Settings dialog (`settingswindow.py`, `settingswindow.ui`)

### 11.1 General behaviour

* Opened from the main menu ("Settings"/"Preferences") and from the Rename dialog (`Rename Settings` button, which jumps
  to the Rename tab via `show_rename_tab()` = tab index 5).
* `SettingsWindow(parent, config: settngs.Config[ct_ns], talkers: dict[str, ComicTalker])`. Modal, 1095x642, no context-help button.
* `name` = `Settings` (Windows/Linux) or `Preferences` (macOS). Title `"ComicTagger " + name`; `lblDefaultSettings` text
  `"Revert to default " + name.casefold()`; `btnResetSettings` text `"Default " + name`.
  Port: title `ComicTagger Settings`, button `Default Settings`, label `Revert to default settings`.
* Construction order: load UI -> set RAR help by OS -> tooltips -> padding validator `QIntValidator(1, 4)` -> template
  tooltip `<pre>{html.escape(template_tooltip)}</pre>` -> generate the talker tabs (section 12) -> fill
  `cbFilenameParser` with the `utils.Parser` values (`original`, `complicated`, `comicfn2dict`) -> fill both merge-mode
  combos with `mode.name.capitalize().replace("_", " ")` + data `mode` for each `merge.Mode` (`Overlay` = `overlay`,
  `Add missing` = `add_missing`) -> connect signals -> `settings_to_form()` -> `rename_test()` -> `dir_test()` ->
  `leFilenameParserTest.text = rename_test_name` (the filename produced by the rename test, so the parser test starts
  with a realistic name) -> `filename_parser_test()` -> `update_rar_path()` -> directory labels -> select tab 0.
* `settings_to_form()` disconnects all change signals, copies config -> controls, then reconnects.
* OK -> `accept()` (validate, copy form -> config, save `settings.json`, hand the config to the parent). Cancel/Escape ->
  discard (but see GD-37: some changes are applied to the shared config object before validation fails).

Tab order (index: object name: title): `0 tGeneral General`, `1 tSearching Searching`, `2 tFilenameParser Filename Parser`,
`3 tComicTalkers Metadata Download`, `4 tMDOptions Metadata Options`, `5 tRename Rename`, `6 tRARTools RAR Tools`.

### 11.2 Tab "General"

| Control | Label (verbatim) | Setting (default) | Notes |
|---|---|---|---|
| `cbxCheckForNewVersion` | `Check for new version on startup` | `General__check_for_new_version` (False) | Port: server admin only; may be hidden. |
| `cbxPromptOnSave` | `Prompt to confirm saving tags` | `General__prompt_on_save` (True) | |
| `btnResetSettings` + `lblDefaultSettings` | `Default Settings` / `Revert to default settings` | - | `reset_settings()` |
| `btnClearCache` + `label_2` | `Clear Cache` / `If you need to free up the disk space, or the responses seems out of date, clear the online cache.` | - | `clear_cache()` |
| `lbl_config_dir` | `Config Dir: <a href='file://{quote(path)}'>{path}</a>` | `Runtime_Options__config.user_config_dir` | ui default text `Config Directory:` |
| `lbl_cache_dir` | `Cache Dir: <a href='file://...'>{path}</a>` | `user_cache_dir` | ui default `Cache Directory:` |
| `lbl_log_dir` | `Log Dir: <a href='file://...'>{path}</a>` | `user_log_dir` | ui default `Log Directory:` |
| `lbl_plugin_dir` | `Plugin Dir: <a href='file://...'>{path}</a>` | `user_plugin_dir` | ui default `Plugin Directory:` |

`reset_settings()`: `config = settngs.get_namespace(settngs.defaults(config.definitions))` - a brand-new namespace with the
default of EVERY setting of EVERY group (including `internal`, runtime/command-line options and all talker settings), then
`settings_to_form()` and information box `{name}` / `{name} have been returned to default values.` (e.g.
`Settings have been returned to default values.`). Nothing is saved until OK. Problems: GD-38 (talker text fields are not
cleared), GD-39 (internal/runtime values reset too).
Port: "Default settings" resets only user-facing settings groups shown in this dialog, keeps internal state (window
layout, last folder, install id) and server-level settings (allowed roots, config paths), and clears talker fields.

`clear_cache()`: `shutil.rmtree(user_cache_dir, ignore_errors=True)`; recreate the folder; re-initialise the talker
cache DB (`ComicCacher(cache_folder, "0")`) and the image cache (`ImageFetcher(cache_folder)`); information
`{name}` / `Cache has been cleared.`
Port: delete only the files ComicTagger owns inside the cache directory (talker cache DB, image cache), under a lock
that blocks concurrent searches; never `rmtree` a configurable directory (GD-40). Admin-only on a multi-user server.

Directory labels: in the web UI show the paths as plain text (server paths, visible to admins only); `file://` links are
meaningless in a browser.

### 11.3 Tab "Searching"

| Control | Label (verbatim) | Setting (default) | Range / type |
|---|---|---|---|
| `cbxSortByYear` | `Initially sort Series search results by Starting Year instead of No. Issues` | `Issue_Identifier__sort_series_by_year` (True) | |
| `cbxExactMatches` | `Initially show Series Name exact matches first` | `Issue_Identifier__exact_series_matches_first` (True) | (ignored by the original, GD-01) |
| (line), `label_5` | `These settings are for the automatic issue identifier which searches online for matches.\nHover the mouse over an option for more info.` | | word wrap |
| `sbNameMatchSearchThresh` | `Default Name Match Ratio Threshold: Search:` | `Issue_Identifier__series_match_search_thresh` (90) | spin 1..100, suffix `%` |
| `sbNameMatchIdentifyThresh` | `Default Name Match Ratio Threshold: Auto-Identify:` | `Issue_Identifier__series_match_identify_thresh` (91) | spin 1..100, suffix `%` |
| `cbxUseFilter` | `Enable the publisher filter:` | `Auto_Tag__use_publisher_filter` (False) | |
| `tePublisherFilter` | `Publisher Filter:\n1 Publisher per line` | `Auto_Tag__publisher_filter` (`["Panini Comics", "Abril", "Planeta DeAgostini", "Editorial Televisa", "Dino Comics"]`) | multi-line plain text |

Tooltips (verbatim):
* `sbNameMatchIdentifyThresh` (nmit_tip):
  ```html
  <html>The <b>Name Match Ratio Threshold: Auto-Identify</b> is for eliminating automatic
                  search matches that are too long compared to your series name search. The lower
                  it is, the more likely to have a good match, but each search will take longer and
                  use more bandwidth. Too high, and only the very closest matches will be explored.</html>
  ```
* `sbNameMatchSearchThresh` (nmst_tip):
  ```html
  <html>The <b>Name Match Ratio Threshold: Search</b> is for reducing the total
                  number of results that are returned from a search. The lower it is, the more pages will
                  be returned (max 5 pages or 500 results)</html>
  ```
* `tePublisherFilter` (pbl_tip) - NOTE the text says "separated by commas" but the parser splits on newlines (GD-35);
  port text: replace the last sentence by `Enter one publisher name per line.`:
  ```html
  <html>
              The <b>Publisher Filter</b> is for eliminating automatic matches to certain publishers
              that you know are incorrect. Useful for avoiding international re-prints with same
              covers or series names. Enter publisher names separated by commas.
              </html>
  ```
* `cbxUseFilter`: `<html><head/><body><p>Applies the <span style=" font-weight:600;">Publisher Filter</span> on all searches.<br/>The search window has a dynamic toggle to show the unfiltered results.</p></body></html>`

Load: `tePublisherFilter.text = "\n".join(publisher_filter)`. Save: `utils.split(text, "\n")` = strip the whole text,
split on `\n`, strip each item, drop empty items (no de-duplication, no `-` suffix handling until the next load, where
`parse_filter` runs: strip; skip empty; an item ending with `-` marks `item.strip("-")` for removal (all leading/trailing
dashes stripped); others appended if not already present (case-sensitive); finally remove the marked names).
Vectors: `testdata/gui-dialogs-publisher-filter.json` (`savedList` after OK, `afterLoadParseFilter` after reload).
Port: apply the same normalisation (`parse_filter`) immediately on save so the effective list is what the user sees;
`\r\n` from browsers must be handled (split on `\r?\n`).

### 11.4 Tab "Filename Parser"

Group 1:
| Control | Label | Setting (default) |
|---|---|---|
| `lblFilenamearser` | `Select the filename parser` | |
| `cbFilenameParser` | items `original`, `complicated`, `comicfn2dict` | `Filename_Parsing__filename_parser` (`original`) |
| `cbxRemoveC2C` | `Remove 'C2C' from Scan Info` | `Filename_Parsing__remove_c2c` (False) |
| `cbxRemoveFCBD` | `Remove 'FCBD' from Scan Info` | `Filename_Parsing__remove_fcbd` (False) |
| `cbxRemovePublisher` | `Remove Publisher from filename` | `Filename_Parsing__remove_publisher` (False) |
| `cbxProtofoliusIssueNumberScheme` | `Use protofolius's issue number scheme` | `Filename_Parsing__protofolius_issue_number_scheme` (False) |
| `cbxAllowIssueStartWithLetter` | `Allow issue numbers to start with a letter` | `Filename_Parsing__allow_issue_start_with_letter` (False) |
| `cbxSplitWords` | `!Preview only! Attempts to split words before parsing the filename. e.g. 'judgedredd' to 'judge dredd'` | not loaded / not saved (runtime-only setting `Filename_Parsing__split_words`, `file=False`); only affects the test below |

Group 2 (parser test): `leFilenameParserTest` (text box) and `lblFilenameParserTest` (plain text, selectable).

Behaviour:
* `switch_parser()` (parser combo changed, and once during load): `complicated = parser == "complicated"`; enable C2C, FCBD,
  Publisher, Protofolius and AllowIssueStartWithLetter checkboxes only for `complicated`; then re-run the test.
  (Note: switching the parser re-enables `AllowIssueStartWithLetter` even when Protofolius is checked - GD-41.)
* `protofolius_clicked()`: if Protofolius checked -> AllowIssueStartWithLetter disabled and checked; else enabled. Re-run test.
  (On load the original does not apply this rule; port: apply it on load as well.)
* Any of: text edited, C2C, FCBD, Publisher, Protofolius, AllowIssueStartWithLetter, SplitWords clicked -> `filename_parser_test()`:
  `info = utils.parse_filename(filename=text, parser=Parser(combo text), remove_c2c, remove_fcbd, remove_publisher, split_words, allow_issue_start_with_letter, protofolius_issue_number_scheme)`
  (filename-parser area), then the label shows one line per key, in this order:
  `series, issue, issue_count, title, volume, volume_count, year, alternate, publisher, format, archive, remainder, annual, c2c, fcbd`
  formatted as `f"{key.title().replace('_', ' ')}: {value}\n"`; values printed Python-style (`True`/`False` for bools,
  empty strings as nothing). Labels: `testdata/gui-dialogs-parser-report-labels.json`.
  Note Python `str.title()` on `c2c` gives `C2C` and on `fcbd` gives `Fcbd`.

Save: `Filename_Parsing__filename_parser = Parser(combo text)`, the five checkboxes as booleans (protofolius written via
`config.values` - same object). On load the settings layer forces `allow_issue_start_with_letter = True` when
protofolius is on.

### 11.5 Tab "Metadata Download" (`tComicTalkers`)

Generated at runtime - see section 12. Contains the `Metadata Source:` combo (`Sources__source`, default `comicvine`), a
sub-tab per metadata source with its options, API key/URL fields and `Test API` button, and the link label
`Find more metadata plugin sources <a href='https://github.com/comictagger/comictagger/wiki/Comic-and-Manga-Information-Sources'>here</a>`.

### 11.6 Tab "Metadata Options"

Group `General`:
| Control | Label | Tooltip | Setting (default) |
|---|---|---|---|
| `cbxShortTagNames` | `Use "short" names for tags` | `Use the short name for tags (CBI, CR, etc.)` | `Metadata_Options__use_short_tag_names` (False) |
| `cbxEnableCR` | `Enable the ComicRack metadata tags (needs a restart)` | `Turn off to only use the CIX tags` | `Metadata_Options__cr` (True) |
| `cbxClearFormBeforePopulating` | `Clear all existing tags during metadata download` | `Default is to merge downloaded metadata with existing tags` | `Auto_Tag__clear_tags` (False) |
| `cbxRemoveHtmlTables` | `Remove HTML tables from descriptions` | | `Metadata_Options__remove_html_tables` (False) |

Group `Merge Modes`:
* Sub-group `Tags Merge` (tooltip `The merge mode to use when reading multiple tags from a single comic book archive. ComicRack, ComicBookInfo, etc...`):
  `Merge Mode:` combo `cbTagsMergeMode` (tooltip `The merge mode to use when reading multiple metadata types from a single comic book archive. ComicRack, ComicBookInfo, etc...`)
  -> `Metadata_Options__tag_merge` (default `overlay`); checkbox `Merge Lists` (`cbxTagsMergeLists`, tooltip
  `Merge lists (characters, tags, locations, etc.) together or follow the Merge Mode`) -> `Metadata_Options__tag_merge_lists` (True).
* Sub-group `Download Merge` (tooltip `The merge mode to use when downloading metadata from Comic Vine, Metron, GCD, etc...`):
  `Merge Mode:` combo `cbDownloadMergeMode` -> `Metadata_Options__metadata_merge` (`overlay`); checkbox `Merge Lists`
  (`cbxMergeListsMetadata`) -> `Metadata_Options__metadata_merge_lists` (True).
* Explanation tab widget `tabWidgetOverlay` (read-only text, height 150-200 px) with three tabs, text verbatim:

  Tab `Overlay`:
  ```
  Overlays all non-empty values of the new metadata (e.g. Comic Vine) on top of the existing metadata.

  See the Lists tab for controlling how lists are handled.

  Example:
  existing(Series=the batman, Issue=1, Tags=[batman,joker,robin])
  + new(Series=Batman, Publisher=DC Comics, Tags=[mystery,action])

  = (Series=Batman, Issue=1, Publisher=DC Comics, Tags=[mystery,action])
  ```
  Tab `Add Missing`:
  ```
  Adds any metadata that is is missing in the existing metadata but present in the new metadata.

  See the Lists tab for controlling how lists are handled.

  Example:
  existing(Series=batman, Issue=1, Tags=[batman,joker,robin])
  + new(Series=Superman, Issue=10, Publisher=DC Comics, Tags=[mystery,action])

  = (Series=batman, Issue=1, Tags=[batman,joker,robin], Publisher=DC Comics)
  ```
  Tab `Lists`:
  ```
  Checking the "Merge Lists" check box will enable merging of list items, otherwise it will follow the merge mode, see the 'Overlay' and 'Add Missing' tabs.

  Example Merge:
  (Tags=[batman,joker,robin])
  + (Tags=[mystery,action])

  = (Tags=[batman,joker,robin,mystery,action])
  ```
  (`is is` typo is in the original; the port may fix it.)

Group `CBL Options`:
| Control | Label | Tooltip | Setting (default) |
|---|---|---|---|
| `cbxApplyCBLTransformOnCVIMport` | `Apply CBL Transforms on metadata download` | `Applies to all tags, not just CBL tags` | `Metadata_Options__apply_transform_on_import` (False) |
| `cbxApplyCBLTransformOnBatchOperation` | `Apply CBL Transforms when Copying to CBL Tags` | | `Metadata_Options__apply_transform_on_bulk_operation` (False) |

Group `CBL Transforms` (2-column grid; row, col):
| Pos | Control | Label | Setting (default False) |
|---|---|---|---|
| 0,0 | `cbxAssumeLoneCreditIsPrimary` | `Assume Lone Credit Is Primary` | `Metadata_Options__assume_lone_credit_is_primary` |
| 0,1 | `cbxCopyStoryArcsToTags` | `Copy Story Arcs to Generic Tags` | `Metadata_Options__copy_storyarcs_to_tags` |
| 1,0 | `cbxCopyCharactersToTags` | `Copy Characters to Generic Tags` | `Metadata_Options__copy_characters_to_tags` |
| 1,1 | `cbxCopyNotesToComments` | `Copy Notes to Comments` | `Metadata_Options__copy_notes_to_comments` |
| 2,0 | `cbxCopyTeamsToTags` | `Copy Teams to Generic Tags` | `Metadata_Options__copy_teams_to_tags` |
| 2,1 | `cbxCopyWebLinkToComments` | `Copy Web Link to Comments` | `Metadata_Options__copy_weblink_to_comments` |
| 3,0 | `cbxCopyLocationsToTags` | `Copy Locations to Generic Tags` | `Metadata_Options__copy_locations_to_tags` |

Save specifics: merge modes saved as `merge.Mode(combo.currentData())`. `use_short_tag_names`: only if it changed, the
setting is written and the main window refreshes its tag-name lists (`populate_tag_names()`, `adjust_tags_combo()`).

### 11.7 Tab "Rename"

| Control | Label (verbatim) | Setting (default) | Notes |
|---|---|---|---|
| `leRenameTemplate` | `Template:` | `File_Rename__template` (`{series} #{issue} ({year})`) | tooltip = `<pre>` + HTML-escaped `template_tooltip` (11.9) |
| `btnTemplateHelp` | `Template Help` | | opens the Template Help window (section 13), non-modal |
| `lblRenameTest` | (rich text, selectable, links) | | live preview, see below |
| `leIssueNumPadding` | `Issue # Zero Padding` | `File_Rename__issue_number_padding` (3) | max width 50, validator int 1..4; tooltip below |
| `cbxSmartCleanup` | `Use Smart Text Cleanup` | `File_Rename__use_smart_string_cleanup` (True) | tooltip below |
| `cbxChangeExtension` | `Change Extension Based On Archive Type` | `File_Rename__auto_extension` (True) | |
| `cbxMoveFiles` | `Move files when renaming` | `File_Rename__move` (False) | tooltip `If checked moves files to specified folder` |
| `cbxMoveOnly` | `Only Move files when renaming` | `File_Rename__only_move` (False) | tooltip `If checked only moves files to specified folders but does not change the filename.<br/>New folders will follow rename template.` |
| `cbxRenameStrict` | `Strict renaming` | `File_Rename__strict_filenames` (False) | tooltip `If checked will ensure reserved characters and filenames are removed for all Operating Systems.<br/>By default only removes restricted characters and filenames for the current Operating System.` |
| `leDirectory` | `Destination Directory:` | `File_Rename__dir` (`""`) | |
| `lblDir` | (resolved directory) | | see `dir_test` |
| `twLiteralReplacements` | `Literal Text Replacements` | `File_Rename__replacements[0]` (literal) | 3 columns `Find`, `Replacement`, `Strict Only` (checkbox), single selection |
| `twValueReplacements` | `Value Text Replacements` | `File_Rename__replacements[1]` (format value) | same columns |
| `btnAddLiteralReplacement` / `btnRemoveLiteralReplacement` | `Add Replacement` / `Remove Replacement` | | |
| `btnAddValueReplacement` / `btnRemoveValueReplacement` | `Add Replacement` / `Remove Replacement` | | |

Tooltips (HTML, verbatim):
* padding: `<html><head/><body><p><span style=" font-weight:600;">Issue # Zero Padding</span> dictates if the issue number should be padded on left with zeros.  A value of 2, for example, means that the number will always be at least two digits.</p></body></html>`
* smart cleanup: `<html><head/><body><p><span style=" font-weight:600;">&quot;Smart Text Cleanup&quot; </span>will attempt to clean up the new filename if there are missing fields from the template.  For example, removing empty braces, repeated spaces and dashes, and more.  Experimental feature.</p></body></html>`

Default replacements (`DEFAULT_REPLACEMENTS`, defaults module - see renamer spec) are shown as rows. Each row = `Replacement(find, replace, strict_only)`.

Behaviour:
* `move_only_clicked()`: if MoveOnly checked -> MoveFiles disabled + checked; else MoveFiles enabled; then `dir_test()`.
  (Not applied on load - port: apply on load too, GD-41.)
* `dir_test()` (MoveFiles clicked, MoveOnly clicked, directory edited): `lblDir.text = str(Path(leDirectory.text().strip()).resolve())`
  if MoveFiles or MoveOnly is checked, else `""`. (`resolve()` of `""` is the process CWD.) Port: show the resolved
  server directory (relative values resolved against "the archive's folder" -> display `<archive folder>/<value>`) and a
  validation error when it is outside the allowed roots.
* Add replacement: append row `("", "", strict_only=False)`; Remove: remove the current row if any.
* `rename_test()` triggered by: template edited, MoveFiles/MoveOnly/Strict/SmartCleanup/ChangeExtension clicked, padding
  edited, any replacement cell changed. `_rename_test(template)`:
  1. If padding text is not all digits -> set it to `"0"`.
  2. `fr = FileRenamer(None, platform="universal" if Strict else "auto", replacements=get_replacements())`.
  3. Requires the main window: `form_to_metadata()` (copies the editor form into its metadata); default sample
     `metadata = md_test` (built-in test record: "Cory Doctorow's Futuristic Tales of the Here and Now" #1, Comic Vine,
     ...; metadata area), `name = "cory doctorow #1.cbz"`.
  4. `md = main.metadata.copy(); md.series = None; md.pages = []`; if a comic is loaded and `md` is not empty -> use
     `main.metadata` and the archive file name instead of the sample.
  5. `fr.set_metadata(metadata, name)`, `move_only`, `move`, template, padding = `int(padding text)`, smart cleanup.
  6. `new = fr.determine_name(".cbz")` (always `.cbz`, ignores ChangeExtension). Label HTML: `"<pre>" + new + "</pre>"`
     plus, if `fr.warnings`: `'<span style="color: red"> Warnings:</span><br/>' + "<br/>".join(warnings)`;
     `rename_test_name = new`, `rename_error = None`.
     On ANY exception: `rename_error = e`; label `'<span style="color: red">Error:</span><br/> {e}'`.
  NOTE: `determine_name` mutates the metadata object it is given (`vars(md)` is updated in place: `issue` becomes the
  zero-padded string and helper keys are added) - here that is the live editor metadata or the global `md_test` (GD-36).
  The preview text is inserted into HTML without escaping (GD-42).
* `get_replacements()`: for each table, each row whose Find cell text is non-empty ->
  `Replacement(find, replacement, strict_only = (col2 check state == Checked))`; returns `Replacements(literal, value)`.

### 11.8 Tab "RAR Tools"

> **Superseded by `docs/plans/01-7zip-integration.md`:** the port has no RAR tool setting. The settings page shows a tab
> "Archive & 7-Zip" with the 7-Zip status (admin-configured path, version, "Erneut prüfen") and the conversion options.

* `lblRarHelp` (RichText label, word wrap, external links) - OS specific text (verbatim, the original strings are
  Markdown but displayed as rich text, so the Markdown syntax is shown literally - GD-43; port renders them as Markdown):

  Windows (`windowsRarHelp`):
  ```
  To write to CBR/RAR archives,
  you will need to have the tools from
  [WINRar](http://www.win-rar.com/download.html)
  installed. (ComicTagger only uses the command-line rar tool.)

  A restart is needed for a new path to take effect.
  ```
  Linux (`linuxRarHelp`):
  ```
  To write to CBR/RAR archives,
  you will need to have the shareware rar tool from RARLab installed.
  Your package manager should have rar (e.g. "apt-get install rar"). If not, download it
  from [RARLab](https://www.rarlab.com/download.htm),
  and install in your path.

  A restart is needed for a new path to take effect.
  ```
  macOS (`macRarHelp`):
  ````
  To write to CBR/RAR archives,
  you will need the rar tool.  The easiest way to get this is
  to install [homebrew](https://brew.sh/).

  Once homebrew is installed, run:
  ```bash
  brew install rar
  ```

  A restart is needed for a new path to take effect.
  ````
  (Each original string starts with a newline and is `textwrap.dedent`ed.)
* `label_7` `RAR program`, `leRarExePath` (text), `btnBrowseRar` `...`, `lblRarFound` (initial `RAR not found`).
* The RAR path setting belongs to the archiver plugin group (`group_for_plugin(Archiver)`, setting `rar`; internal name
  e.g. `Archive__rar`). If that setting does not exist the text box is disabled.
* `update_rar_path()` (on text edit, after browse, on load): `p = Path(text)`; label `RAR path: {p}` if `p` is absolute and
  an existing file; else `RAR path: {which("rar")}` if found on PATH; else `RAR path: RAR not found`.
* Browse (`select_file(leRarExePath, "RAR")`): file dialog for an existing file; on Windows name filter
  `Rar Program (Rar.exe)` (else all files); start directory = dirname of the current text; title `Find RAR program`;
  the chosen path goes into the text box.
* Save: write the text to the rar setting; if the setting is non-empty, prepend its directory to the process `PATH`
  (`utils.add_to_path`).

Port: this tab is server administration (the RAR executable lives on the server). No client file picker; validate the
path server-side (exists, executable). Do not mutate the process-wide `PATH`; pass the executable path to the RAR
archiver explicitly. Reading CBR is done with SharpCompress and does not need rar.exe; only writing does.

### 11.9 `template_tooltip` (verbatim, shown inside `<pre>` as tooltip of the template box)

```
The template for the new filename. Uses python format strings https://docs.python.org/3/library/string.html#format-string-syntax
Accepts the following variables:
{is_empty}         (boolean)
{data_origin}       (string)
{series}           (string)
{issue}            (string)
{title}            (string)
{publisher}        (string)
{month}            (integer)
{year}             (integer)
{day}              (integer)
{issue_count}      (integer)
{volume}           (integer)
{genre}            (string)
{language}         (string)
{comments}         (string)
{volume_count}     (integer)
{critical_rating}  (float)
{country}          (string)
{alternate_series} (string)
{alternate_number} (string)
{alternate_count}  (integer)
{gtin}             (string)
{imprint}          (string)
{notes}            (string)
{web_link}         (string)
{format}           (string)
{manga}            (string)
{black_and_white}  (boolean)
{page_count}       (integer)
{maturity_rating}  (string)
{story_arc}        (string)
{series_group}     (string)
{scan_info}        (string)
{characters}       (string)
{teams}            (string)
{locations}        (string)
{credits}          (list of dict({'role': string, 'person': string, 'primary': boolean, 'language': str}))
{writer}           (string)
{penciller}        (string)
{inker}            (string)
{colorist}         (string)
{letterer}         (string)
{cover artist}     (string)
{editor}           (string)
{tags}             (list of str)
{pages}            (list of dict({'Image': string(int), 'Type': string, 'Bookmark': string, 'DoublePage': boolean}))

CoMet-only items:
{price}            (float)
{is_version_of}    (string)
{rights}           (string)
{identifier}       (string)
{last_mark}        (string)
{cover_image}      (string)

Examples:

{series} {issue} ({year})
Spider-Geddon 1 (2018)

{series} #{issue} - {title}
Spider-Geddon #1 - New Players; Check In
```
(The string starts with a newline. Accuracy notes for the port: `GenericMetadata` has no `comments` field (it is
`description`), `characters/teams/locations` are sets (not strings), `genre`/`story_arc`/`series_group`/`web_link`/
`character`/`team`/`location`/`month_name`/`month_abbr`/`date`/`credit_<role>`/`credit_item_<role>` are computed by the
renamer; see the renamer spec for the authoritative variable list - GD-44.)

### 11.10 OK (`accept`) - validation and saving

1. `rename_test()`; if `rename_error`:
   * `ValueError` -> log `Invalid format string: %s`; critical `Invalid format string!` with HTML text
     `"Your rename template is invalid!<br/><br/>{error}<br/><br/>Please consult the template help in the settings and the documentation on the format at <a href='https://docs.python.org/3/library/string.html#format-string-syntax'>https://docs.python.org/3/library/string.html#format-string-syntax</a>"`; stay open.
   * other -> the original then evaluates `self.renamer.metadata` for the log call, but `SettingsWindow` has no
     `renamer` attribute -> `AttributeError` escapes (GD-34). Intended: critical `The formatter had an issue!` /
     `"The formatter has experienced an unexpected error!<br/><br/>{type}: {error}<br/><br/>Please open an issue at <a href='https://github.com/comictagger/comictagger'>https://github.com/comictagger/comictagger</a>"`; stay open.
2. RAR path -> setting; PATH update (see 11.8).
3. Padding text not digits -> `"0"`.
4. Copy all controls into the config (sections 11.2-11.7) in this order: General, Searching (thresholds, publisher
   filter via `utils.split(text, "\n")`), Filename parsing, `use_publisher_filter`, `sort_series_by_year`,
   `exact_series_matches_first`, `clear_tags`, CBL options/transforms, `remove_html_tables`, merge modes/lists, `cr`.
5. If there is no main window: return (the remaining settings are NOT saved and the dialog stays open - only relevant
   for tests).
6. Short tag names (see 11.6); Rename settings: template, padding `int(text)`, smart cleanup, auto extension, move, only
   move, dir (NOT stripped), strict, replacements.
7. Talker tabs -> config (`form_settings_to_config`, section 12) -> `validate_talker_settings(config, talkers)` (each talker's
   `parse_settings` is re-run, e.g. normalising default key/url to None).
8. `ctsettings.save_file(config, user_config_dir / "settings.json")`; `parent.config = config`; close (accepted).

Port requirements (settings):
* Work on a copy of the settings; validate everything first (template, padding 0..N integer, thresholds 1..100, rename
  dir inside allowed roots, rar path), show all validation errors next to the fields, and only then save atomically
  (write temp file + `File.Replace`/`File.Move(overwrite)`), then publish the new settings to the running services.
* Per-user vs. server-wide: the port must decide which settings are per user (UI preferences, rename template, merge
  modes, ...) and which are server-level (RAR path, cache, API keys may be either); document the decision in the settings spec.
* The live rename preview must use a COPY of the metadata (GD-36) and HTML-encode the preview (GD-42).

---

## 12. Metadata-source settings generator (`ui/talkeruigenerator.py`)

### 12.1 Data structures
* `TalkerTab(tab: QWidget, widgets: dict[setting_name, QWidget])`.
* `Sources(cbx_sources: QComboBox, tabs: list[(ComicTalker, TalkerTab)])`.
* `PasswordEdit`: line edit with password echo; trailing eye action toggles visibility (tooltips `Show password` /
  `Hide password`, icons `:/graphics/eye.svg` / `:/graphics/hidden.svg`).

### 12.2 `generate_source_option_tabs(tab, config, talkers) -> Sources`
1. In the `Metadata Download` tab create a grid: row 0 `Metadata Source:` + combo (`cbx_sources`, spanning 3 columns),
   row 1 horizontal line, row 2 a tab widget with one sub-tab per source, row 4 the label
   `Find more metadata plugin sources <a href='https://github.com/comictagger/comictagger/wiki/Comic-and-Manga-Information-Sources'>here</a>` (external link).
2. For each `(t_id, talker)` in `talkers` (dict order):
   1. Add combo item `text = talker.name`, `data = t_id` (BEFORE validation - GD-45).
   2. New grid. `generate_talker_info`: a row with the talker logo (100x100, URL mode, `talker.logo_url`) and a read-only
      HTML box (max height 100, external links) with `talker.about`; then a horizontal line.
   3. For each settngs option of the talker's group (`group_for_plugin(talker)`, declaration order):
      * skip if its `dest` was already created;
      * if `setting_name == f"{t_id}_key"` -> remember as key option; if `== f"{t_id}_url"` -> url option; continue;
      * skip if `not option.file` (command-line-only settings);
      * map by guessed type: `bool` -> checkbox (text = `display_name`, tooltip = `help`, spans all columns);
        `int` -> label + spin box range 0..9999; `float` -> label + double spin box 0..9999.99; `Path` -> label + text box +
        `Browse` button (native open-file dialog starting at the current value or the home dir; title `Select File`);
        `str` -> combo box with `str(choice)` items if `choices` is set, else password box if
        `setting_name.casefold().endswith("password")`, else text box; anything else -> skipped (debug log
        `Unsupported talker option found. Name: %s Type: %s`).
      * remember the widget under `setting_name`; mark `dest` created.
   4. If key or url option is missing -> `del talkers[t_id]` (mutates the caller's dict!) and skip this talker.
   5. `generate_api_widgets`: if the key option is a file setting -> password box (label = display name, e.g.
      `API Key`); if the url option is a file setting -> text box pre-filled with `talker.default_api_url`; a
      `Test API` button in column 2 of the url row (or the key row if there is no url box). Clicking it calls
      `talker.check_status(get_config_from_tab(tab, definitions[group]))` synchronously; result `(text, ok)` ->
      information `API Test Success` / text, or warning `API Test Failed` / text. (ComicVine texts: `The API key is valid`,
      `The API key is INVALID!`, `Failed to connect to the URL!`.)
   6. Vertical spacer; add the sub-tab titled `talker.name`; append `(talker, tab)`.

### 12.3 `settings_to_talker_form(sources, config)`
* Select the combo item whose data == `Sources__source` (index -1 = none if not found).
* For each widget: `setting = definitions[group].v[name]`; `value, is_default = settngs.get_option(config.values, setting)`;
  * line edit: placeholder = `str(setting.default)` if default is not None; if NOT default -> `setText(str(value))`
    (if it IS the default the text is left unchanged - GD-38);
  * combo: `setCurrentIndex(findText(str(value)))`; spin: `int(value)`; double spin: `float(value)`; checkbox: `bool(value)`;
  * failures are logged at debug level (`Failed to set value of %s for %s(%s)`) and ignored.

### 12.4 `get_config_from_tab(tab, group_definitions) -> dict[dest, value]`
For each widget: spin/double -> `value()`; line edit -> `text().strip()`; combo -> `currentText()`; checkbox -> `isChecked()`.
If the value is `""` or None -> `setting.default`. If the value is a `str` and the setting has a `type` -> `value = type(value)`
(exceptions propagate - GD-46). Warn `Guessed type is wrong on for '%s': expected: %s got: %s` on type mismatch. Key = `setting.dest`.

### 12.5 `form_settings_to_config(sources, config)`
`config.values.Sources__source = combo.currentData()`; `cfg = settngs.normalize_config(config, file=True, cmdline=True)`;
for each tab: `cfg.values[group].update(get_config_from_tab(...))`; return `settngs.get_namespace(cfg, file=True, cmdline=True)`.

Port requirements:
* Build the source settings UI from a metadata description each talker exposes (C# attribute/record:
  `TalkerSettingDescriptor(Name, DisplayName, Help, Type, Default, Choices, IsSecret, PersistToFile)`), rendered by a generic
  Blazor component with the same type -> control mapping.
* Secrets (API keys, passwords): never send the stored secret back to the browser; show "(set)" and allow replace/clear.
* `Test API` runs asynchronously with a timeout, never blocks the circuit; it must not persist anything.
* Validate talkers at startup (not in the UI) and never offer a source in the combo that has no settings tab (GD-45).
* "Default settings" must clear every generated field (GD-38).

---

## 13. Template Help window (`TemplateHelpWindow`, `ui/TemplateHelp.ui`)

Non-modal dialog (`show()`), title `Template Help`, 702x452, size grip, a read-only `QTextBrowser` with external links.
The HTML content below MUST be shown verbatim in the web UI (as a help panel/modal). Copied exactly from the .ui file
(XML entities decoded):

```html
<html>
     <head>
     <style>
table {
  font-family: arial, sans-serif;
  border-collapse: collapse;
  width: 100%;
}

td, th {
  border: 1px solid #dddddd;
  text-align: left;
  padding: 8px;
}

tr:nth-child(even) {
  background-color: #dddddd;
}
</style>
     </head>
     <body>
          <h1 style="text-align: center">Template help</h1>
          <p>The template uses Python format strings, in the simplest use it replaces the field (e.g. {issue}) with the value for that particular comic (e.g. 1) for advanced formatting please reference the

               <a href="https://docs.python.org/3/library/string.html#format-string-syntax">Python 3 documentation</a></p>
          Accepts the following variables:
<table>
     <tr>
          <th>Tag name</th>
          <th>Type</th>
     </tr>
     <tr><td>{is_empty}</td><td>boolean</td></tr>
     <tr><td>{tag_origin}</td><td>string</td></tr>
     <tr><td>{series}</td><td>string</td></tr>
     <tr><td>{issue}</td><td>string</td></tr>
     <tr><td>{title}</td><td>string</td></tr>
     <tr><td>{publisher}</td><td>string</td></tr>
     <tr><td>{month}</td><td>integer</td></tr>
     <tr><td>{year}</td><td>integer</td></tr>
     <tr><td>{day}</td><td>integer</td></tr>
     <tr><td>{issue_count}</td><td>integer</td></tr>
     <tr><td>{volume}</td><td>integer</td></tr>
     <tr><td>{genre}</td><td>string</td></tr>
     <tr><td>{language}</td><td>string</td></tr>
     <tr><td>{comments}</td><td>string</td></tr>
     <tr><td>{volume_count}</td><td>integer</td></tr>
     <tr><td>{critical_rating}</td><td>float</td></tr>
     <tr><td>{country}</td><td>string</td></tr>
     <tr><td>{alternate_series}</td><td>string</td></tr>
     <tr><td>{alternate_number}</td><td>string</td></tr>
     <tr><td>{alternate_count}</td><td>integer</td></tr>
     <tr><td>{gtin}</td><td>string</td></tr>
     <tr><td>{imprint}</td><td>string</td></tr>
     <tr><td>{notes}</td><td>string</td></tr>
     <tr><td>{web_link}</td><td>string</td></tr>
     <tr><td>{format}</td><td>string</td></tr>
     <tr><td>{manga}</td><td>string</td></tr>
     <tr><td>{black_and_white}</td><td>boolean</td></tr>
     <tr><td>{page_count}</td><td>integer</td></tr>
     <tr><td>{maturity_rating}</td><td>string</td></tr>
     <tr><td>{story_arc}</td><td>string</td></tr>
     <tr><td>{series_group}</td><td>string</td></tr>
     <tr><td>{scan_info}</td><td>string</td></tr>
     <tr><td>{characters}</td><td>string</td></tr>
     <tr><td>{teams}</td><td>string</td></tr>
     <tr><td>{locations}</td><td>string</td></tr>
     <tr><td>{credits}</td><td>list of dict({'role': string, 'person': string, 'primary': boolean, 'language': str})</td></tr>
     <tr><td>{writer}</td><td>(string)</td></tr>
     <tr><td>{penciller}</td><td>(string)</td></tr>
     <tr><td>{inker}</td><td>(string)</td></tr>
     <tr><td>{colorist}</td><td>(string)</td></tr>
     <tr><td>{letterer}</td><td>(string)</td></tr>
     <tr><td>{cover artist}</td><td>(string)</td></tr>
     <tr><td>{editor}</td><td>(string)</td></tr>
     <tr><td>{tags}</td><td>list of str</td></tr>
     <tr><td>{pages}</td><td>list of dict({'Image': string(int), 'Type': string, 'Bookmark': string, 'DoublePage': boolean})</td></tr>
     <tr><td>{price}</td><td>float</td></tr>
     <tr><td>{is_version_of}</td><td>string</td></tr>
     <tr><td>{rights}</td><td>string</td></tr>
     <tr><td>{identifier}</td><td>string</td></tr>
     <tr><td>{last_mark}</td><td>string</td></tr>
     <tr><td>{cover_image}</td><td>string</td></tr>
</table>
<pre>
Examples:

{series} {issue} ({year})
Spider-Geddon 1 (2018)

{series} #{issue} - {title}
Spider-Geddon #1 - New Players; Check In

</pre>
     </body>
</html>
```

Port notes:
* Render inside the app's layout; scope the embedded CSS to the help component (Blazor CSS isolation) so `table`/`td`/
  `tr` rules do not leak; for dark mode replace `#dddddd` row striping by theme variables.
* Inconsistencies between this table, the tooltip (11.9) and the renamer (GD-44): the help says `{tag_origin}`, the
  tooltip says `{data_origin}`; the metadata field is `data_origin` (`tag_origin` does not exist -> it would render
  literally as `{tag_origin}` because unknown keys are returned as `"{" + key + "}"`). `{comments}` does not exist
  (renders literally). The port should keep this text verbatim as the "original" help but SHOULD correct
  `{tag_origin}` -> `{data_origin}` and remove/annotate `{comments}` unless the renamer port adds aliases (recommended:
  add aliases `comments` -> `description`, `tag_origin` -> `data_origin` in the renamer so the documented names work).


(Section 13 verified on 2026-10-14 against `ui/TemplateHelp.ui`: after XML entity decoding, the HTML above is identical
to the `QTextBrowser` `html` property: 51 variable rows, `{tag_origin}` and `{comments}` included. Only the line endings
differ.)

---

## Known bugs & fixes

Paths are relative to `reference/comictagger/comictaggerlib/`. Line numbers refer to the reference checkout. A "~" marks
an approximate location (the defect spans a block). Severity: High = data loss, wrong files changed or crash. Medium =
wrong result or stuck UI. Low = cosmetic or misleading text. Cross-references: KI-REQ-xx / SRC-xx in
`10-known-github-issues.md`.

| ID | Location (file:line) | Defect | Failing scenario | Fix for the port | Severity |
|---|---|---|---|---|---|
| GD-01 | `seriesselectionwindow.py:637-680` | The category partition (exact matches first) is nested inside `if sort_series_by_year`. `Issue_Identifier__exact_series_matches_first` is never read. | The user unchecks "sort by year" but keeps "exact matches first": exact matches are no longer moved to the top. Unchecking "exact matches first" has no effect at all. | Independent steps as in 1.5.1 "Port requirement - ranking": sort by ratio, then the optional year sort, then the optional category partition. | Medium |
| GD-02 | `seriesselectionwindow.py:125-126` | `IdentifyThread.run()` does not catch `IssueIdentifierCancelled` (nor other exceptions). | Cancel in the identify progress dialog: the exception escapes the thread, `identifyComplete` is never emitted, and an unhandled-exception box or log trace appears. | The identification job returns a `Cancelled` state and shows no error on cancel. Other exceptions are reported as an error result. | Medium |
| GD-03 | `seriesselectionwindow.py:624-625` | `matcher_full` is built from the basic-sanitised search string and `matcher_basic` from the full-sanitised one (swapped). | Search `The Joker`: scores and categories compare full-sanitised names against the basic search string, so ratios are lower and "The Joker" is not categorised as an exact match. | Compare like with like: full vs full, basic vs basic (1.5.1). Vectors: `gui-dialogs-series-ranking.json`. | Medium |
| GD-04 | `seriesselectionwindow.py:640-650` | The year sort uses `natsorted` on `str(start_year)` / `str(count_of_issues)` with `reverse=True`; `"None"` sorts above digit keys. | Series without a start year appear FIRST in the descending year sort. | Numeric sort on nullable ints, DESC, nulls LAST, stable. | Low |
| GD-05 | `seriesselectionwindow.py:~552-560`; `taggerwindow.py:1256` | OK in the series dialog accepts with `issue_id = ""` and only the passed-in issue number. | With an empty or non-existent issue number, the talker returns an empty record and the main window shows `Could not find an issue ... for that series`. | OK acts as "Show Issues" until an issue is chosen. OK is enabled only while a series row is selected. | Medium |
| GD-06 | `issueselectionwindow.py:61-72` | `QueryThread` logs `TalkerError` and returns without emitting `finish`. | On a network/API error while loading issues, the progress dialog stays open forever and the user gets no message. | The issue fetch returns success or an error. Errors are shown in the dialog with Retry; the progress indicator always closes. | Medium |
| GD-07 | `seriesselectionwindow.py:562-585`; `issueselectionwindow.py:107` | Cancel only disconnects signals or hides the progress dialog. The worker thread keeps running, and the issue dialog still opens later. | The user cancels a slow search or issue query: network traffic and rate-limit budget are still consumed, and the issue window pops up after the cancel. | Cancel the `CancellationToken` so the HTTP call and job actually stop. Late results are discarded. | Medium |
| GD-08 | `seriesselectionwindow.py:592-600, 704` | Search errors and empty results are shown as a message box, and the series dialog is never shown, so `finished` is never emitted. The "No matches found!" text has the debug suffix `\nSeriesSelectionWindow`. | No result or a network error: the user loses the dialog context and must start over; a caller waiting on `finished` never gets a result. | Always show the dialog and render either the empty state (`No matches found!`) or the error with a Retry (= Re-Search) button. Always complete the dialog task. | Low |
| GD-09 | `issueselectionwindow.py:128` | `twList.clear()` also removes the header labels. | On the second "Show Issues" in the same series dialog, the issue table headers show `1 2 3` instead of `Issue Date Title`. | Clear only the data rows (rebuild the grid model). | Low |
| GD-10 | `issueselectionwindow.py:95-99, 138, 201`; `seriesselectionwindow.py:328, 543-552` | One issue dialog instance is reused. `initial_id` is never reset, `issue_number` is overwritten by the last clicked issue, and the LAST matching issue wins. | Show the issues of series A, click #5, cancel, then show series B: #5 (not the requested number) is pre-selected, or a stale `initial_id` from series A is used. | Reset per query and match against the originally requested issue number. Select the FIRST match in sorted order (2.2). | Medium |
| GD-11 | `seriesselectionwindow.py:332-354, 587` | Searches have no generation tracking, so results of an older search (Filter Publishers toggle, Re-Search) can arrive after a newer one. | Toggle "Filter Publishers" twice quickly: the list is filled by whichever thread finishes last. | Use a search generation counter or cancel the previous search; ignore stale results. | Low |
| GD-12 | `seriesselectionwindow.py:254-266, 718-730` | After `_fetch`, `update_row(row, item)` writes by row index into a table that is sortable while the update runs; re-sorting moves rows during the update. | The user sorted by Year and selects a row whose details change sort keys: cells of different rows get mixed. | Update the data model item (by id) and let the grid re-render. Never write by visual row index. | Low |
| GD-13 | `autotagprogresswindow.py:88-93`; `taggerwindow.py:2043-2048` | `success` is the `Result` object (always truthy), so every processed archive is removed from the list. The review dialog maps results to archives through the CURRENT selection (`KeyError` for removed ones). Same as #841 / KI-REQ-04. | With "Remove archives after successful tagging" on, archives with no or multiple matches also disappear; choosing "Yes" for the manual review then crashes with `KeyError`. | Remove only `Status == Success`. Keep `(Result, archive path)` pairs in the job result. | High |
| GD-14 | `autotagprogresswindow.py:115-125` | The read-failure result is returned but not added to any `OnlineMatchResults` list. | An archive with a corrupt tag block is not mentioned in the batch summary at all. | Add a `ReadFailures` category to the summary (KI-REQ-03). | Medium |
| GD-15 | `autotagprogresswindow.py:87` | Non-writable archives are skipped silently. | A read-only file or a RAR without the rar tool gets no log line and no summary entry; the user thinks it was processed. | Log it and add a summary category `Skipped (not writable)`. | Medium |
| GD-16 | `seriesselectionwindow.py:102` | `IdentifyThread` uses `Auto_Tag__use_publisher_filter` from the config, not the dialog's `Filter Publishers` checkbox. | The checkbox is unchecked in the dialog while the filter is enabled in settings: Auto-Identify still filters publishers (and vice versa). | Pass the dialog's current checkbox state into the identifier options. | Low |
| GD-17 | `seriesselectionwindow.py:244, 398` | The filter shows all rows only when `text.strip()` is empty, but matches with the UNSTRIPPED text. | Filter `"batman "` (trailing space) hides the `Batman` rows. | Trim the filter text before matching (vectors: `gui-dialogs-list-filter.json`). | Low |
| GD-18 | `issueselectionwindow.py:172-180` | The date tooltip uses the unstripped string with its leading `-`. | The tooltip shows `-2020-04` while the cell shows `2020-04`. | Tooltip = cell text. | Low |
| GD-19 | `matchselectionwindow.py:154` (also `autotagmatchwindow.py:~188-191`) | `assert match.md._cover_image is not None` and a non-empty `issue_id` are asserted. | Selecting the row of a candidate without a cover image raises `AssertionError`. | Show a placeholder cover; tolerate missing ids. | Medium |
| GD-20 | `autotagstartwindow.py` (`cbxClearMetadata` from the .ui; settings built ~line 140-155) | The "Clear Existing tags" checkbox is never initialised and never read; `clear_tags` comes from the config. | The user checks the box and tags are not cleared (or they are cleared although unchecked, if the setting is on). | Initialise it from `Auto_Tag__clear_tags` and honour it (see also #845 / KI-REQ-01 for the clear semantics). | Medium |
| GD-21 | `autotagstartwindow.py:154` | `search_string = leSearchString.text()` is used even when "Specify series search" is unchecked, and it is not trimmed. | The user types a string, then unchecks the box: all archives are still searched with the typed series name. | Use it only when checked, trimmed; empty = no override. OK is disabled when checked and blank. | Medium |
| GD-22 | `autotagprogresswindow.py:75` | The progress log uses the 0-based index. | With 5 archives the log says `Auto-Tagging 0 of 5` ... `4 of 5`. | `Auto-Tagging {i+1} of {n}`. | Low |
| GD-23 | `autotagprogresswindow.py:115`; `autotagmatchwindow.py:259` | The batch reads tags with the default merge (overlay, no list merge) instead of `Metadata_Options__tag_merge*`. The review dialog's filename fallback omits `split_words`, `allow_issue_start_with_letter` and `protofolius_issue_number_scheme`. | For an archive with CR + CIX tags and merge mode "Add missing", the batch uses overlay. Protofolius-style filenames parse differently in the batch and in the review. | Use the configured merge settings and the same parser options everywhere (one shared helper). | Medium |
| GD-24 | `autotagprogresswindow.py:117-120`; `taggerwindow.py:105` | `OptionalMessageDialog.critical` is called from worker threads. | A tag read failure during the batch, or a fetch error after Search Online, makes a Qt GUI call off the GUI thread: undefined behaviour, possible crash or hang. | Workers never touch the UI. Errors become result entries and log lines marshalled to the UI (section 0). | High |
| GD-25 | `tag.py:61-64` (with `autotagprogresswindow.py:142-148`) | "Ignore leading numbers" is applied twice (the thread's regex and the `identify_comic` regex) and to every series source, including existing tags and the explicit search-string override. | The override `2000 AD` or the tagged series `100 Bullets` is searched as ` AD` / ` Bullets`. | Apply it once, only to the filename-derived series, then trim; keep the original if the result is empty (vectors: `gui-dialogs-leading-numbers.json`). | Medium |
| GD-26 | `tag.py:61-64`; `autotagprogresswindow.py:~133-160` | Identification hints (year removal, stripped series, override, assumed issue "1") are written into the same `md` that is later merged and saved (SRC-01). | With "Don't use year", the written tags lose the year; the series name is altered by leading-number stripping (#780, #524). | Keep the search-terms object separate from the metadata that is merged (KI-REQ-01). | High |
| GD-27 | `autotagprogresswindow.py:56-60, 96-99, 185` | Cancel works by raising `IssueIdentifierCancelled` from the logging and rate-limit callbacks, which can fire at any point (also outside `identify_comic`, e.g. while logging after the tags were saved). | Cancel right after a successful write: the exception escapes `run` and the archive is not reported as a success. In the worst case the exception leaves the loop mid-archive. | Use a cooperative `CancellationToken` checked between steps; never throw from logging; always report written archives as successes. Confidence: medium (the exact escape paths depend on timing). | Medium |
| GD-28 | `autotagmatchwindow.py:225-235` | The cancel confirmation is a message box with only OK; closing it with X continues matching. | After an accidental Escape, the user can only confirm the cancel (or must know to close the box with X). | A Yes/No confirmation (`Cancel matching?`); No keeps the dialog open. | Low |
| GD-29 | `autotagmatchwindow.py:~284-292` | `matched_comics.append(ca)` also runs after a write failure, and read/fetch errors silently advance to the next set. | When a write fails, the archive is removed from the file list as if matched, and the user loses track of it. | Report only successful writes; stay on the archive and offer Retry / Skip. | Medium |
| GD-30 | `renamewindow.py:68, 119-188` | `rename_list` is never cleared; each preview appends to it. | Open "Rename Settings" and press OK (the preview re-runs): the list now has 2x entries, `zip` uses the FIRST (stale) names, and files are renamed with the old template. | Rebuild the list on every preview; execute exactly the rows shown. | High |
| GD-31 | `renamewindow.py:72` | The `FileRenamer` (and its platform from `strict_filenames`) is created once in `__init__`. | After toggling "Strict renaming" in Rename Settings, the preview and the rename still use the old platform rules. | Create the renamer per preview from the current settings. | Medium |
| GD-32 | `renamewindow.py:182-188` | Rows whose tags failed to read still get their computed name appended and are renamed. A template error stops the preview and leaves a partial list. | With corrupt tags, the file is renamed using filename-derived metadata despite the red error row. After a template error, OK still renames the rows computed so far. | Exclude error rows; a template error disables OK. | Medium |
| GD-33 | `renamewindow.py:244` | Unwritable archives are skipped silently. | A read-only file is not renamed and no message appears. | A result summary entry `skipped (not writable)`. | Low |
| GD-34 | `settingswindow.py:588-592` | The non-`ValueError` formatter error path logs `self.renamer.metadata`, but `SettingsWindow` has no `renamer` attribute. | A template raising e.g. `TypeError` / `KeyError` makes `AttributeError` escape `accept()`; the intended error box is never shown. | Show the "formatter had an issue" message with the exception; do not reference a non-existent object. | Medium |
| GD-35 | `settingswindow.py:200` | The publisher filter tooltip says "separated by commas", but the value is split on newlines. | The user enters `Panini, Abril` on one line: it becomes one entry `Panini, Abril`, and the filter never matches. | Tooltip `Enter one publisher name per line.`; split on `\r?\n`. | Low |
| GD-36 | `settingswindow.py:406-437` | The live rename preview calls `determine_name` on the live editor metadata or the global `md_test`, and it mutates that object (zero-padded issue, helper keys) - SRC-05. | Opening Settings with a comic loaded changes `issue` `1` to `001` in the editor metadata, and the next save writes it. | Render from an immutable copy. | High |
| GD-37 | `settingswindow.py:164, 604-612, 683-688` | The dialog edits the caller's config object in place (`self.config = config`) and writes values step by step, so an exception or early return later in `accept()` (no main window, talker validation error, `int()` of the padding) leaves a half-applied, unsaved config in memory. Confidence: medium. | Talker validation raises after the RAR/CR/short-name values were assigned: the dialog stays open, and Cancel no longer reverts those values. | Edit a copy, validate everything, save atomically, and publish only on success. | Medium |
| GD-38 | `ui/talkeruigenerator.py:~262-270`; `settingswindow.py:702-703` | `settings_to_talker_form` only sets text boxes when the value is NOT the default, so "Default Settings" leaves old API keys/URLs in the fields (and OK saves them again). | After a reset to defaults, the API key field still shows the old key, and it is saved on OK. | Always set (or clear) every generated field. | Medium |
| GD-39 | `settingswindow.py:703` | Reset builds defaults for EVERY group, including `internal` and the runtime/command-line options (config paths, window state). | After a reset, runtime options (e.g. the `Runtime_Options__config` dirs, tags_read/write) are replaced by defaults and saved with the settings. | Reset only the user-facing groups shown in the dialog. | Medium |
| GD-40 | `settingswindow.py:694-700` | `shutil.rmtree(user_cache_dir, ignore_errors=True)` runs on a configurable directory. | If the cache dir is configured to a shared or parent folder, all its contents are deleted; concurrent searches fail. | Delete only cache files ComicTagger owns, under a lock; admin-only. | High |
| GD-41 | `settingswindow.py:460-468` (+ `move_only_clicked`) | `switch_parser` re-enables "Allow issue start with letter" even when Protofolius is checked. The Protofolius and Move-only dependency rules are not applied on load. | When loading with protofolius on, the "Allow letter" checkbox is editable; switching the parser breaks the rule. | Apply the dependency rules on load and after every related change. | Low |
| GD-42 | `settingswindow.py:437-448` | The rename preview and the error text are inserted into a rich-text label without HTML escaping. | A series `<b>X</b>` or a template error text containing `<` produces broken or injected markup in the preview. | HTML-encode all dynamic text (Blazor default encoding, never `MarkupString`). | Medium (XSS in a web UI) |
| GD-43 | `settingswindow.py:48-79, 172-179` | The RAR help strings are Markdown but are shown in a rich-text label. | The help displays a literal `[WINRar](http://...)` and code fences. | Render them as Markdown (or convert them to HTML). | Low |
| GD-44 | `settingswindow.py:81` (`template_tooltip`); `ui/TemplateHelp.ui:67` | The template variable docs are inaccurate: `{tag_origin}` (help) vs `{data_origin}` (tooltip), `{comments}` does not exist, collection types are documented as strings, and computed variables are missing. | A user who uses `{comments}` or `{tag_origin}` gets a literal `{comments}` in the filename (SRC-06). | Generate the help from the renamer's real variable list, or add the aliases `comments`->`description` and `tag_origin`->`data_origin`; reject unknown fields (SRC-06). | Low |
| GD-45 | `ui/talkeruigenerator.py:381, 445` | The source combo item is added before validation. Talkers without key/url options are deleted from the caller's `talkers` dict (mutation) but stay in the combo. | A plugin without `{id}_key` is selectable in "Metadata Source" but has no tab; selecting it saves a source that no longer exists. | Validate talkers at startup; the combo lists only valid sources; never mutate the shared registry. | Medium |
| GD-46 | `ui/talkeruigenerator.py:310-313` | Exceptions from `value = typ(value)` propagate out of `get_config_from_tab` (used by OK and `Test API`). | Invalid text for a typed setting (e.g. a URL type that rejects the input) raises an unhandled exception, and the settings are not saved. | Validate per field and show the error next to the field. Confidence: medium (depends on the talker setting types). | Low |
