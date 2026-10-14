# 08 - GUI: Main Window and Associated Widgets (porting spec)

Area key: `gui-main`
Reference sources (relative to `reference/comictagger`):
`comictaggerlib/taggerwindow.py`, `comictaggerlib/ui/taggerwindow.ui`, `comictaggerlib/fileselectionlist.py` (+ `.ui`),
`comictaggerlib/coverimagewidget.py` (+ `.ui`), `comictaggerlib/pagelisteditor.py` (+ `.ui`), `comictaggerlib/pagebrowser.py` (+ `.ui`),
`comictaggerlib/crediteditorwindow.py` (+ `.ui`), `comictaggerlib/imagepopup.py` (+ `.ui`), `comictaggerlib/exportwindow.py` (+ `.ui`),
`comictaggerlib/logwindow.py`, `comictaggerlib/applicationlogwindow.py`, `comictaggerlib/optionalmsgdialog.py`,
`comictaggerlib/ui/customwidgets.py`, `comictaggerlib/ui/qtutils.py`, `comictaggerlib/gui.py`.

Target: C# / .NET 10 Blazor Server web app. The server works on files below configured path roots
(see the config spec). All "file dialogs" of the desktop app become a server-side file/folder browser that is
restricted to the configured roots. All modal Qt dialogs become Blazor modal components (awaitable
`Task<TResult>` dialog service). All Qt threads become `Task`s / background services with progress pushed
to the circuit via `InvokeAsync(StateHasChanged)`.

> STATUS: complete (sections 0-12 plus "Known bugs & fixes"). Section numbers follow the original reading order, not their position in the file.

---

## 0. Conventions used in this document

* "FR-x" = functional requirement for the web UI.
* "Original:" describes the exact Python/Qt behaviour; "Port:" describes what the C# port must do (and where it deliberately differs to fix a bug).
* Config keys are referenced by their settngs internal name, e.g. `internal__sort_column` = group `internal`, setting `sort_column`. See spec for settings (ctsettings) for definitions.
* `md` = `GenericMetadata` (see metadata spec). `ca` = `ComicArchive` (see archive spec).

## 1. Main window (`taggerwindow.py`, class `TaggerWindow`)

### 1.1 Responsibilities (overview)

The main window ties together:

* a **file list** (`FileSelectionList`, right side of a horizontal splitter) holding `ComicArchive` objects;
* a **metadata edit form** (left side, `tabWidget` with tabs *Details*, *Credits*, *Notes*, *Pages* (page list editor) — exact tab list in 1.21);
* an **archive info box** (cover thumbnail `CoverImageWidget` in ArchiveMode + labels file name, archive type, page count, list of tag types present);
* **read-tag / write-tag selectors** (checkable combo boxes `cbSelectedReadTags` (re-orderable) and `cbSelectedWriteTags`) and **metadata source selector** (`cbx_sources`);
* the menus/toolbar actions (1.13 / 1.21), status bar, dialogs (settings, rename, auto-tag, series search, export, page browser, log windows).

State held by the window (port: a scoped "editor session" service per Blazor circuit):

| field | type | initial | meaning |
|---|---|---|---|
| `comic_archive` | `ComicArchive?` | `None` | currently loaded archive (the "current row" of the file list) |
| `metadata` | `GenericMetadata` | empty | the metadata last loaded/assembled; form edits are copied into it by `form_to_metadata()` |
| `dirty_flag` | bool | False | form differs from what was loaded |
| `page_browser` | window or None | None | open page browser |
| `atprogdialog` | auto-tag progress dlg | None | |
| `droppedFiles` | list[str] | [] | paths from the last drag-enter |
| `config[0]` | settings namespace | | shared settings (see settings spec) |
| `talkers` | dict[str, ComicTalker] | | metadata sources (plugins) keyed by talker id |

### 1.2 `md_attributes` mapping (metadata field -> form widget)

This mapping drives (a) enabling/disabling of widgets according to the selected *write* tag styles and
(b) credit-column enabling. Value `None` = no widget; an `int` = column index inside the credits table.
A tuple = several widgets that are enabled/disabled together.

| md field (attribute name as used in `Tag.supported_attributes`) | widget(s) (objectName) | widget kind |
|---|---|---|
| `data_origin` | None | |
| `issue_id` | None | |
| `original_hash` | (`cbHashName`, `leOriginalHash`) | combo (hash algo name) + line edit |
| `series` | `leSeries` | line edit |
| `issue` | `leIssueNum` | line edit |
| `title` | `leTitle` | line edit |
| `publisher` | `lePublisher` | line edit |
| `month` | `lePubMonth` | line edit (int 1..12) |
| `year` | `lePubYear` | line edit (int 1900..2099) |
| `day` | `lePubDay` | line edit (int 1..31) |
| `issue_count` | `leIssueCount` | line edit (int 1..99999) |
| `volume` | `leVolumeNum` | line edit (int 1..99999) |
| `genres` | `leGenre` | line edit, comma separated |
| `language` | `cbLanguage` | combo (display = language name, data = ISO 639-1 alpha_2) |
| `description` | `teComments` | multi-line text |
| `volume_count` | `leVolumeCount` | line edit (int 1..99999) |
| `critical_rating` | `dsbCriticalRating` | double spin box |
| `country` | `cbCountry` | combo (display = country name, data = ISO 3166 alpha_2) |
| `alternate_series` | `leAltSeries` | line edit |
| `alternate_number` | `leAltIssueNum` | line edit (int validator 1..99999 — see bug GM-09) |
| `alternate_count` | `leAltIssueCount` | line edit (int 1..99999) |
| `gtin` | `leGtin` | line edit, validated (salmon background when invalid) |
| `imprint` | `leImprint` | line edit |
| `notes` | `teNotes` | multi-line text |
| `web_links` | (`leWebLink` (a QListWidget despite the name), `btnOpenWebLink`, `btnAddWebLink`, `btnRemoveWebLink`) | editable list + 3 buttons |
| `format` | `cbFormat` | editable combo |
| `manga` | `cbManga` | combo (data values in 1.4) |
| `black_and_white` | `cbBW` | checkbox |
| `page_count` | None | |
| `maturity_rating` | `cbMaturityRating` | editable combo |
| `story_arcs` | `leStoryArc` | line edit, comma separated |
| `series_groups` | `leSeriesGroup` | line edit, comma separated |
| `scan_info` | `leScanInfo` | line edit |
| `characters` | `teCharacters` | multi-line text, one per line |
| `teams` | `teTeams` | multi-line text, one per line |
| `locations` | `teLocations` | multi-line text, one per line |
| `credits` | (`twCredits`, `btnAddCredit`, `btnEditCredit`, `btnRemoveCredit`) | table + buttons |
| `credits.person` | column 3 | |
| `credits.language` | column 2 | |
| `credits.role` | column 1 | |
| `credits.primary` | column 0 | |
| `tags` | `teTags` | multi-line text, comma separated |
| `pages`, `page.type`, `page.bookmark`, `page.double_page`, `page.image_index`, `page.size`, `page.height`, `page.width`, `price`, `is_version_of`, `rights`, `identifier`, `last_mark` | None | (pages handled by the page list editor) |

NOTE: the page attributes are spelled `page.*` here but `pages.*` in `Tag.supported_attributes`; they have no widget so it
does not matter here (the page list editor has its own mapping, section 5).

Supported attributes of the only built-in tag style, ComicRack `cr` (`comicapi/tags/comicrack.py`):
`original_hash, series, issue, issue_count, title, volume, genres, description, notes, alternate_series, alternate_number,
alternate_count, story_arcs, series_groups, publisher, imprint, day, month, year, language, web_links, format, manga,
black_and_white, maturity_rating, critical_rating, scan_info, pages, pages.bookmark, pages.double_page, pages.height,
pages.image_index, pages.size, pages.type, pages.width, page_count, characters, teams, locations, credits, credits.person, credits.role`.
Therefore with only `cr` selected for writing, these widgets are DISABLED (greyed): `leVolumeCount`, `cbCountry`, `teTags`,
credits columns *Primary* (0) and *Language* (2). `original_hash` is additionally gated by "Enable embedding hashes" (1.10).
The base class `Tag` lists every attribute (`web_link` singular there — irrelevant because subclasses override the set).

### 1.3 Construction / startup sequence (`__init__`, `_post_show`)

1. Load UI. Build `md_attributes`. Store the line-edit palette as `qtutils.active_palette` (used by `enable_widget` to restore colours).
2. `setup_logger()`: read `<user_log_dir>/ComicTagger.log` as UTF-8 (on any exception use ""), create the `ApplicationLogWindow` with a
   `QTextEditLogger` (format `"%(asctime)s | %(name)s | %(levelname)s | %(message)s"`, level DEBUG), append the old log text (stripped)
   and attach the handler to the root logger. Port: an "Application log" page that shows the server log tail (admin only) — see section 10.
3. Create cover widget (ArchiveMode), page list editor (inside tab *Pages*), file selection list (inside `widgetListHolder`, given
   `dirty_flag_verification` as callback). Connect `selectionChanged -> load_archive`, `listCleared -> file_list_cleared`.
   Restore list sorting from `internal__sort_column`, `internal__sort_direction`.
4. Labels inside the form scroll area: font size reduced by 2 if > 10pt, italic. (Port: CSS — labels small/italic.)
5. Tag selection defaults:
   * if `Runtime_Options__tags_write` empty -> use `internal__write_tags`; same for read with `internal__read_tags`;
   * if still empty -> all enabled tag ids (`[tag.id for tag in tags.values() if tag.enabled]`);
   * remove every id not in enabled tags (unknown plugin tags);
   * if `Runtime_Options__preferred_hash` empty -> `internal__embedded_hash_type`.
6. Create per-tag actions (`tag_actions()`): for every registered tag (enabled or not):
   * menu *View Raw Tags* -> `"View Raw {tag.name()} Tags"`, status tip `"View raw {tag.name()} tag block from file"`, enabled = `tag.enabled`; triggers `view_raw_tags(tag.id)`.
   * menu *Remove Tags* -> `"Remove Raw {tag.name()} Tags"`, status tip `"Remove {tag.name()} tags from comic archive"`, enabled = `tag.enabled`; triggers `prompt_remove_tags([tag.id])`.
7. `config_menus()` (wire actions, 1.13), `populate_combo_boxes()` (1.4). Any exception -> critical dialog "Failed to populate forms" with traceback.
8. `reset_app()`; set validators (1.5); editable combos `cbFormat`, `cbMaturityRating` do not accept drops.
9. Wire signals: read-tags combo `dropdownClosed -> select_read_tags`; write-tags combo `itemChecked -> select_write_tags`;
   `cbx_sources.currentIndexChanged -> select_source` (`Sources__source = itemData(index)`); credit buttons; `twCredits.cellDoubleClicked -> edit_credit`; `btnOpenWebLink -> open_web_link`;
   dirty-flag signals (1.7); page list editor `modified -> set_dirty_flag`, `firstFrontCoverChanged -> front_cover_changed`,
   `listOrderChanged -> page_list_order_changed`; `tabWidget.currentChanged -> tab_changed` (layout only); `leGtin.textChanged -> gtin_changed`;
   page list editor blur checkbox synced to `General__blur` (initial value from config; clicking the checkbox writes it back).
10. Add actions to the file list context menu: AutoIdentify, AutoTag, CopyTags, Rename, RemoveAuto, Repackage (in that order, appended after the list's own actions).
11. Create `ExportWindow` and connect `export -> _repackage_archive` (done twice in the original: in `__init__` and again at the end of `_post_show`; harmless duplication — port creates it once).
12. Initial `selected_write_tags`/`selected_read_tags` attributes are set to `[first enabled tag]` but never used elsewhere (dead code).
13. `_post_show(file_list)` (after the window is shown): `update_tag_tweaks()` (exception -> warning "Failed to update form for current tags");
    add CLI-provided paths to the file list (exception -> warning "Failed to load comics"); restore geometry and splitter sizes
    (`internal__form_width` != -1 -> `[form_width, list_width]`);
    then the optional dialogs:
    * if `Dialog_Flags__show_disclaimer`: OptionalMessageDialog "Welcome!" (Markdown text below), checkbox "Don't show this message again" -> `show_disclaimer = not checked`.
    * if `Dialog_Flags__notify_plugin_changes`: "Plugins Have moved!" (text below), checkbox -> `notify_plugin_changes = not checked`.
    * if `General__check_for_new_version`: version check (1.20). Exceptions -> critical "Failed to check for new version" (text and title identical).

Welcome text (Markdown, verbatim after dedent):
```text
Thanks for trying ComicTagger!

Be aware that this is beta-level software, and consider it experimental.

You should use it very carefully when modifying your data files.  As the
license says, it's "AS IS!"

Also, be aware that writing tags to comic archives will change their file hashes,
which has implications with respect to other software packages.  It's best to
use ComicTagger on local copies of your comics.

Additional metadata sources are listed [here] along with links to available plugins.

COMIC VINE NOTE: Using the default API key will serverly limit search and tagging
times. A personal API key will allow for a **5 times increase** in online search speed. See the
[Wiki page]
for more information.

Have fun!

[here]: https://github.com/comictagger/comictagger/wiki/Comic-and-Manga-Information-Sources
[Wiki page]: https://github.com/comictagger/comictagger/wiki/UserGuide#comic-vine
```
Plugins text (Markdown; `{user_plugin_dir}` = `Runtime_Options__config.user_plugin_dir`; the inner block is a fenced ```` ```plain ```` block):
```text
Due to techinical issues the Metron is not supported anymore and the GCD plugin is no longer bundled in ComicTagger!

You will need to download the .zip or .whl from the GitHub release page to:
  [fenced block, language "plain"]: {user_plugin_dir}
GCD: https://github.com/comictagger/gcd_talker/releases

For more information on installing plugins see the wiki page:

https://github.com/comictagger/comictagger/wiki/Installing-plugins
```
Port: the welcome text should be adapted for the web app (the "local copies" advice remains valid); typos ("serverly", "techinical")
may be fixed. The plugin notice is desktop-specific (plugins are installed by the server admin) — show it only to admins or drop it.
Per-user "don't show again" flags must be persisted per user (not globally) in a multi-user deployment.

### 1.4 Combo box population (`populate_combo_boxes`, `populate_tag_names`)

* **Write / read tag combos**: one item per *enabled* tag in registry order; text = `tag.id.upper()` if `Metadata_Options__use_short_tag_names` else `tag.name()`; data = `tag.id`. Both combos are cleared first (`populate_tag_names` is also called by the settings window after settings change).
* `adjust_tags_combo()` (1.10).
* **Hash name combo** `cbHashName`: `sorted(hashlib.algorithms_available)` (plain ordinal sort). The set depends on the OpenSSL build (e.g. `blake2b, blake2s, md4, md5, md5-sha1, ripemd160, sha1, sha224, sha256, sha384, sha3_224, sha3_256, sha3_384, sha3_512, sha512, sha512_224, sha512_256, shake_128, shake_256, sm3, whirlpool`). Port: list only the algorithms the .NET hash implementation supports (see metadata spec for `FileHash`), ordinal sort. Recommended: `md5, sha1, sha256, sha384, sha512` (+ `sha3_256, sha3_384, sha3_512` when `SHA3_256.IsSupported`; `blake2b/blake2s` via NuGet `Blake2Fast`). `internal__embedded_hash_type` must be one of the offered names; a hash name read from a file that is not in the list must still be displayed (free-text combo) and preserved.
* **Sources** `cbx_sources`: one item per talker: text = `talker.name`, data = talker id (insertion order of the `talkers` dict); then `adjust_source_combo()` selects `findData(Sources__source)`.
* **Country** `cbCountry`: first item `("", "")`, then every ISO 3166-1 country `(name, alpha_2)` from the `isocodes` package, sorted with `natsort.humansorted` by **name** (locale-aware, case-insensitive natural sort). Port: use a static ISO 3166 table (embedded JSON generated from the Debian `iso-codes` data that `isocodes` ships) and sort with a culture-invariant, case-insensitive natural comparer.
* **Language** `cbLanguage`: first item `("", "")`, then every entry of `isocodes.extended_languages` that has an `alpha_2` code: `(name, alpha_2)`, humansorted by name. Port: embed the ISO 639 table (alpha_2, alpha_3, bibliographic, common_name, name) as JSON (also needed by `get_language_iso`, see utils spec 02).
* **Manga** `cbManga` (text, data): `("", "")`, `("Yes", "Yes")`, `("Yes (Right to Left)", "YesAndRightToLeft")`, `("No", "No")`.
* **Maturity rating** `cbMaturityRating` (editable; all data ""): `"", "Everyone", "G", "Early Childhood", "Everyone 10+", "PG", "Kids to Adults", "Teen", "M", "MA15+", "Mature 17+", "R18+", "X18+", "Adults Only 18+", "Rating Pending"`.
* **Format** `cbFormat` (editable), in this exact order (note the duplicate "-1" and the literal "B&&W"):
  `"", ".1", "-1", "1 Shot", "1/2", "1-Shot", "Annotation", "Annotations", "Annual", "Anthology", "B&W", "B/W", "B&&W", "Black & White", "Box Set", "Box-Set", "Crossover", "Director's Cut", "Epilogue", "Event", "FCBD", "Flyer", "Giant", "Giant Size", "Giant-Size", "Graphic Novel", "Hardcover", "Hard-Cover", "King", "King Size", "King-Size", "Limited Series", "Magazine", "-1", "NSFW", "One Shot", "One-Shot", "Point 1", "Preview", "Prologue", "Reference", "Review", "Reviewed", "Scanlation", "Script", "Series", "Sketch", "Special", "TPB", "Trade Paper Back", "WebComic", "Web Comic", "Year 1", "Year One"`.
  Port: de-duplicate ("-1" twice) and drop "B&&W" (a Qt mnemonic-escape artefact; when chosen it is stored literally as "B&&W"). Render as `<input list="formats">` + `<datalist>` so free text stays possible.

### 1.5 Field validators (desktop) -> web validation

| widget | Qt validator | Port rule |
|---|---|---|
| `lePubYear` | `QIntValidator(1900, 2099)` | Qt's validator only blocks *typing* invalid chars / too many digits; "Intermediate" values like `18` are accepted while typing and saved as-is. Port: integer 1..9999, warn (not block) outside 1900..2099. |
| `lePubMonth` | `QIntValidator(1, 12)` | integer 1..12 |
| `lePubDay` | `QIntValidator(1, 31)` | integer 1..31 (original TODO: full date not checked). Port: if year+month+day all set, validate with `DateTime.DaysInMonth`, show warning. |
| `leIssueCount`, `leVolumeNum`, `leVolumeCount`, `leAltIssueCount` | `QIntValidator(1, 99999)` | integer 1..99999 |
| `leAltIssueNum` | `QIntValidator(1, 99999)` | **BUG GM-09**: alternate issue *number* is a string like `"12.1"`/`"1A"` in the model; port must NOT restrict to integers — treat like `leIssueNum` (free text normalised via `IssueString`). |
| `leGtin` | none; on every text change `gtin_changed()` | trimmed text; if non-empty and `is_valid_gtin(text)` is false -> background `salmon`; else normal. Never blocks saving. Vectors: `testdata/gui-main-gtin.json`. |
| `dsbCriticalRating` | spin box range from .ui (see 1.21) | |

`QIntValidator` semantics: the line edit cannot contain non-digit characters typed by the user, but `setText` from metadata bypasses
validation, so out-of-range values (year `0`, month `13`) loaded from a file are displayed and saved back unchanged.

### 1.6 Form <-> metadata conversion

#### `metadata_to_form()` (copy `self.metadata` into widgets)

`assign_text(field, value)`: if `value is not None` -> `field.setText(str(value))`; if `None` the widget is **left unchanged**
(callers clear the form first when needed; see pitfalls). `str()` of an int gives decimal; of a float e.g. `5.0`. (QTextEdit `setText`
auto-detects rich text: a description that looks like HTML is rendered as HTML and `toPlainText()` later returns the stripped text — see bug GM-14.)

Step by step:
1. `original_hash = md.original_hash or FileHash("", "")`; `cbHashName.setCurrentText(original_hash.name or internal__embedded_hash_type)`; `leOriginalHash = original_hash.hash`.
2. Text fields: series, issue, issue_count, volume, volume_count, title, publisher, month, year, day, imprint, description (`teComments`), notes (`teNotes`), scan_info, alternate_series, alternate_number, alternate_count, gtin.
3. `leGenre = ",".join(md.genres)`; `leStoryArc = ",".join(md.story_arcs)`; `leSeriesGroup = ",".join(md.series_groups)` (no space after comma).
4. Web links: clear the list, then `add_weblink_item(u.url)` for each `md.web_links` (string form of the parsed Url).
5. `teCharacters/teTeams/teLocations = "\n".join(set)`.
6. `dsbCriticalRating.setValue(md.critical_rating or 0.0)`.
7. Format: if `md.format` not None and != "": `i = cbFormat.findText(md.format)` (exact, case-sensitive); if -1 -> `setEditText(md.format)` else `setCurrentIndex(i)`. If empty/None -> **unchanged**.
8. Maturity rating: same as format, but empty/None -> `setCurrentIndex(0)` ("").
9. Language: if not None -> `setCurrentIndex(cbLanguage.findData(md.language))` (exact, case-sensitive match on the ISO code; **-1 if not found = blank combo, value lost on next save, bug GM-03**); else index 0.
10. Country: if not None -> `setCurrentIndex(cbCountry.findText(md.country))` — matches the country **name** (display text), not the code; else 0.
11. Manga: if not None -> `setCurrentIndex(cbManga.findData(md.manga))` (exact match on "Yes"/"YesAndRightToLeft"/"No"); else 0.
12. `cbBW.setChecked(bool(md.black_and_white))`.
13. `teTags = ", ".join(md.tags)` (comma + space).
14. Credits table: `setRowCount(0)`; disable sorting; for each credit `add_new_credit_entry(row, credit)` (always all credits, even unsupported roles); re-enable sorting.
15. If an archive is loaded: `page_list_editor.set_data(comic_archive, md.pages)`.
16. `update_credit_colors()`; `toggle_enable_embedding_hashes()`.

`add_new_credit_entry(row, credit)`: insert row; col 1 = role (tooltip = role); col 2 = display language
(`utils.get_language_from_iso(credit.language) or credit.language`), tooltip = raw `credit.language`, UserRole data = raw `credit.language`;
col 3 = person (tooltip = person); col 0 = "" then `update_credit_primary_flag(row, credit.primary)`. All cells read-only, selectable.

#### `form_to_metadata()` (build a NEW `GenericMetadata` from the widgets and replace `self.metadata`)

Helpers (from `comicapi.utils`, see utils spec 02):
* `xlate(x)`: None or whitespace-only string -> None; otherwise `str(x).strip()`.
* `xlate_float(x)`: strip strings; None/"" -> None; ints/floats returned as float; otherwise keep only the characters `1234567890.` (all others deleted!) then `float()`; "" or parse error -> None.
* `xlate_int(x)`: `int(xlate_float(x))` (truncation toward zero) or None.
* `split(s, c)`: `xlate(s)`; if truthy -> `[x.strip() for x in s.strip().split(c) if x.strip()]` else `[]`.

Mapping:

| md field | value |
|---|---|
| `is_empty` | False |
| `original_hash` | `FileHash(xlate(cbHashName.text), xlate(leOriginalHash.text))` only if BOTH non-empty, else None |
| `alternate_number` | `xlate(IssueString(leAltIssueNum.text).as_string())` |
| `issue` | `xlate(IssueString(leIssueNum.text).as_string())` (normalisation, see issuestring spec 02) |
| `issue_count, volume, volume_count, month, year, day, alternate_count` | `xlate_int(text)` |
| `series, title, publisher, imprint, scan_info, alternate_series, gtin` | `xlate(text)` |
| `genres` | `set(split(leGenre, ","))` |
| `description`, `notes` | `xlate(toPlainText())` |
| `maturity_rating` | `xlate(cbMaturityRating.currentText())` |
| `critical_rating` | `xlate_float(dsbCriticalRating.cleanText())`; **0.0 -> None** (rating 0 cannot be stored) |
| `story_arcs`, `series_groups` | `split(text, ",")` (lists, order kept) |
| `web_links` | `[utils.parse_url(item.text) for each list item]` (raises `LocationParseError` on an invalid URL -> unhandled, bug GM-07) |
| `characters, teams, locations` | `set(split(toPlainText(), "\n"))` |
| `format` | `xlate(cbFormat.currentText())` |
| `country` | `xlate(cbCountry.currentText())` (the **name**, not the code) |
| `language` | `xlate(cbLanguage.itemData(currentIndex))` (the ISO code) |
| `manga` | `xlate(cbManga.itemData(currentIndex))` |
| `tags` | `set(split(teTags.toPlainText(), ","))` |
| `black_and_white` | `cbBW.isChecked()` (always a bool, never None) |
| `credits` | for each table row (in current *visual* order): role = col1 text; lang = col2 UserRole data or col2 text; person = col3 text; primary = col0 text != ""; `md.add_credit(person, role, primary, lang)` |
| `pages` | `page_list_editor.get_page_list()` |
| preserved from previous `self.metadata` | `data_origin, issue_id, series_id, price, identifier, rights` |

Fields NOT preserved (silently dropped on every form round-trip; bug GM-04): `series_aliases`, `title_aliases`, `is_version_of`,
`last_mark`, `page_count`, `_cover_image`, `_alternate_images`, and `country`/`language`/`manga` values not present in the combos.
Note: a value displayed in a *disabled* widget (unsupported by the write tags) is still copied into the metadata; it is the tag writer that ignores it.

Port design: keep a strongly typed `EditFormModel` (one property per field, strings for text inputs) bound to the Blazor form;
`FromMetadata(md)` / `ToMetadata(previousMd)` implement the tables above; **carry over every field without a widget from `previousMd`**.
Use ordered, de-duplicated collections for genres/characters/teams/locations/tags (insertion order; dedupe with ordinal comparison) instead of hash sets so
output is deterministic (Python `set` iteration order of strings changes between runs because of hash randomisation).

### 1.7 Dirty flag

* `set_dirty_flag()`: if not dirty -> dirty = True, `fileSelectionList.set_modified_flag(True)` (marks current row), update title.
* `clear_dirty_flag()`: if dirty -> False, `set_modified_flag(False)`, update title.
* Signals that set it (connected recursively on every child of `tabWidget` except the page list editor itself):
  QLineEdit `textEdited` (user typing only), QTextEdit `textChanged` (also fires on programmatic `setText`), QComboBox `currentIndexChanged`
  (also programmatic), QCheckBox `stateChanged` (also programmatic), QListWidget `itemChanged`. Plus page list editor `modified`,
  credit add/edit/remove, recalc archive info.
* Because programmatic updates fire some of these, every *load* path calls `clear_dirty_flag()` after `metadata_to_form()`
  (`update_ui_for_archive`). Operations that change the form *programmatically* (parse filename, CBL transform, auto imprint,
  apply online search result) end up dirty only as a side effect of a QTextEdit/combo signal firing (in practice always, since `teCharacters` etc. are always re-set).
* Port: compute dirty explicitly: `Dirty = !formModel.ValueEquals(snapshotTakenAtLoadOrSave)`, or set dirty explicitly in every
  operation that changes the form (parse filename, CBL transform, auto-imprint, search result, recalc info, page edits, credit edits, web-link edits).
* Window title: no archive -> `"ComicTagger"`; else `"ComicTagger - {path}{' [modified]' if dirty}{' [read only]' if not writable}"`. Port: show the same in the page header and `<PageTitle>`.

#### `dirty_flag_verification(title, desc) -> bool`
If not dirty -> True. Else modal question with buttons **Save | Cancel | Discard**, default Cancel:
Discard -> True; Save -> `prompt_write_tags()` then True; anything else (Cancel, Esc) -> False.
Port: `Task<bool> ConfirmDiscardAsync(title, desc)`; on Save it must **await** the full save (including the optional "Save Tags" confirmation)
and return True only if the save succeeded (bug GM-01).

Callers and their (title, desc) (two spaces after "now," / "lost." are verbatim):

| caller | title | desc |
|---|---|---|
| file list (selection change / remove / clear / ...) | see section 3 | |
| export to zip | "Export as Zip Archive" | "If you export archives as Zip now, unsaved data in the form may be lost.  Are you sure?" |
| select read tags | "Change Read Tags" | "If you change read tag(s) now, data in the form will be lost.  Are you sure?" |
| remove tags | "Remove Tags" | "If you remove tags now, unsaved data in the form will be lost.  Are you sure?" |
| copy tags | "Copy Tags" | "If you copy tags now, unsaved data in the form may be lost.  Are you sure?" |
| auto tag | "Auto-Tag" | "If you auto-tag now, unsaved data in the form will be lost.  Are you sure?" |
| rename | "File Rename" | "If you rename files now, unsaved data in the form will be lost.  Are you sure?" |
| window close | "Exit ComicTagger" | "If you quit now, data in the form will be lost.  Are you sure?" |

Port: on browser tab close / navigation away use a `beforeunload` handler (generic browser prompt) when dirty.

### 1.8 Loading an archive

`load_archive(ca)` (connected to the file list's `selectionChanged`, i.e. the current row changed):
1. `comic_archive = None`; `clear_form()`; `metadata = GenericMetadata()`.
2. If `ca.path` no longer exists: `fileSelectionList.dirty_flag = False`; `fileSelectionList.remove_deleted()`; return.
3. `internal__last_opened_folder = abspath(dirname(ca.path))`.
4. `comic_archive = ca`; `metadata, _, error = read_selected_tags(tags_read, ca)` — `comictaggerlib/md.py`: start with an empty md; for each tag id in list order `m = ca.read_tags(id)`; if not `m.is_empty` -> `md.overlay(m, mode=Metadata_Options__tag_merge, merge_lists=Metadata_Options__tag_merge_lists)`; stops at the first exception and returns `(md_so_far, tags_used, exception)`.
5. On error: log, critical dialog title "Failed to load tags", text `f"Failed to load tags from {error}, see log for details"` (sic: prints the exception, not the path), details = formatted traceback.
6. `update_ui_for_archive()`.

`update_ui_for_archive(parse_filename=True)`:
1. If archive loaded: if `metadata.is_empty and parse_filename` -> `use_filename()` (auto-fill from filename when the file has no tags);
   `metadata.apply_default_page_list(ca.get_page_name_list())` (creates PageMetadata entries for missing pages; metadata spec).
2. `update_cover_image()`: `cover_idx = metadata.get_cover_page_index_list()[0]`; if archive -> `archiveCoverWidget.set_archive(ca, cover_idx)`.
3. If the page browser is open and archive loaded -> give it the archive and metadata.
4. `metadata_to_form()`; `clear_dirty_flag()`; `update_info_box()`; `update_menus()`; `update_app_title()`.

So a file without tags is shown with filename-parsed values, but NOT dirty: the user has to edit something (or explicitly save) to write them.

`reset_app()` (also on `listCleared`): clear cover widget, `comic_archive=None`, dirty False, `clear_form()`, page list editor `reset_page()`,
page browser `reset()`, update title/menus/info box.

`clear_form()` (menu "Clear Form"): `metadata = GenericMetadata()`; recursively clear every widget under `tabWidget`
(line/text edits -> "", combos -> index 0, checkboxes -> unchecked, tables -> 0 rows, list widgets -> clear); `clear_dirty_flag()`;
`update_ui_for_archive(parse_filename=False)` (re-applies the default page list and re-fills the form from the empty md, i.e. pages are reset to defaults).
NOTE: "Clear Form" clears the dirty flag although the form now differs from the file (bug GM-12).

### 1.9 Info box (`update_info_box`)
No archive -> all labels "". Else:
* `lblFilename` = `FileNameParser().fix_spaces(splitext(basename(path))[0], False)` (underscores -> spaces etc.; filename parser spec).
* `lblArchiveType` = `ca.archiver.name() + " archive"` (archiver names from archives spec 03, e.g. "ZIP archive").
* `lblPageCount` = `f" ({ca.get_number_of_pages()} pages)"` (leading space, parentheses).
* `lblTagList` = for each `tag_id in ca.get_supported_tags()` with `ca.has_tags(tag_id)`: `"• " + tags[tag_id].name() + "\n"` (U+2022 bullet).

### 1.10 Read / write tag selection

* Read combo items are **ordered and checkable**; the visual order is the *reverse* of `Runtime_Options__tags_read` (the last element of
  the list has the highest overlay priority and is shown first).
* `adjust_tags_combo()`: for `i, tag_id in enumerate(reversed(tags_read))` (skip disabled tags): check its item and move it to row `i`;
  uncheck all enabled tags not in `tags_read`; check write combo items for `tags_write`, uncheck the others; `update_tag_tweaks()`.
* `select_read_tags(tag_ids)` (on dropdown close; `tag_ids` = checked ids in visual order): `dirty_flag_verification("Change Read Tags", ...)`;
  if OK -> `tags_read = list(reversed(tag_ids))`, `update_menus()`, reload current archive; else re-run `adjust_tags_combo()` (with the signal
  temporarily disconnected) to restore the previous state.
* `select_write_tags()` (on each item check): `tags_write = cbSelectedWriteTags.currentData()` (list of checked ids), `update_tag_tweaks()`, `update_menus()`.
* `update_tag_tweaks()`: enabled set = union of `supported_attributes` of every *enabled* tag in `tags_write`; for every `md_attributes`
  entry with a widget (not None, not int): `enable_widget(widget, field in enabled)`; `update_credit_colors()`;
  `page_list_editor.select_write_tags(tags_write)`; `toggle_enable_embedding_hashes()`.
* `update_credit_colors()`: enabled = union of supported attrs of `tags_write`; for each credit row: `supports_role = any(tag.supports_credit_role(role_text))`
  (`cr`: `role.casefold() in parseable credits` — writer/penciller/inker/colorist/letterer/cover/editor/translator synonyms, metadata spec);
  for each `credits.*` column: enabled if attr in enabled set; the role cell additionally requires `supports_role`. `enable_widget(cell, enabled)`
  only colours the cell (9.2) — the text is still shown; the colour tells the user that the value will not be written.
* Port: two multi-select controls. Read tags: ordered list with up/down buttons (or drag handles) and checkboxes. Write tags: checkbox list.
  Changing write tags immediately re-evaluates field enablement. "Disabled" fields are rendered read-only/greyed with a tooltip
  "Not supported by the selected write tag style(s)" rather than hidden.
* With zero write tags selected every field is disabled (original); port additionally shows a hint "Select at least one write tag style".

#### `toggle_enable_embedding_hashes()` (menu Tags > "Enable Embedding Hashes", checkable)
`Runtime_Options__enable_embedding_hashes = action.isChecked()`; enable `cbHashName`+`leOriginalHash` only if the option is on AND
`"original_hash"` is supported by an enabled write tag; if `leOriginalHash` is blank -> `cbHashName.setCurrentText(internal__embedded_hash_type)`;
`Runtime_Options__preferred_hash = internal__embedded_hash_type if enabled else ""`.

### 1.11 Credits editing (main window side)

* Table columns (index: header): 0 "Primary" (shows "Yes" or ""), 1 "Role", 2 "Language", 3 "Name" (headers per .ui, 1.21).
* **Add** (`btnAddCredit`): open `CreditEditorWindow(parent, tags_write, row=rowCount, Credit())` (dialog title defaults to "New Credit"); on `creditChanged(credit)` -> `_credit_added`.
* **Edit** (`btnEditCredit` or double-click on a cell): requires a current row; lang = col2 UserRole or `utils.get_language_iso(col2 text)`; build
  `Credit(person, role, primary=col0 != "", language=str(lang))`; open editor titled "Edit Credit"; on change -> `_credit_changed(credit, row)`.
* **Remove** (`btnRemoveCredit`): remove current row if any; always sets dirty (even if nothing removed).
* Duplicate detection `get_dupe_credit(row, role, name)`: first other row whose role text == role AND person text == name (exact, case-sensitive).
* `_credit_added(credit)`: no dupe -> append row, colours, dirty. Dupe -> message box text "Duplicate Credit!", informative text
  "This will create a duplicate credit entry. Would you like to merge the entries, or create a duplicate?" with buttons **Merge** (AcceptRole) and
  **Duplicate** (ActionRole); Merge -> `_update_credit(credit, dupe_index)` (overwrite existing row's role/person/language/primary); Duplicate -> append; Esc/close -> nothing.
* `_credit_changed(credit, row)`: no dupe -> `_update_credit(credit, row)`. Dupe -> same box; Merge -> remove `row` then update `dupe_index` (**index bug GM-05**); Duplicate -> update row in place; Esc -> nothing.
* `_update_credit(credit, row)`: set role, person, display language (`get_language_from_iso(lang) or lang`) + UserRole raw lang; `update_credit_primary_flag(row, primary)`; colours; dirty.
* `update_credit_primary_flag(row, primary)`: if not primary -> col0 = "" and return. Else: clear col0 of every row whose col0 != "" and whose role equals this row's role case-insensitively (`casefold`), then set this row's col0 = "Yes". I.e. **at most one primary per role**.
* Port: credits are a `List<CreditRow>` in the form model; operations work on object references, not indices; the table may be sorted by clicking headers (view-only sort, the underlying list order is what gets saved — original saves the *visual* order).

### 1.12 Web links list
* `leWebLink` is a list widget; items editable, drag-enabled (re-orderable), selectable.
* `add_weblink_item(url="")`: append item with text `url` (if a non-str is passed, e.g. the `checked` bool from the action signal, use ""); select it; if empty -> start inline editing.
* `remove_weblink_item()`: remove the current row (no-op if none).
* `open_web_link()`: row = current row, or 0 if none and list non-empty (nothing if empty); `parse_url(text)` ok -> open in a new browser tab; `LocationParseError` -> warning "Web Link" / "Web Link is invalid.".
* Actions `actionAddWebLink` / `actionRemoveWebLink` are attached to the list widget (context menu) and to the + / - buttons (see .ui, 1.21).
* Port: open links with `target="_blank" rel="noopener noreferrer"`; **only allow `http`/`https` schemes** (links come from untrusted files; a `javascript:` URL must never be rendered as a clickable href). Validate each link on blur and show an inline error instead of failing at save time.

### 1.13 Menus, toolbar, actions, shortcuts (from `taggerwindow.ui` + `config_menus`)

Menu bar order: **File**, **Metadata** (objectName `menuTags`), **Window**, **Help**.

File menu (in order): Open, Open Folder, Open Folder as a Comic, Save tag(s), Auto-Tag, Copy Tags, submenu *Remove Tags*
(first entry "Remove Current 'Write' tag(s)", then one "Remove Raw {name} Tags" per tag), submenu *View Raw Tags* (one per tag),
Export as Zip Archive, Rename, Settings..., Exit.

Metadata menu: Clear Form, Parse Filename, Parse Filename and split words, Search Online, Auto-Identify, Auto Imprint, Literal Search,
— separator —, Apply CBL Transform, Re-Calculate Archive Information, Enable Embedding Hashes (checkable).

Window menu: Show Page Browser, Show Log Window.

Help menu: Online Docs..., Report Bug..., ComicTagger Discussions..., — separator —, About ComicTagger.

Toolbar (text beside icon, not movable): Open, Open Folder, Save tag(s), Search Online, Literal Search, Auto-Tag, Auto-Identify, Auto Imprint, Clear Form, Page Browser.

File-list context menu (section 3) additionally gets: Auto-Identify, Auto-Tag, Copy Tags, Rename, Remove Current 'Write' tag(s), Export as Zip Archive.

| action objectName | text | desktop shortcut | status tip / tool tip | handler | enabled when |
|---|---|---|---|---|---|
| actionLoad | Open | Ctrl+O | "Load comic archive" | `select_file()` | always |
| actionLoadFolder | Open Folder | Ctrl+Shift+O | "Load folder containing comic archives" | `select_folder()` (recursive) | always |
| actionOpenFolderAsComic | Open Folder as a Comic | Ctrl+Alt+Shift+O | tip "Load images from a folder as a single comic archive" | `select_folder_archive()` | always |
| actionWrite_Tags | Save tag(s) | Ctrl+S | "Write tag(s) to file" | `prompt_write_tags()`; if archive read-only: toast + tooltip/status "Archive is not writeable" | always (handler swapped by `update_menus`) |
| actionAutoTag | Auto-Tag | Ctrl+T | tip "Auto-Tag multiple archives"; status "Search online for metadata, auto-identify best match, and save to archive" | `auto_tag()` | archive loaded |
| actionCopyTags | Copy Tags | Ctrl+C | "Copy the selected 'read' tags to the selected 'write' tags" | `prompt_copy_tags()` | archive loaded |
| actionRemoveAuto | Remove Current 'Write' tag(s) | Ctrl+D | "Remove currently selected write tag(s) from the archive" | `prompt_remove_tags(tags_write)` | archive loaded |
| (generated) | Remove Raw {name} Tags | – | "Remove {name} tags from comic archive" | `prompt_remove_tags([id])` | archive loaded and current archive has that tag |
| (generated) | View Raw {name} Tags | – | "View raw {name} tag block from file" | `view_raw_tags(id)` | archive loaded and has that tag |
| actionRepackage | Export as Zip Archive | Ctrl+E | – | `repackage_archive()` | archive loaded |
| actionRename | Rename | Ctrl+R | – | `rename_archive()` | archive loaded |
| actionSettings | Settings... | Ctrl+Shift+S | – | `show_settings()` | always |
| actionExit | Exit | Ctrl+Q | – | `close()` | always |
| actionClearEntryForm | Clear Form | Ctrl+Shift+C | "Clear all the data on the screen" | `clear_form()` | always |
| actionParse_Filename | Parse Filename | Ctrl+F | "Parse metadata from filename" | `use_filename()` | archive loaded |
| actionParse_Filename_split_words | Parse Filename and split words | Ctrl+Shift+F | tip "Attempt to split words before parsing the filename (eg 'MonsterFunHalloweenSpooktacularSpecial.cbz' becomes 'Monster Fun Halloween Spook t acul ar Special.cbz')" | `use_filename_split()` | archive loaded |
| actionSearchOnline | Search Online | Alt+S | "Search Online" | `query_online()` | always (validates inputs itself) |
| actionAutoIdentify | Auto-Identify | Ctrl+I | "Search online for metadata and auto-identify best match for single archive" | `auto_identify_search()` | archive loaded |
| actionAutoImprint | Auto Imprint | Ctrl+Shift+I | "Normalize the publisher and map imprints to their parent publisher (e.g. Vertigo is an imprint of DC Comics)" | `auto_imprint()` | always |
| actionLiteralSearch | Literal Search | Ctrl+Shift+L | "perform a literal search on the series and return the first 50 results" | `literal_search()` | always |
| actionApplyCBLTransform | Apply CBL Transform | Ctrl+Shift+T | "Modify metadata specifically for the CBL tags" | `apply_cbl_transform()` | archive loaded |
| actionReCalcArchiveInfo | Re-Calculate Archive Information | Ctrl+Shift+R | tip "Only includes page size info and original hash, original hash wil be overwritten" | `recalc_archive_info()` | archive loaded |
| actionEnableEmbeddingHashes | Enable Embedding Hashes (checkable, initial = `Runtime_Options__enable_embedding_hashes`) | – | – | `toggle_enable_embedding_hashes()` | always |
| actionPageBrowser | Show Page Browser (icon text "Page Browser") | Ctrl+P | tip "Show the Page Browser"; status "Show the Page Browser to inspect the comic" | `show_page_browser()` | always |
| actionLogWindow | Show Log Window | – | – | `log_window.show()` | always |
| actionWiki | Online Docs... | F1 | – | open `https://github.com/comictagger/comictagger/wiki` | always |
| actionReportBug | Report Bug... | – | – | open `https://github.com/comictagger/comictagger/issues` | always |
| actionComicTaggerForum | ComicTagger Discussions... | – | – | open `https://github.com/comictagger/comictagger/discussions` | always |
| actionAbout | About ComicTagger | – | – | `about_app()` | always |
| actionAddWebLink | Add Item | – | – | `add_weblink_item()` (also `btnAddWebLink`) | with web_links widget |
| actionRemoveWebLink | Remove Web Link | – | "Remove Web Link" | `remove_weblink_item()` (also `btnRemoveWebLink` "Delete Item") | with web_links widget |

`update_menus()` (called after load, write, select tags, remove, copy): `enabled = archive loaded`; sets the "archive loaded" actions above and
the two submenus; per tag: view/remove action enabled = `tag.enabled and ca.has_tags(id)`; Save action handler: writable -> `prompt_write_tags`
(tooltip/status ""), else a toast "Unable to write Tags" / `"Archive is not writeable\n{path}"` 5000 ms (tooltip/status "Archive is not writeable").
NOTE: when no archive is loaded the per-tag actions keep their previous enabled state (only the parent submenu is disabled).

Web port keyboard shortcuts: browsers reserve Ctrl+T/N/W/Q/Tab and some of the others (Ctrl+P print, Ctrl+F find, Ctrl+R reload,
Ctrl+D bookmark, Ctrl+Shift+C/I devtools, Ctrl+C copy). Port mapping (handled by a JS `keydown` listener that calls `preventDefault()`
only for the keys below and only when focus is not inside a text input, except Ctrl+S which is always captured):

| function | port shortcut |
|---|---|
| Save tag(s) | Ctrl+S (always) |
| Open file/folder browser | Alt+O |
| Auto-Tag | Alt+T |
| Auto-Identify | Alt+I |
| Search Online | Alt+S |
| Literal Search | Alt+L |
| Parse Filename | Alt+F (split words: Alt+Shift+F) |
| Auto Imprint | Alt+Shift+I |
| Apply CBL Transform | Alt+Shift+T |
| Clear Form | Alt+Shift+C |
| Copy Tags | Alt+C |
| Remove write tags | Alt+D |
| Rename | Alt+R |
| Export as Zip | Alt+E |
| Re-Calculate Archive Info | Alt+Shift+R |
| Page Browser | Alt+P |
| Settings | Alt+Shift+S |
| Help | F1 |
Show the shortcuts in menu items and a "Keyboard shortcuts" help dialog.

### 1.14 Saving (writing) tags for the current archive

`prompt_write_tags()`:
1. `metadata is None or comic_archive is None` -> information "Whoops!" / "No data to write!"; return.
2. Archive not writable -> toast "Unable to write Tags" / `f"Archive is not writeable\n{path}"` (5000 ms); return.
3. If `General__prompt_on_save` is False -> `write_tags()` immediately.
4. Else question dialog title "Save Tags", text `f"Are you sure you wish to save {', '.join(tag names of tags_write)} tags to this archive?"`,
   icon Question — CORRECTION (see 2.2): it is `OptionalMessageDialog.msg`, i.e. a single OK button (Esc/close = cancel) and checkbox "Don't show this message again"; OK -> `write_tags()`;
   on close `prompt_on_save = not checkbox` (**bug GM-02: remembering a "No" disables the prompt and later saves happen without asking**).

`write_tags()`:
1. Wait cursor; `form_to_metadata()`.
2. For each `tag_id` in `tags_write` (list order): `ok = ca.write_tags(metadata, tag_id)`; on the first failure remember `failed_tag = tags[tag_id].name()` and stop (tags before it ARE written; no rollback).
3. `ca.load_cache(set(tags))` (refresh "has tags" cache for all tag types).
4. Failure -> warning "Save failed" / `f"The tag save operation seemed to fail for: {failed_tag}"`.
   Success -> `clear_dirty_flag()`, `update_info_box()`, `update_menus()`, then re-read: `metadata, _, error = read_selected_tags(tags_read, ca)`;
   on error -> warning "Read Failed!" / `f"One or more of the selected read tags failed to load for {path}, check log for details"`.
5. Always: `fileSelectionList.update_current_row()` (refresh the row's tag columns), `update_ui_for_archive()` (re-displays; note
   parse_filename=True: if the read tags are not among the written ones and the file has none, the form is re-filled from the filename).

Port: `SaveAsync()` runs the write on a background thread (archive rewrite can take seconds), disables the form + shows a progress
spinner, then re-reads and refreshes. Errors from the archive layer (exceptions, not just `false`) must be caught and reported with
the same "Save failed" dialog (plus details). If `tags_write` is empty -> show "No write tags selected" instead of a silent no-op.
Before writing, validate the form (web links parse, numeric fields) and show inline errors instead of throwing.

### 1.15 Multi-file operations

#### Remove tags (`prompt_remove_tags(tag_ids)` -> `remove_tags(tag_ids, md_count)`)
1. `ca_list = fileSelectionList.get_selected_archive_list()`.
2. Count: `md_count` = number of (archive, tag) pairs where `ca.has_tags(tag_id)`; `file_md_count[tag_id]` = archives having that tag.
3. `md_count == 0` -> information "Remove Tags" / `f"No archives with {', '.join(names)} tags selected!"`; return.
4. `dirty_flag_verification("Remove Tags", ...)`; cancel -> return.
5. Question (no checkbox) "Remove Tags" / `f"Are you sure you wish to remove {', '.join(f'{name} tags from {count} files' for each tag)} removing a total of {md_count} tag(s)?"`; Yes -> `remove_tags`.
6. `remove_tags`: progress dialog title "Removing Tags", Cancel button, range 0..md_count, min duration 300 ms. For `prog_idx, ca in enumerate(ca_list, 1)`:
   every 10th archive process events; if cancelled -> stop; progress value = prog_idx, label = path;
   for each tag id: if `ca.has_tags(id) and ca.is_writable()`: `ca.remove_tags(id)` -> success_count += 1, else failed_list.append(path) and `break` (stop removing further tags from this archive "to prevent any greater damage");
   then `ca.reset_cache(); ca.load_cache(enabled_tags)`.
7. Hide progress, `_reload_page()` (re-load current archive), `update_info_box()`, `update_menus()`.
8. Summary window (LogWindow) title "Tag Remove Summary", text `f"Successfully removed {success_count} tags in archive(s)."` + if failures
   `f"\n\nThe remove operation failed in the following {len(failed_list)} archive(s):\n"` + `f"\t{path}\n"` per failure.
   Read-only archives are skipped silently (bug GM-17).

#### Copy tags (`prompt_copy_tags()` -> `copy_tags(src, dest, src_count)`)
1. `src = tags_read`, `dest = tags_write` (**the same list objects as the config — see bug GM-06**).
2. If `len(src) == 1 and src[0] in dest` -> remove it from dest.
3. dest empty -> information "Copy Tags" / "Can't copy tag tag onto itself.  Read tag and modify tag must be different."; return.
4. `src_count` = number of (archive, src tag) pairs present (named "archives" in the UI, actually pairs — GM-18).
   0 -> information "Copy Tags" / `f"No archives with {', '.join(src names)} tags selected!"`.
5. `dirty_flag_verification("Copy Tags", ...)`.
6. Question (no checkbox, icon Question) "Copy Tags": `"Are you sure you wish to copy the combined (with overlay order) tags of {src names} to {dest names} tags in {src_count} archive(s)?"`.
7. `copy_tags`: progress "Copying Tags", range 0..src_count, min duration 1000 ms. For each selected archive:
   * `md, _, error = read_selected_tags(src, ca)`; error -> failed_list += path, continue; `md.is_empty` -> continue (skip silently).
   * for each dest tag: (if the archive already has that dest tag: check cancel -> break; update progress/label) — cancel is only checked here;
     if `tag_id == "cbi"` and `Metadata_Options__apply_transform_on_bulk_operation` -> `md = CBLTransformer(md, config).apply()` (dead code: no `cbi` tag in this version);
     `ca.write_tags(md, tag_id)` -> success_count += 1 once per archive; failure -> failed_list += path.
   * `ca.reset_cache(); ca.load_cache({*tags_read, *tags_write})`.
8. Hide, `_reload_page()`, info box, menus. Summary LogWindow "Tag Copy Summary": `f"Successfully copied tags in {success_count} archive(s)."` + failures block `f"\n\nThe copy operation failed in the following {len(failed_list)} archive(s):\n"` + `f"\t{path}\n"`.

#### Export as Zip (`repackage_archive()` -> `ExportWindow` -> `_repackage_archive(ExportConfig)`)
1. `to_zip` = selected archives where `not ca.is_zip()` (archiver name != "ZIP").
2. None -> information "Export as Zip Archive" / "Only ZIP archives are selected!".
3. `dirty_flag_verification("Export as Zip Archive", ...)`.
4. Show the export dialog (section 8) with `count = len(to_zip)`; OK emits `ExportConfig(conflict, add_to_list, delete_original)`.
5. `_repackage_archive`: recompute `to_zip` and `largest_page_size` (max page count over ALL selected archives); show a progress dialog
   "Exporting as ZIP" (Cancel, range 0..len(to_zip), min 300 ms) only if `len(to_zip) > 3 or largest_page_size > 24`.
   For each archive (1-based idx): cancel -> stop; if `idx % 10 == 0 or len(ca_list) < 50` update value/label.
   * `export_name = ca.path.with_suffix(".cbz")`.
   * conflict DONT_CREATE -> **always skipped**, regardless of whether `export_name` exists (bug GM-08); CREATE_UNIQUE -> `utils.unique_file(export_name)` (appends " (1)", " (2)", ... to the stem until the path does not exist); OVERWRITE (not selectable in the UI) -> keep name.
   * `ca.export_as_zip(export_name)`: success -> success_count++, if add_to_list remember the new path, if delete_original -> remove the archive from the list later and `ca.path.unlink(missing_ok=True)` immediately; failure -> failed_list += path and delete `export_name` if it exists.
6. Remove deleted originals from the list; summary LogWindow "Archive Export to Zip Summary":
   `f"Successfully created {success_count} Zip archive(s)."` + if skipped `f"\n\nThe following {n} archive(s) were skipped due to file name conflicts:\n"` + `f"\t{path}\n"`... + if failed `f"\n\nThe following {n} archive(s) failed to export due to read/write errors:\n"` + lines; then add the new zip paths to the list.

Port (fixes): DONT_CREATE skips only when `export_name` exists; write to a temp file in the target folder (`.<name>.cbz.tmp`) and
`File.Move(tmp, target, overwrite)` only after success; never unlink the target when it existed before the export; refuse when
`export_name == ca.path` (a non-zip archive named `.cbz`) unless CREATE_UNIQUE; compute the zip name with string logic that only replaces
a *known archive* extension (`.cbr .rar .cb7 .7z .cbt .tar`) and appends `.cbz` for folder archives (do not use `with_suffix` on folder
names containing dots — GM-10); deleting originals requires all handles closed and must handle folders explicitly (`Directory.Delete(recursive)` only after an extra confirmation) and must not throw out of the loop. Deleting must be restricted to the configured path roots.

#### Auto-Tag (`auto_tag()` -> `AutoTagStartWindow` -> `_start_auto_tag` -> `AutoTagThread` -> `auto_tag_finished`)
1. No selection -> information "Auto-Tag" / "No archives selected!".
2. `dirty_flag_verification("Auto-Tag", ...)`.
3. Start dialog with message `f"You have selected {len(ca_list)} archive(s) to automatically identify and write {tag_names} tags to.\n\nPlease choose config below, and select OK to Auto-Tag."` (tag_names = ", ".join of write tag names). The dialog itself is specified in the dialogs spec (09).
4. On start: persist `Auto_Tag__save_on_low_confidence`, `Auto_Tag__use_year_when_identifying`, `Auto_Tag__assume_issue_one`,
   `Auto_Tag__ignore_leading_numbers_in_filename`, `internal__remove_archive_after_successful_match` from the dialog; progress window
   (title "Auto-Tagging", bar max = number of archives); `temp_config = auto_tag.new_settings(config)`; start the worker with the search string,
   archives, temp config and current talker; log lines appended to the progress window: first
   `"=========================================================================="` then `f"Auto-Tagging Started for {n} items"`.
   Cancel button -> worker `cancel`.
5. Finished(`match_results`, `archives_to_remove`): close progress, remove archives from the list (when "remove after success"), `_reload_page()`;
   summary HTML:
   `f"<p>{talker.attribution}</p>"` + `f"Successfully added {tag_names} tags to {len(good_matches)} archive(s)<br/>"` + optional lines
   `"Archives with multiple matches: {n}<br/>"`, `"Archives with one or more low-confidence matches: {n}<br/>"`, `"Archives with no matches: {n}<br/>"`,
   `"Archives that failed due to data fetch errors: {n}<br/>"`, `"Archives that failed due to file writing errors: {n}<br/>"`; appended to the log.
   If there are no multiple/low-confidence matches -> message (no checkbox, icon Information) title "Auto-Tag Summary".
   Else append `"\n\nDo you want to manually select the ones with multiple matches and/or low-confidence matches now?"` and ask (Yes/No);
   Yes -> `open_auto_tag_match_window`: `multiple_matches.extend(low_confidence_matches)`; map selected archives by path; open
   `AutoTagMatchWindow` with `(match, archive)` pairs (KeyError if an archive was deselected/removed meanwhile — GM-19); on finish `_reload_page()`; `matched_files` -> remove those archives from the list.
Port: auto-tag runs as a background job (hosted service) with progress pushed over SignalR; the browser can be closed and reopened; the job
must hold a per-file lock so that a concurrent edit/save of the same file in another session is refused.

#### Rename (`rename_archive()`)
No selection -> information "Rename" / "No archives selected!". `dirty_flag_verification("File Rename", ...)`; open `RenameWindow(self, ca_list, tags_read, config, talkers)` (dialogs spec 09); on finish `_reload_page()` and take over `rename_window.config`.

#### `_reload_page()`
`fileSelectionList.update_selected_rows()` (refresh columns for every selected row); `ca = get_current_archive()`; if not None -> `load_archive(ca)`.

### 1.16 Single-archive metadata operations

* **Parse Filename** (`use_filename` / `use_filename_split`): only with an archive: `form_to_metadata()`;
  `new = ca.metadata_from_filename(Filename_Parsing__filename_parser, remove_c2c, remove_fcbd, remove_publisher, split_words, allow_issue_start_with_letter, protofolius_issue_number_scheme)`;
  `metadata.overlay(new, mode=OVERLAY, merge_lists=False)` (non-empty parsed values overwrite form values); `metadata_to_form()`.
* **Apply CBL Transform**: `form_to_metadata()`; `metadata = CBLTransformer(metadata, config).apply()` (cbltransformer spec); `metadata_to_form()`.
* **Auto Imprint**: `form_to_metadata()`; `metadata.fix_publisher()` (publisher/imprint normalisation, utils spec 02); `metadata_to_form()`.
* **Re-Calculate Archive Information**: wait cursor; for every page: `byte_size = height = width = None`; if archive and `Runtime_Options__preferred_hash` non-empty:
  `metadata.original_hash = None`; `ca.apply_archive_info_to_metadata(metadata, calc_page_sizes=True, hash_archive=cbHashName.currentText())`; update hash widgets;
  `page_list_editor.set_data(ca, metadata.pages)`. Always `set_dirty_flag()`.
  BUG GM-11: when embedding hashes is disabled the page sizes are wiped and never recalculated. Port: always recalc page sizes; only (re)compute the hash when enabled.
  Note `apply_archive_info_to_metadata` also sets `md.page_count`, which `form_to_metadata` then drops (GM-04).
  Port: run in background with progress (decoding every page image is slow).
* **Search Online / Literal Search / Auto-Identify** (`query_online(autoselect, literal)`):
  1. Auto-Identify without archive -> warning "Automatic Identify Search" / "You need to load a comic first!".
  2. `issue_number = leIssueNum.text().strip()`; autoselect and empty -> information "Automatic Identify Search" /
     `"Can't auto-identify without an issue number. The auto-tag function has the 'If no issue number, assume \"1\"' option if desired."`.
  3. `series_name = leSeries.text().strip()`; empty -> information "Online Search" / "Need to enter a series name to search.".
  4. `year = xlate_int(lePubYear)`, `issue_count = xlate_int(leIssueCount)`.
  5. Open `SeriesSelectionWindow(self, config, current_talker(), series_name, issue_number, comic_archive, year, issue_count, autoselect, literal)` titled `f"Search: '{series_name}' - Select Series"`; `perform_query()`. (dialogs spec 09)
  6. On `finished(result)` with a selection: start `QueryThread(talker, selector.issue_id, selector.series_id, selector.issue_number)` which calls
     `talker.fetch_comic_data(issue_id=..., series_id=..., issue_number=..., on_rate_limit=RLCallBack(cb, 60))`.
     `TalkerError` -> critical `f"{e.source} {e.code_name} Error"` / `str(e)` (created on the worker thread — GM-13).
  7. `apply_query_metadata(new_md)`: restore cursor; `form_to_metadata()`; empty result -> critical "Search" / `f"Could not find an issue {new_metadata} for that series"`;
     else `metadata = prepare_metadata(metadata, new_md, config)` (md.py: optional CBL transform on import, optional clear (`Auto_Tag__clear_tags`), overlay with `Metadata_Options__metadata_merge`/`metadata_merge_lists`, notes `"Tagged with ComicTagger {version}{' using info from ' + origin.name} on {now:%Y-%m-%d %H:%M:%S}.{' [Issue ID ' + id + ']'}"` combined into existing notes, optional auto imprint, cleaned description); `metadata_to_form()`.
  `current_talker()`: `talkers[Sources__source]`; missing -> logs error and **`raise SystemExit(2)`** (kills the app — GM-15; port: show error "Metadata source '{id}' is not available").
* **Rate limit** (`on_ratelimit(full_time, sleep_time)`): toast "Rate Limit Hit!" / `f"Rate limit reached: {full_time:.0f}s until next request. Waiting {sleep_time:.0f}s for ratelimit"` for `abs(int(sleep_time*1000)+200)` ms (system tray message if supported, else an in-window Toast with WARNING / WARNING_DARK preset, fade-out 50 ms). Port: Blazor toast component.
* **View Raw Tags**: if archive has the tag -> LogWindow titled `f"Raw {tag.name()} Tag View"` with `ca.read_raw_tags(id)` (e.g. the ComicInfo.xml text). Port: read-only `<pre>` with syntax highlighting; must HTML-encode.
* **Page Browser** (`show_page_browser`): if none open: create `PageBrowserWindow(self, metadata)` (shows itself non-modally, section 6), give it the archive, on `finished` -> forget it. Port: a modal/side panel or separate route `/browse/{fileId}`.
* **Settings** (`show_settings`): open `SettingsWindow(self, config, talkers)` (dialogs spec 09); on `finished` -> `adjust_source_combo()`; on `accepted` -> `config = settingswin.config`.
* **About**: message box title "About ComicTagger", rich text:
  `"<br><br><br>ComicTagger v{version}<br>&copy;2014-2022 ComicTagger Devs<br><br><a href='https://github.com/comictagger/comictagger'>https://github.com/comictagger/comictagger</a><br><br><a href='mailto:comictagger@gmail.com'>comictagger@gmail.com</a><br><br>License: <a href='http://www.apache.org/licenses/LICENSE-2.0'>Apache License 2.0</a>"`, icon `about.png`, OK button.
  Port: About dialog also credits the port and lists the third-party licences.
* **front_cover_changed** (page list editor signal): `metadata.pages = page_list_editor.get_page_list()`; `update_cover_image()`.
* **page_list_order_changed**: `metadata.pages = page_list_editor.get_page_list()`.

### 1.17 Opening files / folders, drag & drop

* `select_file(folder_mode=False, recursive=True)`: QFileDialog; files mode: filters `"Comic archive files (*.cbz *.zip *.cbr *.rar *.cb7 *.7z)"`, `"Any files (*)"`, multi-select existing files;
  folder mode: directory; start directory = `internal__last_opened_folder` if set. Recursive mode -> `fileSelectionList.add_path_list(files)`;
  non-recursive (Open Folder as a Comic) -> `row = fileSelectionList.add_path_item(folder)[0]` and select that row.
* Drag enter: collect `url.toLocalFile()` of every valid `file:` URL; accepted always (the `is not None` check is always true).
  Drop: with **Ctrl** held -> each dropped path is added as a single item (a folder becomes one "folder comic") and selected;
  otherwise `add_path_list(droppedFiles)` (folders scanned recursively).
* `open_file_event(url)` (macOS "Open With") -> `add_path_list([localFile])`.
* Single-instance IPC (`on_incoming_socket_connection`): a second app instance sends a JSON list of paths over a local socket; they are added to the list and the window is raised. Not needed in the web port.
Port: "Open" opens a server-side file browser dialog rooted at the configured roots (multi-select files and folders; "Add recursively" and
"Add folder as one comic" actions; remembers the last folder per user = `internal__last_opened_folder`). Browser drag & drop of local
files is NOT applicable (files live on the server); optionally offer an upload feature only if configured (out of scope). Paths received from
the client must always be re-validated server-side against the roots (canonicalise with `Path.GetFullPath`, resolve symlinks/junctions, compare with
`StringComparison.OrdinalIgnoreCase` on Windows and `Ordinal` on Linux, require a directory-separator boundary).

### 1.18 Close / persistence

`closeEvent`: `dirty_flag_verification("Exit ComicTagger", ...)`; if OK: store window size/position, splitter sizes (`internal__form_width`, `internal__list_width`), file list sorting
(`internal__sort_column`, `internal__sort_direction`), `internal__write_tags = tags_write`, `internal__read_tags = tags_read`, then `ctsettings.save_file(config, user_config_dir / "settings.json")`.
`sigint_handler` closes the window after 200 ms.
Port: persist UI state per user whenever it changes (sort, read/write tags, splitter width, last folder) — there is no "close".

### 1.19 Layout (port guidance)

Desktop layout: left column (fixed 230 px): form layout with "Metadata\nSource" combo, "Read Tags", "Write Tags"; info box (bold file name,
archive type + italic page count, tag list); cover image 230x380; then the tab widget; right pane: the file list. Splitter between form and list
(stylesheet handle 13px gradient). Web: three-column responsive layout (left: source/tag selectors + info + cover; middle: tabbed form; right: file list) collapsing to tabs on narrow screens.

Form tabs and fields (labels verbatim, in order):
* **Details** — left narrow column: "Issue" (`leIssueNum`), "Year", "Month", "Day", "# Issues", "Volume", "# Volumes", "Alt.Issue", "Alt. # Issues";
  right column: "Series", "Title", "Publisher", "Imprint", "Series Group", "Story Arc", "Genre", "Maturity Rating", "Manga", "Format", "Black & White" (checkbox), "Language", "Country", "Alt. Series", "GTIN".
* **Credits** — table (single row selection, columns "Primary", "Role", "Language", "Name"; last column stretches; no row header); buttons "Add Credit", "Remove Credit", "Edit Credit"; below the table: "Scan Info" (`leScanInfo`), "Hash Type" (`cbHashName`), "Original Hash" (`leOriginalHash`).
* **Notes** — "Comments" (`teComments`, plain text), "Notes" (`teNotes`), "Web" (list `leWebLink` + buttons [open icon] / "Add Item" / "Delete Item"), "Critical Rating" (`dsbCriticalRating`: 1 decimal, min 0.0, max 5.0, step 0.1).
* **Other** — "Characters:\n1 Per Line", "Teams:\n1 Per Line", "Locations:\n1 Per Line", "Other Tags:\n1 Per Line" (but tags are comma separated in code — GM-16).
* **Pages** — page list editor (section 5).
Read tags combo tooltip: "At least one read style must be selected" (not enforced — port must enforce >= 1 read tag).

### 1.20 Version check
`check_latest_version_online()` -> `VersionChecker().get_latest_version()` returns `(version, display_name)` (version checker spec).
`version_check_complete(new)`: if `new[0]` is neither the running version nor `Dialog_Flags__dont_notify_about_this_version` and
`packaging.version.parse(new[0]) > parse(current)`: message "New version available!" /
`f"New version ({new[1]}) available!<br>(You are currently running {version})<br><br>Visit <a href='https://github.com/comictagger/comictagger/releases/latest'>https://github.com/comictagger/comictagger/releases/latest</a> for more info.<br><br>"`
with a checkbox (intended text "Don't tell me about this version again", but OptionalMessageDialog overrides it to "Don't show this message again" — GM-20); checked -> `dont_notify_about_this_version = new[0]`.
Runs synchronously on the UI thread at startup (network latency blocks the window).
Port: check for updates of the *port* (not upstream ComicTagger), server-side, cached, admin-only notice; or drop.

### 1.21 Global exception handling (`gui.py`)
* `UncaughtHook` replaces `sys.excepthook`; for any exception except KeyboardInterrupt: log critical `"Uncaught exception: %s: %s"`, then (on the GUI thread)
  a modal message box titled "Unexpected Exception", Markdown text `f"Oops. An unexpected error occurred:\n{ExcType}: {value}"`, detailed text = traceback,
  buttons **Abort** (exits the application with code 1) and **Ignore** (logs "Exception ignored").
* `open_tagger_window`: sets up the QApplication (name/display name "ComicTagger", version), splash screen (not on Linux) from `tags.png`,
  an event filter that keeps the active modal dialog focused (Wayland workaround), the single-instance socket (`internal__install_id` as key; if another
  instance answers within 3 s, sends `json.dumps(Runtime_Options__files)` and exits 0), creates and shows the main window, `_post_show(files)`; any exception during
  startup -> critical box "Error" / `"Unhandled exception in app:\n" + traceback`.
* If startup produced an error tuple `(msg, fatal)` -> exception box before the window; fatal -> exit 1.
Port: Blazor `<ErrorBoundary>` around the main layout + `ILogger`; unexpected exceptions show a dialog "Unexpected error" with the message, collapsible details
(stack trace only for admins), buttons "Reload" (re-create the circuit) and "Dismiss". Background job exceptions are reported in the job's summary.
Desktop-only behaviour not ported: splash screen, single-instance socket, macOS FileOpen, Windows AppUserModelID / console hiding, Wayland focus hack, tray icon.

## 2. Main window: asynchronous flows, dialogs semantics, app state (remaining `taggerwindow.py` details)

Section 1 covers forms, menus, operations, drag & drop and persistence; this section records the cross-cutting mechanics of
`taggerwindow.py` that the operations rely on and that are easy to get wrong when porting.

### 2.1 Window-level signals and the online query thread
* `TaggerWindow` declares two signals: `ratelimit(float, float)` -> `on_ratelimit` (1.16) and `query_finished(GenericMetadata)` -> `apply_query_metadata`.
  Worker objects never touch widgets directly; they re-emit through these signals (Qt queues the call onto the GUI thread):
  `SeriesSelectionWindow.ratelimit -> on_ratelimit`, `AutoTagThread.ratelimit -> self.ratelimit`, `QueryThread.ratelimit -> self.ratelimit`, `QueryThread.finish -> self.query_finished`.
* `QueryThread(talker, issue_id, series_id, issue_number)` (module level, `QThread`): `run()` calls
  `talker.fetch_comic_data(issue_id=..., series_id=..., issue_number=..., on_rate_limit=RLCallBack(lambda x, y: self.ratelimit.emit(x, y), 60))`.
  `TalkerError e` -> `OptionalMessageDialog.critical(None, f"{e.source} {e.code_name} Error", f"{e}")` **constructed on the worker thread** (GM-13) and `finish` is never emitted.
  Other exception types are not caught (the thread dies silently, logged by the uncaught hook only on the main thread — not at all for QThreads).
* `finish_query(result)` is connected to `SeriesSelectionWindow.finished(int)`, i.e. `result` is the dialog result code (1 = accepted, 0 = rejected) despite the
  `list[GenericMetadata]` annotation; `if not (result and self.selector): return` therefore means "dialog cancelled". The thread object is kept in `self.querythread`
  (one at a time; a second search while the first fetch runs replaces the reference).
* `apply_query_metadata` calls `QApplication.restoreOverrideCursor()` although no override cursor is set on this path (harmless no-op).
* Port: `ISearchCoordinator` running `FetchComicDataAsync` with a `CancellationToken` tied to the dialog/circuit; rate-limit callbacks marshalled with
  `InvokeAsync`; every exception type (not only `TalkerError`) becomes an error dialog on the circuit; a second search cancels the first.

### 2.2 Dialog semantics (non-blocking `OptionalMessageDialog`)
* All `OptionalMessageDialog.*` helpers return immediately (section 12); the window reacts in `accepted` / `check_status` callbacks.
  Only `dirty_flag_verification` (QMessageBox.question, blocking) and the export/credit/settings dialogs' `exec`-free `show()`/`open()` patterns differ.
* **Save prompt correction for 1.14 step 4:** `prompt_write_tags` uses `OptionalMessageDialog.msg(..., icon=Question)` — *message* style, so the dialog has a single
  **OK** button (Esc/window-close = reject) and the checkbox text is "Don't show this message again" (not Yes/No, not "Remember this answer").
  OK -> `accepted -> write_tags()`; `check_status(checked)` fires on every close -> `General__prompt_on_save = not checked` (GM-02: closing/escaping with the box ticked disables future prompts).
* Because the save prompt is non-blocking, `dirty_flag_verification` returns True for "Save" before anything is written (GM-01); the subsequent operation
  (e.g. loading another archive) then runs while the prompt is still open, and the eventual `write_tags()` writes the form of the *new* archive.
* Port: every dialog is awaited (`await dialogs.AskAsync(...)`); the continuation runs only after the dialog closed; "remember" flags are stored only for an affirmative answer.

### 2.3 Toast / notifications (`_toast(title, text, duration_ms)`)
* At construction a `QSystemTrayIcon` is created, shown and hidden immediately (macOS initialisation workaround; failure -> critical "Failed to create a tray icon").
* If `QSystemTrayIcon.supportsMessages()`: show tray, `showMessage(title, text, windowIcon, abs(duration))`, hide tray after 200 ms. Else: in-window `Toast` (pyqttoast),
  preset `WARNING_DARK` if dark mode else `WARNING`, duration `abs(duration)`, no reset on hover, fade-out 50 ms, always on main screen.
* Used for: "Rate Limit Hit!" (1.16) and "Unable to write Tags" (1.13/1.14).
* Port: `IToastService.Show(title, text, ToastKind.Warning, TimeSpan duration)`; per circuit; stacked bottom-right; `role="status"` / `aria-live="polite"`.

### 2.4 Window geometry, splitter, layout recalculation
* `set_app_position()` (in `_post_show`): if `internal__window_width != 0` -> move to (`internal__window_x`, `internal__window_y`) and resize to
  (`internal__window_width`, `internal__window_height`); else centre on the primary screen. Then splitter sizes from `internal__form_width`/`internal__list_width` (if form width != -1).
* `splitter_moved_event` / `resizeEvent` / `tab_changed(0)`: resize the form scroll-area contents to `scrollArea.width() - scrollbar_width (if visible) - 5` (manual width fit of the Details tab).
* Exceptions while adjusting sizes in `__init__` -> critical "Failed to adjust sizes" with traceback.
* Port: pure CSS (grid/flex, `min-width: 0`, container queries); the splitter becomes a draggable column divider whose width (px or %) is stored per user
  (`internal__form_width`/`internal__list_width` reinterpreted as layout preferences); window position/size keys are ignored.

### 2.5 File dialog details (`file_dialog`, `select_file`)
* Non-native Qt dialog when `XDG_SESSION_DESKTOP == "KDE"`. Files mode = `ExistingFiles` + filters (1.17); folder mode = `Directory`.
* Recursive open connects `filesSelected(list) -> _load_files` (`add_path_list`), "Open Folder as a Comic" connects `fileSelected(str) -> _load_single_file`
  (`selectRow(add_path_item(file)[0])`; a non-comic folder returns row -1 -> `selectRow(-1)` is a silent no-op, no message — GM-41).
* Dialog opened with `open()` (window-modal, non-blocking).
* Port: the server file browser (1.17) returns `IReadOnlyList<string>`; "add as one comic" for a folder that does not look like a comic shows
  "Selected folder doesn't seem to be a comic archive." (same wording family as 3.2).

### 2.6 Drag & drop details
* `setAcceptDrops(True)` on the window; `cbFormat`/`cbMaturityRating` line edits refuse drops (text drops would otherwise land in them).
* `dragEnterEvent` resets `droppedFiles` and collects local paths from `file:` URLs only when the mime data has URLs; the event is accepted in that case even when the
  list is empty (dead `is not None` check). `dropEvent` uses the list captured at drag-enter (not the drop's own mime data). Ctrl-drop adds each path via `add_path_item`
  and selects its row (non-comic -> row -1, ignored silently, GM-41); plain drop -> `add_path_list` (with its own "no comics found" messages).
* Port: not applicable (1.17). If an upload feature is ever added it must use the upload endpoint, never client-supplied paths.

### 2.7 Application state ownership and persistence
* The settings namespace `config` is shared by reference with every dialog; `SettingsWindow` (on accept) and `RenameWindow` (on finish, `_rename_finished`)
  hand back a possibly *new* namespace object which replaces `self.config` (`settings_accept`), while child widgets that captured the old object
  (file list, page list editor, export window) keep the old one (low confidence that this causes visible defects; port: one `IOptionsMonitor`-style per-user settings service).
* Persistence: `SettingsWindow` saves `settings.json` on accept; the main window saves only in `closeEvent` (window geometry, splitter, sort, read/write tags, plus every
  runtime-changed flag such as `prompt_on_save`, `show_disclaimer`, `notify_plugin_changes`, `dont_notify_about_this_version`, `General__blur`, `last_opened_folder`,
  auto-tag dialog options). A crash or kill loses all of them (GM-42).
* `closeEvent` stores `internal__write_tags = Runtime_Options__tags_write` / `internal__read_tags = Runtime_Options__tags_read`, so tags given on the command line become the saved defaults.
* `sigint_handler`: Ctrl+C in the console closes the window after 200 ms via `QTimer.singleShot(200, lambda: execute(self.close))` (`execute(f)` just calls `f()`).
* Single-instance IPC (`on_incoming_socket_connection`): for each pending connection wait up to 3000 ms for data, `json.loads`; only a JSON list is accepted -> `add_path_list(obj)`;
  then `bring_to_top()` (Windows: showNormal/raise/activate + momentary `HWND_TOPMOST`; macOS: raise/showNormal/activate; Linux: toggle StaysOnTop+X11Bypass flags). Not ported.
* Port: per-user state is written immediately (debounced 500 ms) through the user settings store (KI-REQ-13 for robustness, KI-REQ-12 for per-user state); no "close" event exists.
  Command-line tag overrides have no web equivalent.

## 3. File list (`fileselectionlist.py`, `ui/fileselectionlist.ui`, class `FileSelectionList`)

### 3.1 Model
A table (`twList`) with one row per loaded `ComicArchive`. The archive object is stored in column 0's UserRole.
`loaded_paths: set[Path]` mirrors the loaded archive paths (duplicate guard). `dirty_flag` mirrors the main window's dirty flag
(`set_modified_flag`). `rar_ro_shown` = the RAR read-only notice was shown once in this session.

Columns (index, header, header tooltip, cell content):

| idx | header | tooltip | content | width after add |
|---|---|---|---|---|
| 0 | File | File Name | `basename(path)` (tooltip same) | resize to contents, max 250 px |
| 1 | Tags | Tags | `", ".join(tag_id for tag_id in ca.get_supported_tags() if ca.has_tags(tag_id))`, centred (e.g. `cr`) | 35 px |
| 2 | Type | Archive Type | `ca.archiver.name()` (tooltip same) (e.g. `ZIP`, `RAR`, `7Z`, `Folder`; archives spec) | 45 px |
| 3 | R/O | Read-Only | checkbox state: checked if `not ca.is_writable()`; UserRole bool; text `" "` (read-only) or `"\xa0"` (writable) so that sorting puts read-only first ascending | 35 px |
| 4 | Folder | File Location | `dirname(path)` (tooltip same) | resize to contents, max 200 px |

Table properties: extended (multi) row selection, rows selected as a whole, text elided in the middle, accepts drops (handled by main window),
min section 36 px (overridden to 50 in code), default 61 px, last section not stretched. Cells not editable.
Sorting: click on header; sort indicator restored from config at startup (`set_sorting(col, order)`; `get_sorting()` returns `(section, order.value)` with Ascending=0, Descending=1).
Qt sorts by display text (case-sensitive locale compare `QString::localeAwareCompare`? no: `QTableWidgetItem::operator<` = `text() < other.text()` — plain UTF-16 code unit comparison).
Port: sort with `StringComparer.OrdinalIgnoreCase` + natural number order for File/Folder (better UX), stable.

"Current" vs "selected": the *current row* is the archive loaded in the form; the *selection* (possibly many rows) is what bulk
operations (auto-tag, copy, remove tags, rename, export) act on (`get_selected_archive_list()` returns selected rows in **visual row order**).
Port: keep both concepts: clicking a row makes it current AND selects it; Ctrl/Shift-click extends the selection without changing
the current archive; checkboxes per row are recommended for touch devices.

Context menu (in order): "Select All" (Ctrl+A), "Remove Selected Items" (Delete; Backspace on macOS), separator, then the app actions
Auto-Identify, Auto-Tag, Copy Tags, Rename, Remove Current 'Write' tag(s), Export as Zip Archive.

### 3.2 Adding paths (`add_path_list(pathlist)`, `add_path_item(path)`)

`add_path_list(pathlist)`:
1. Empty -> return.
2. `filelist = utils.get_recursive_filelist(pathlist)`: for each p: directory -> every file below it (`os.walk`, top-down, no symlinked dirs followed, OS order — unsorted, errors ignored);
   existing non-directory -> p itself; non-existing -> ignored. NOTE: folders are NOT added as folder-archives here, only their files.
3. Progress dialog "Adding Files" (Cancel, range 0..len(filelist), min 300 ms) — only created when `len(filelist) < 3` (inverted condition, GM-21).
4. Disable sorting; for `idx, f`: every 10th process events; if progress: cancelled -> break; value idx+1; label f;
   `row, ca = add_path_item(f)`; if a comic: `RAR` archiver that is not writable -> `rar_added_ro = True`; remember the first row (`first_added`).
5. Hide progress.
6. If something was added (or already present): `selectRow(first_added)` (makes it current -> loads it). Else:
   if exactly one path was given and it is a file -> information "File Open" / "Selected file doesn't seem to be a comic archive."; else information
   "File/Folder Open" / "No readable comic archives were found."; **return without re-enabling sorting** (GM-22).
7. If `rar_added_ro` -> `rar_ro_message()` (once per session): message (no checkbox) title "RAR Files are Read-Only", text
   `"It looks like you have opened a RAR/CBR archive,\nhowever ComicTagger cannot write to them without the rar program and are marked read only!\n\n{rar_help}"`
   where `rar_help` is the OS-specific Markdown help from `settingswindow.py` (Windows: WinRAR command-line `rar` tool; Linux: `apt-get install rar` / RARLab; macOS: `brew install rar`; each ending "A restart is needed for a new path to take effect.").
   Port: show the server-side variant: "RAR/CBR archives are read-only because the `rar` executable is not configured on the server. Ask the administrator to install RAR and set its path in Settings." (admin sees the setting link).
8. Re-enable sorting; resize columns (rules in 3.1).

`add_path_item(path) -> (row, ca)`:
1. `path = os.path.abspath(str(path))`.
2. Already loaded (`Path(path) in loaded_paths`, then a linear scan comparing `ca.path == Path(path)`) -> return `(existing_row, existing_ca)`.
   (`pathlib` equality: case-insensitive on Windows, case-sensitive on POSIX.)
3. `ca = ComicArchive(path, default_image=graphics/nocover.png, hash_archive=Runtime_Options__preferred_hash)`.
4. If `ca.seems_to_be_a_comic_archive()` (known archiver, >0 pages, valid) -> add to `loaded_paths`, append a row with the 5 cells (3.1) and return `(row, ca)`; else `(-1, None)`.
Opening every file found during a recursive scan (including `.jpg`, `.txt`, ...) is expensive; the port should run the scan as a cancellable background
task with progress ("Adding Files", counter "n of m", current path), and may pre-filter by extension list
(`.cbz .zip .cbr .rar .cb7 .7z .cbt .tar` — configurable) with an option "detect by content" for unknown extensions.
Paths outside the configured roots are rejected (and logged) before any file access.

### 3.3 Removing rows

* `remove_selection()` (context menu / Delete key): rows = selected rows (column-0 items). None -> return. If the current row is among them ->
  `dirty_flag_verification("Remove Archive", "If you close this archive, data in the form will be lost.  Are you sure?")`; cancel -> return.
  Remove rows bottom-up with the current-changed handler disconnected and sorting disabled; remove from `loaded_paths`; re-enable.
  Then if rows remain: if current row == 0 -> call the change handler directly (`prev=None`, so no dirty check) ; `selectRow(0)`; else emit `listCleared`.
  (Consequences: the current archive changes to the first row even if it was not removed; GM-23.)
* `remove_archive_list(ca_list)` (programmatic, e.g. after auto-tag with "remove after success", deleted originals, matched files):
  for each ca find its row (object identity), note whether it is the current row, remove it and its path; afterwards if the current one was removed and rows remain ->
  if current row == 0 call the handler directly, then `selectRow(0)`; if no rows remain -> `listCleared`.
* `remove_deleted()`: remove every row whose `ca.path` no longer exists (`remove_archive_list`).

### 3.4 Current-row changes (`current_item_changed_cb(curr, prev)`)
Signal `currentItemChanged(QTableWidgetItem current, QTableWidgetItem previous)`:
1. If `curr` is None -> nothing.
2. `new_idx = curr.row()`, `old_idx = prev.row() if prev else -1`; same row (e.g. clicking another cell of the same row) -> return.
3. `ca = archive at new_idx`; if missing or its path no longer exists -> `remove_deleted()`; return.
4. If `prev` is not None: `dirty_flag_verification("Change Archive", "If you change archives now, data in the form will be lost.  Are you sure?")`;
   on cancel: disconnect handler, `twList.setCurrentIndex(prev)` (**passes a QTableWidgetItem where a QModelIndex is required -> TypeError, handler stays disconnected; GM-24**), reconnect, then after 1 ms `revert_selection()` (`selectRow(currentRow())`); return.
5. Emit `selectionChanged(ca)` -> main window `load_archive(ca)`.

### 3.5 Row refresh
* `update_row(row)`: recompute all 5 cells from the archive (after save / rename / tag removal). `update_current_row()`; `update_selected_rows()` (sorting disabled while updating).
* `get_current_archive()` = archive of current row or None. `get_archive_by_row(row)` (row < 0 -> None).
* `select_all()` / `deselect_all()` (range selection of the whole table).

### 3.6 Port notes for the file list
* Implement as a virtualised grid (`Virtualize` component) because libraries can contain tens of thousands of files.
* Session state (list of paths, current, selection, sort) belongs to the user's editor session; persist the path list per user optionally so a page reload does not lose it.
* Archive objects must be opened lazily and disposed (file handles!) when removed from the list; `ca.has_tags`/`is_writable` results are cached and must be refreshed after any write by *any* session (use a `FileSystemWatcher` or re-check mtime before showing).
* The R/O column in the web UI: show a lock icon with tooltip "Read-only" and the reason (no write permission / RAR without rar tool / folder).
* Errors while probing a file must not abort the scan; collect them and show "n files could not be opened" with a details list.

## 4. Cover / page image widget (`coverimagewidget.py`, `ui/coverimagewidget.ui`, class `CoverImageWidget`)

### 4.1 Purpose and modes
A reusable image viewer with optional left/right navigation and a caption. Modes (int constants):

| const | value | source of images | used by |
|---|---|---|---|
| `ArchiveMode` | 0 | pages of a `ComicArchive` (loaded asynchronously via `PageLoader`) | main window cover box; page list editor preview; page browser |
| `AltCoverMode` | 1 | list of cover URLs of an online issue (via `ImageFetcher` with disk cache) | issue/series selection dialogs (spec 09) |
| `URLMode` | 2 | one URL | dialogs (spec 09) |
| `DataMode` | 3 | raw bytes given by the caller | dialogs (spec 09) |

Constructor `(parent, mode, cache_folder, blur=False, expand_on_click=True)`: creates the `ImageFetcher(cache_folder)` only for AltCover/URL modes when a cache folder is given.
If `expand_on_click`, a double-click on the image opens `ImagePopup` (section 11) with the current full-size pixmap; else the tooltip is cleared.
UI: an image frame (QGraphicsView, tooltip "Double-click to expand", no scrollbars) above a row `[◀ btnLeft (max 30px)] [label centred] [▶ btnRight (max 30px)]`.

State: `comic_archive`, `issue_id`, `issue_url`, `url_list`, `page_loader`, `imageIndex` (-1 = none / default image), `imageCount` (default 1), `imageData`, `current_pixmap`, `showControls` (True), `blur`.

### 4.2 Operations
* `reset_widget()`: clear archive/issue/urls; abandon any running page loader; `imageIndex=-1`, `imageCount=1`, `imageData=b""`.
* `clear()`: reset + `update_content()` (shows the default "no cover" image).
* `increment_image()`: `imageIndex += 1`; if `== imageCount` -> 0 (wrap). `decrement_image()`: `-= 1`; if `== -1` -> `imageCount - 1`. (Equality checks only — see GM-27.)
* `set_archive(ca, page=0)` (ArchiveMode only): reset; `imageIndex = page`; `imageCount = ca.get_number_of_pages()`; update.
* `set_page(n)` (ArchiveMode only): `imageIndex = n`; update.
* `set_url(url)` (URLMode only): reset, update (default image), `url_list=[url]`, index 0, count 1, update.
* `set_issue_details(issue_id, url_list)` (AltCoverMode only): reset, update, store id, `set_url_list(url_list)`.
* `set_url_list(urls)`: index 0, count = len, update (+controls).
* `set_image_data(bytes)` (DataMode only): reset; non-empty -> index 0 and store; empty -> index -1; update.
* `update_image()`: index -1 -> default image; AltCover/URL -> `load_url()`; Data -> decode `imageData`; Archive -> `load_page()`.
* `update_controls()`: hidden entirely if `not showControls` or DataMode. If `imageIndex == -1 or imageCount == 1` -> both buttons disabled+hidden, caption "". Else buttons shown/enabled; caption
  AltCoverMode `f"Cover {imageIndex + 1} (of {imageCount})"`, otherwise `f"Page {imageIndex + 1} (of {imageCount})"`.
* `load_url()`: show default image first; fetch `url_list[imageIndex]` through the fetcher (returns cached bytes immediately, or later via `image_fetch_complete(url, bytes)`); results for URLs no longer in `url_list` are ignored (stale responses).
* `load_page()`: abandon the previous loader; start `PageLoader(ca, imageIndex)` (a thread calling `ca.get_page(index)`; emits `loadComplete(bytes)` only if not abandoned and data non-empty — empty data leaves the PREVIOUS image on screen, GM-28).
* Image decoding: `get_qimage_from_data(bytes)` (9.3). Display: scale to fit the frame minus 8 px in both directions keeping aspect ratio (smooth); centred;
  if `blur`: Gaussian blur radius 30 (used to hide covers when the "blur" option is on).

### 4.3 Port
* A Blazor component `<CoverImage Source=... Index=... Blur=... ShowControls=... OnExpand=...>` rendering `<img>` with `object-fit: contain` and CSS `filter: blur(…)` for blur (blur must also be applied server-side to thumbnails if the intent is to never transmit explicit images — decide per requirement; CSS blur is equivalent to the original).
* Archive pages are served by an authenticated endpoint `GET /api/archives/{fileId}/pages/{index}?w=&h=` that streams the page bytes, converting unsupported formats
  (e.g. AVIF/JXL/TIFF/WebP depending on browser support) to PNG/JPEG with SixLabors.ImageSharp (or Magick.NET for formats ImageSharp cannot read, e.g. AVIF/JXL) and resizing on the server for thumbnails;
  `fileId` is an opaque server-side handle (never a raw path in the URL). Responses get `Cache-Control: private` and an ETag based on (path, mtime, size, index).
* Remote cover URLs (online sources) are proxied/cached server-side (ImageFetcher spec) — never hot-link from the browser to avoid leaking API keys embedded in URLs.
* Navigation: buttons ◀ ▶ with wrap-around, caption "Page n (of m)" / "Cover n (of m)"; double-click or an "expand" button opens the image popup (section 11).
* Index validation: clamp/wrap with `>=`/`< 0` checks (fixes GM-27); a failed page load shows the default "no cover" image (fixes GM-28).
* Concurrency: page reads of one archive must be serialised (one `SemaphoreSlim` per open archive) because the zip/rar/7z readers are not thread-safe (the original issues concurrent `get_page` calls from several `PageLoader` threads on the same `ComicArchive` — GM-29).

## 9. Custom widgets and Qt utilities (`ui/customwidgets.py`, `ui/qtutils.py`)

### 9.1 `CheckableComboBox` (write tags) and `CheckableOrderComboBox` (read tags)
Both are multi-select drop-downs whose closed state shows the checked item texts joined by `", "` (elided at the right).
Common rules:
* `addItem(text, data)`: the very first item added is checked automatically.
* `currentData()` returns the data of all checked items in **visual order**.
* `setItemChecked(index, state)`: if exactly one item is checked and the call would uncheck it -> show the widget tooltip for 3 s and refuse
  ("at least one must be checked"); if no item is checked at all the call does nothing (cannot recover from zero checked); otherwise set the state, update text.
  `CheckableComboBox` additionally emits `itemChecked(data, state)` on every successful change (also programmatic — triggers `select_write_tags`).
* Clicking an item toggles it; the popup stays open; the first mouse release right after opening is ignored (macOS-style click-through prevention).
`CheckableOrderComboBox` additionally:
* each *checked* item shows ▲ (move up) / ▼ (move down) buttons when selected/hovered; ▲ is greyed on row 0, ▼ greyed on the last row; tooltips: item "Select which read tag(s) to use", up "Move item up in priority", down "Move item down in priority". The combo itself has tooltip "At least one read style must be selected".
* `moveItem(index, row)`: swaps the two items (no-op if same/out of range).
* on popup close emits `dropdownClosed(currentData())` — **always**, even if nothing changed (GM-25).
* Visual order = priority order (first = highest); the config list is the reverse.
Port: `TagStyleSelector` component (ordered checklist with ▲▼ buttons for read tags, plain checklist for write tags), enforcing >=1 checked, raising `OnChanged` only when the resulting ordered list differs from the previous one.

### 9.2 `enable_widget(widget_or_sequence, enable)` (field enabling by write-tag support)
For a sequence (tuple/list) applies to each element. For each widget (ignored if None or `active_palette` not yet captured):
* `setEnabled(enable)` if the object has it (all QWidgets) — i.e. unsupported fields are really disabled (not editable, value still visible).
* enable: table item -> background = palette Base colour; widget -> no autofill, default palette, text widgets `setReadOnly(False)`, list widget movement Free.
* disable: table item -> background `QColor(255, 170, 150)` (#FFAA96); checkbox/combo/button -> background role colour #FFAA96; text edits/line edits/spin boxes -> read-only + Base #FFAA96; list widget -> Base #FFAA96 and movement Static.
Port: CSS class `field-unsupported` (background #FFAA96 in light theme, a muted red in dark theme) + `disabled`/`readonly` attribute + tooltip "Not supported by the selected write tag style(s)". Credit cells (Primary/Language/Role) use the same class per cell; a role cell is marked when no selected write tag supports that role (`supports_credit_role`).

### 9.3 Image helpers
`get_qimage_from_data(bytes)`: empty -> log warning "Empty image data." and return the built-in `nocover.png`; else decode with Qt; on failure re-encode via PIL to PNG and decode; on failure log "Failed to load the image." and return `nocover.png`.
Port: `ImageService.DecodeForDisplay(byte[])` -> ImageSharp `Image.Load` (formats: JPEG, PNG, GIF, BMP, WebP, TIFF, TGA, PBM, QOI) -> fallback Magick.NET (AVIF, JXL, HEIC, PSD...) -> fallback placeholder `nocover.png`.
`is_dark_mode()` -> port: CSS `prefers-color-scheme` / user theme setting.
`center_window_on_screen`, `center_window_on_parent`, `replaceWidget`: desktop layout helpers — not ported.
`new_web_view(parent)`: QWebEngineView used by dialogs to show HTML descriptions with **JavaScript disabled**, no local storage, no plugins, no file URL access; navigation: initial/typed loads allowed, clicked `http`/`https` links open in the system browser, everything else blocked.
Port: render remote HTML descriptions through an HTML sanitizer (NuGet `HtmlSanitizer` (Ganss.Xss)) allowing only formatting tags, tables, images (http/https only) and links (`http`/`https`, rendered with `target="_blank" rel="noopener noreferrer nofollow"`); never inject unsanitised HTML with `MarkupString`.

## 5. Page list editor (`pagelisteditor.py`, `ui/pagelisteditor.ui`, class `PageListEditor`) — tab "Pages"

### 5.1 Layout and widgets
Left: `listWidget` (max width 150 px, extended multi-selection, internal drag & drop move). Next to it buttons `btnUp` ("^") and `btnDown` ("v").
Right: grid: "Page Type:" `cbPageType` (combo), `chkDoublePage` ("&Double Page?"), `btnIdentifyScannerPage` ("Identify Scanner page"),
`btnIdentifyDoublePage` ("Identify Double Page"), `cbxBlur` ("Blur image (no spoilers)"); form row "Book&mark:" `leBookmark`;
below: `pageContainer` holding a `CoverImageWidget` in ArchiveMode with controls hidden (`showControls=False`) — preview of the current page (double-click = popup).

Signals emitted to the main window: `firstFrontCoverChanged(int archive_index)`, `listOrderChanged()`, `modified()`.

`md_attributes` (enabling by write tags): `pages.image_index` -> [btnDown, btnUp]; `pages.type` -> cbPageType; `pages.double_page` -> chkDoublePage;
`pages.bookmark` -> leBookmark; `pages` -> the whole editor. Additionally list drag&drop is disabled iff `"pages" in enabled and "pages.image_index" not in enabled`.
`select_write_tags(tag_ids)`: empty -> return (keeps previous state); else enabled = union of supported attrs of enabled tags; store `tag_ids`; apply `enable_widget` per entry.

### 5.2 Page type combo
`pageTypeNames` (PageType value -> display name): FrontCover "Front Cover", InnerCover "Inner Cover", Advertisement "Advertisement", Roundup "Roundup",
Story "Story", Editorial "Editorial", Letters "Letters", Preview "Preview", BackCover "Back Cover", Other "Other", Deleted "Deleted".
PageType enum values (CIX names): `FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted`.

Combo items in order (text, data, shortcut): `("", "", Alt+0)` (shortcut not shown in text), `("Front Cover (Alt+F)", FrontCover, Alt+F)`, `("Inner Cover (Alt+I)", InnerCover, Alt+I)`,
`("Advertisement (Alt+A)", Advertisement, Alt+A)`, `("Roundup (Alt+R)", Roundup, Alt+R)`, `("Story (Alt+S)", Story, Alt+S)`, `("Editorial (Alt+E)", Editorial, Alt+E)`,
`("Letters (Alt+L)", Letters, Alt+L)`, `("Preview (Alt+P)", Preview, Alt+P)`, `("Back Cover (Alt+B)", BackCover, Alt+B)`, `("Other (Alt+O)", Other, Alt+O)`, `("Deleted (Alt+X)", Deleted, Alt+X)`.
Each shortcut is a QAction on the editor: `select_page_type_item(findData(value))` -> only if the combo is enabled and the list is non-empty: set combo index and `change_page_type(idx)`.
(Alt+S collides with the main window's "Search Online" Alt+S — GM-30.)
Port: page-type hotkeys active only while the page list has keyboard focus; show them in the dropdown.

### 5.3 Behaviour
* `reset_page()`: clear preview, disable type combo / double-page checkbox / bookmark, clear list, `comic_archive=None`, `pages_list=[]`, blur checkbox = `self.blur`.
* `set_data(ca, pages_list)`: blur checkbox sync; store archive and list (**the PageMetadata objects are shared by reference with `TaggerWindow.metadata.pages`**; edits mutate them in place);
  non-empty -> `select_write_tags(tag_ids)` (re-enable), empty -> disable the three editors;
  rebuild the list (selection signal disconnected) with one item per page **sorted by `display_index`** (stable sort), text = `list_entry_text(page)`, data = page;
  `first_front_page = get_first_front_cover()`; reconnect; select row 0 (which triggers `change_page`).
* `list_entry_text(page)`: `str(archive_index + 1)`; if `page.type` non-empty: if it matches a PageType case-insensitively -> `" (" + pageTypeNames[PageType(page.type)] + ")"`
  (original crashes with ValueError when only the case differs, e.g. "frontcover" — GM-31), else `f" (Unknown: {page.type})"`; if `double_page` truthy -> `" ②"` (U+2461); if `bookmark` non-empty -> `" 🔖"` (U+1F516).
  Vectors: `testdata/gui-main-page-entry-text.json` (fields `archiveIndex, type, doublePage, bookmark, expectedText` (port), `originalBehaviour`).
* `change_page()` (selection changed): current row's page -> combo index = `findData(page.type)` (-1 = blank for unknown types), double-page checkbox = `bool(page.double_page)`, bookmark text, preview `set_archive(ca, page.archive_index)`.
  (No guard for `currentRow() == -1` — GM-32.)
* `change_page_type(i)` (combo activated by the user or shortcut): `new_type = itemData(i)`; only if list non-empty AND **current** page type != new_type: set `type` on every *selected* page and refresh their texts; `emit_front_cover_change()`; emit `modified`.
  (If the current page already has the new type, other selected pages are not changed — GM-33.)
* `toggle_double_page()` (checkbox clicked): for every selected page `double_page = checkbox.isChecked()`, emit `modified` (once per page), refresh text; focus back to the list.
* `save_bookmark()` (bookmark editing finished = Enter or focus out): current page only; `new = text.strip()`; unchanged -> return; else set, emit `modified`, refresh text, focus list.
* `move_current_up()` / `move_current_down()` (buttons; work on the whole multi-selection):
  1. `pairs = get_new_indexes(movement)` (-1 / +1):
     ```
     selection = selected row numbers, sorted ascending (movement<0) or descending (movement>0)
     new, old = [], []
     for current in selection:
         old.append(current)
         if 0 <= current+movement <= count-1:
             if not new or current+movement != new[-1]:   # blocked by the previous (already moved/blocked) item
                 current += movement
         new.append(current)
     old.sort(); new.sort()
     return list(zip(new, old))        # (new_row, old_row) pairs, both ascending
     ```
  2. up: for each pair in ascending order `item = takeItem(old); insertItem(new, item)`; down: same but pairs processed in **descending** order.
  3. current row moves by one (`setCurrentRow(row-1)` if row > 0 / `row+1` if row < count-1).
  4. `set_selection(pairs)`: build contiguous ranges over the *new* rows (`[(first,last),...]`), select exactly those (ClearAndSelect). Crashes with IndexError when nothing is selected (`indexes[-1]` on an empty list) — GM-34.
  5. emit `listOrderChanged`, `emit_front_cover_change()`, `modified`.
  Vectors: `testdata/gui-main-page-move.json` (`count, selectedRows, movement, expectedPairs_newOld, expectedOrderAfter, expectedSelectedRowsAfter, expectedSelectionRanges`; verified against a re-implementation of the original algorithm).
* Drag & drop reorder: an event filter on the list reports "start" on ChildAdded (remembers `currentRow`) and "finish" on ChildRemoved; if the current row changed -> `listOrderChanged`, `emit_front_cover_change()`, `modified`. (Heuristic; port: SortableJS-style drag handles or up/down buttons, with explicit "order changed" events.)
* `get_first_front_cover()`: `archive_index` of the first list row whose type == FrontCover, else of row 0, else 0.
* `emit_front_cover_change()`: if `first_front_page` changed -> store and emit `firstFrontCoverChanged(new)` (main window re-reads the page list and refreshes the cover thumbnail).
* `get_page_list()`: pages in list order; sets `display_index = row` on each page (mutates the shared objects).
* `identify_scanner_page()`: if archive: `idx = ca.get_scanner_page_index()` (archives spec: heuristic on file-name length/prefix, returns `count-1` or None; None for < 5 pages); None -> return;
  the page **at list row idx** (should be: the page whose `archive_index == idx` — GM-35) gets `type = Deleted`; text refreshed; `change_page()`. Does NOT emit `modified` (form not marked dirty — GM-36).
* `identify_double_page()`: if archive: `md = GenericMetadata(pages=get_page_list())`; remember `[bool(p.double_page)]`; `ca.apply_archive_info_to_metadata(md, calc_page_sizes=True, detect_double_page=True, hash_archive="")`
  (for each page lacking any of byte_size/height/width/double_page: read the image, set size, width/height, `double_page = page.is_double_page()` = `double_page or (w >= h and w > 0 and h > 0)`);
  `set_data(ca, md.pages)`; if the double-page flags changed -> emit `modified`. Runs synchronously (decodes every page) — port: background task with progress.
* Blur: `set_blur(b)` (from config `General__blur`) and the checkbox toggle set `pageWidget.blur` and redraw; main window writes the state back to `General__blur`.

### 5.4 Port design
`PageListEditor.razor` bound to `IList<PageRow>` (wrapping `PageMetadata`), with: multi-select list (click, Ctrl/Shift-click, keyboard up/down), up/down buttons
(algorithm above, with an empty-selection guard), drag handles, page-type `<select>` applying to all selected rows (always, regardless of the current row's type),
double-page checkbox (tri-state display when the selection is mixed), bookmark input (applies to the focused row on change/blur), "Identify scanner page"
(by `archive_index`), "Identify double pages" (background), preview image with blur toggle. Every change raises `OnModified` -> main form dirty.
Disable controls by write-tag support exactly as in 5.1. Show page thumbnails optionally (lazy loaded).

## 6. Page browser (`pagebrowser.py`, `ui/pagebrowser.ui`, class `PageBrowserWindow`)

Non-modal dialog (title "Page Browser", with maximize button, min image area 200x300) showing one page at a time of the current archive in
*display order*. Created by the main window's "Show Page Browser" action; it calls `self.show()` in its constructor.
Controls: `btnPrev` (icon left.png, shortcut **Left**), standard **Close** button (default), `btnNext` (icon right.png, shortcut **Right**). Image via `CoverImageWidget` (ArchiveMode, controls hidden; double-click = popup).

State: `comic_archive`, `page_count`, `current_page_num` (display position, 0-based), `metadata` (the main window's metadata object).
* Constructor: buttons disabled.
* `reset()`: archive None, count 0, current 0, `metadata = GenericMetadata()` (a new empty object), buttons disabled, image cleared.
* `set_comic_archive(ca)`: store, `page_count = ca.get_number_of_pages()`, `current_page_num = 0`, `pageWidget.set_archive(ca)` (page 0), `set_page()`; if `page_count > 1` enable both buttons (never disabled again for a later 1-page archive — harmless).
* `next_page()`: `current+1 < count` -> +1 else 0 (wrap). `prev_page()`: `current-1 >= 0` -> -1 else `count-1` (wrap).
* `set_page()`: `archive_idx = metadata.get_archive_page_index(current)` if `not metadata.is_empty` else `current`
  (`get_archive_page_index(n)`: if `n < len(pages)`: `sorted(pages, key=display_index)[n].archive_index` else 0); `pageWidget.set_page(archive_idx)`;
  window title `f"Page Browser - Page {current+1} (of {page_count})"`.
* Main window integration: on every `update_ui_for_archive` it calls `set_comic_archive(ca)` and THEN assigns `page_browser.metadata = self.metadata`,
  so the first page of a newly loaded archive is resolved with the previous archive's page map (GM-37). On `finished` the main window drops its reference.
Port: a page viewer panel/modal (`/archives/{id}/view`) with ◀ ▶ buttons, keyboard Left/Right (only while the viewer has focus), "Page n (of m)" caption,
wrap-around, page order = current *form* page order (use the editor's live list, not the last loaded metadata), optional thumbnails strip, zoom/fit modes.

## 7. Credit editor (`crediteditorwindow.py`, `ui/crediteditorwindow.ui`, class `CreditEditorWindow`)

Modal dialog. Constructor `(parent, tags: list[str] (write tags), row: int, credit: Credit, title="New Credit")` (the .ui title "Modify Credit" is always overwritten).
Fields (tab order Role -> Name -> Language -> Primary):
* "Role" `cbRole` — editable combo, items: `"", "Artist", "Colorist", "Cover Artist", "Editor", "Inker", "Letterer", "Penciller", "Plotter", "Scripter", "Translator", "Writer", "Other"`.
  Initial: if `credit.role` non-empty -> exact `findText` match selects it, else the text is put in the edit field.
* "Name" `leName` — line edit, initial `credit.person`.
* "Language" `cbLanguage` — editable combo: `("", "")` + all ISO 639 languages with an alpha_2 code `(name, alpha_2)` humansorted by name (same list as the main form).
  Initial: if `credit.language` non-empty: index of item with data == language, else item with text == language, else put the raw value in the edit field.
* "Primary" `cbPrimary` — checkbox, initial `credit.primary`.
* OK / Cancel (Esc = cancel).
`update_tag_tweaks()`: `credits.person`->leName, `credits.language`->cbLanguage, `credits.role`->cbRole, `credits.primary`->cbPrimary are enabled only if supported by an enabled write tag
(for `cr`: language and primary are disabled/coloured).
`get_credit()`: `Credit(person=leName.text(), role=cbRole.currentText(), primary=cbPrimary.isChecked(), language=cbLanguage.currentData() or cbLanguage.currentText())`
(note: when the user selected a list entry and then typed a different text, `currentData()` of the previously selected entry wins — GM-38).
`accept()`: empty name (exactly "") -> warning "Whoops" / "You need to enter a name for a credit." and stay open; else close and, if the new credit differs from the original (dataclass equality on all 4 fields), emit `creditChanged(new_credit, row)`.
Port: `CreditEditorDialog.razor` returning `Task<Credit?>`; validation: name required after trimming; role required (non-empty after trim) — unsupported roles allowed but flagged ("This role is not supported by ComicInfo and will not be written"); language: searchable select over ISO 639 + free text, stored as alpha_2 when the text matches a language name/code (`get_language_iso`), else raw.
Note: duplicates (same person+role, case-insensitive after NFKD normalisation) are merged by `GenericMetadata.add_credit` on save, so the "Duplicate" choice in 1.11 has no lasting effect (GM-39) — the port should not offer "Duplicate"; offer "Merge" / "Cancel" only.

## 8. Export window (`exportwindow.py`, `ui/exportwindow.ui`, class `ExportWindow`)

Dialog "Export to Zip Archive" (533x231, modal when shown via `show(count)`).
* Label text: `"You have selected {count} archive(s) to export to Zip format.  New archives will be created in the same folder as the original.\n\n                   Please choose config below, and select OK.\n                   "` (the indentation spaces are part of the original string; port: trim each line).
* Checkbox `cbxDeleteOriginal` "Delete Original RAR (Not recommended)" — default unchecked (applies to any non-zip archive, not only RAR).
* Checkbox `cbxAddToList` "Add New Archive to ComicTagger list" — default checked.
* Group "When Filename already exists:" radio buttons: `radioCreateNew` "Create New Archive With Unique Name (Number appended)", `radioDontCreate` "Don't Export" (default).
* OK / Cancel (Esc). Defaults are reset only in the constructor; the window object is reused, so choices persist for the session.
* `accept()`: conflict = DONT_CREATE if "Don't Export" checked, CREATE_UNIQUE if "Create New..." checked (OVERWRITE exists in the enum `ExportConflictOpts {DONT_CREATE, OVERWRITE, CREATE_UNIQUE}` but is not selectable); close; emit `export(ExportConfig(conflict, add_to_list, delete_original))`.
Port: `ExportZipDialog.razor` with the same options plus an explicit "Overwrite existing file" option only if desired (implemented safely, see 1.15); when "Delete original" is checked require a second confirmation listing the files to be deleted. Processing in a background job with progress + cancel; summary dialog as in 1.15.

## 10. Log windows (`logwindow.py`, `applicationlogwindow.py`)

### 10.1 `LogWindow` (generic read-only text viewer)
Dialog (default .ui title "Issue Identification Progress", overwritten by callers), read-only text area, with maximize button; Esc closes.
`set_text(text: str | bytes | None)`: None -> nothing; bytes -> UTF-8 decode; `setPlainText`. `AttributeError` ignored; any other exception (e.g. `UnicodeDecodeError`) -> logged
"Displaying raw tags failed" and critical dialog with that title, `str(e)` and traceback.
Used for: raw tag view (`f"Raw {name} Tag View"`), "Tag Remove Summary", "Tag Copy Summary", "Archive Export to Zip Summary".
Port: `TextViewerDialog` (monospace `<pre>`, copy-to-clipboard button, download as .txt); decode bytes as UTF-8 with replacement characters instead of failing.

### 10.2 `ApplicationLogWindow` + `QTextEditLogger`
`QTextEditLogger(formatter, level)`: a `logging.Handler` whose `emit` formats the record, strips it and emits a Qt signal (thread-safe hand-off to the GUI thread) -> appended to the window's text edit.
Window "Log Window": label `f'Log Location: <a href="file://{log_folder}">{log_folder}</a>'` (opens the folder), monospace text area (font "menlo", tab stop doubled),
a debug button **"Test Me"** that logs four test messages ("damn, a bug" DEBUG, "something to remember" INFO, "that's not right" WARNING, "foobar" ERROR) — leftover debug UI (GM-40).
At startup the existing `ComicTagger.log` content is loaded into it; afterwards every log record (DEBUG and above, all loggers) is appended without limit (unbounded memory).
Port: admin-only "Application log" page reading from an in-memory ring buffer sink (e.g. Serilog `Sink` with 5 000 entries) pushed live via SignalR; level filter; download log file; no "Test Me" button; never expose the server file path as a `file://` link.

## 11. Image popup (`imagepopup.py`, `ui/imagepopup.ui`, class `ImagePopup`)

Full-screen, application-modal popup showing a pixmap:
* Wait cursor while building; window flags Popup + full screen sized to the primary screen (macOS: available geometry).
* Image scaled down (keep aspect, smooth) only if larger than the screen; centred.
* Non-macOS: background = screenshot of the desktop overlaid with the semi-transparent `popup_bg.png`, window mask from that bitmap. macOS: shows the image in a splash screen that closes on click.
* Closes on any mouse press or Esc.
Port: a lightbox overlay (`position: fixed; inset: 0; background: rgba(0,0,0,.8)`) showing the full-resolution page (`/api/archives/{id}/pages/{index}` without resize) with `object-fit: contain`, closing on click / Esc; optional zoom (wheel / pinch) and download button.

## 12. Optional message dialog (`optionalmsgdialog.py`, class `OptionalMessageDialog`)

A message box with an optional "don't show again / remember" checkbox and an optional collapsible details section.
Constructor `(parent, style, title, msg, *, icon=None, checked=False, check_text="", details=None)`:
* `style`: `StyleMessage = 0` (button OK, default OK) or `StyleQuestion = 1` (buttons Yes/No, **default No**).
* Window title = `title or "Something happened?"`; `firstLabel` = title (Markdown), `secondLabel` = msg (Markdown, word-wrapped, links open externally, selectable).
* icon: Information / Warning / Critical / Question (standard style icons) or none.
* checkbox: if `check_text is not None` the text is **replaced** by "Remember this answer" (question style) or "Don't show this message again" (message style) — a caller-supplied text is ignored (GM-20); `check_text=None` hides the checkbox. Initial state `checked`.
* `details is not None` (even "") -> adds an ActionRole button "details" that toggles a text area with the details (e.g. a traceback).
* Ctrl+C copies the details (if visible) or the whole message text (paragraph separators U+2029 -> "\n").
* Signal `check_status(bool)` is emitted on **every** close (accept or reject) with the checkbox state; `accepted`/`rejected` from QDialog.
* All static constructors call `show()` and return immediately (**non-blocking**); callers connect to `accepted` / `check_status`:
  | method | style | default icon | checkbox | modality |
  |---|---|---|---|---|
  | `msg(parent, title, msg, *, checked=False, check_text="", icon=None)` | message | none | yes (default) | window-modal |
  | `question(parent, title, msg, *, checked=False, check_text="", icon=Question)` | question | Question | yes unless `check_text=None` | window-modal |
  | `msg_no_checkbox(parent, title, msg, *, checked=False, icon=None)` | message | none | no | window-modal |
  | `critical(parent, title, text, details=None, modal=True)` | message | Critical | no | app-modal, stays on top |
  | `warning(parent, title, text, details=None, modal=True)` | message | Warning | no | window-modal, on top |
  | `information(parent, title, text, details=None, modal=False)` | message | Information | no | non-modal by default |
Port: `IDialogService` with `Task ShowMessageAsync(title, text, MessageKind kind, string? details = null, bool markdown = false)`,
`Task<(bool Yes, bool Remember)> AskAsync(title, text, string rememberText = "Remember this answer")`, `Task<bool> ShowOptionalAsync(flagKey, title, markdown)` (skips when the per-user flag says so).
Message text is plain text by default (HTML-encoded); Markdown only for app-authored texts, rendered with Markdig (`DisableHtml()`) — file paths and metadata values interpolated into messages must be escaped (no Markdown/HTML injection, e.g. a path containing `_` or `<`).
"Remember this answer" must only persist a *Yes* answer for "Save Tags" (GM-02).


## Known bugs & fixes

Paths relative to `reference/comictagger/comictaggerlib`. Line numbers refer to the reference checkout; where a function name is given the line is approximate.
Severity: H = data loss / crash / security, M = wrong result or blocked workflow, L = cosmetic / UX. GM-26 was not assigned (numbering gap, no defect behind it).
Cross-cutting IDs (KI-REQ-xx, SRC-xx) are in spec 10.

| ID | location | defect | failing scenario | fix for the port | severity |
|---|---|---|---|---|---|
| GM-01 | taggerwindow.py:2063 `dirty_flag_verification`, :1313 | "Save" calls the non-blocking `prompt_write_tags()` and returns True immediately | dirty form, select another file, choose Save -> the new archive loads while the "Save Tags" prompt is open; OK then writes the *new* archive's form, the edits are lost | `ConfirmDiscardAsync` awaits the complete save (incl. confirmation) and returns True only on success (1.7, 2.2) | H |
| GM-02 | taggerwindow.py:1313-1323 `prompt_write_tags` / `_update_prompt_on_save` | `check_status` fires on every close, so ticking "Don't show this message again" and cancelling (Esc/close) disables the prompt | user ticks the box, presses Esc -> all later saves write without confirmation | persist "don't ask again" only together with an affirmative answer (2.2, 12) | M |
| GM-03 | taggerwindow.py:965 `metadata_to_form` | `cbLanguage.findData(md.language)` is exact/case-sensitive; not found -> index -1 (blank) | file has `LanguageISO` "EN" or "eng" -> combo blank -> value dropped on next save | normalise via `get_language_iso` (case-insensitive, alpha-3/name accepted); unknown values shown as an extra "(unknown: x)" option and preserved | M |
| GM-04 | taggerwindow.py:1042-1121 `form_to_metadata` | builds a new `GenericMetadata`, copying back only `data_origin, issue_id, series_id, price, identifier, rights` | `series_aliases`, `title_aliases`, `is_version_of`, `last_mark`, `page_count`, cover images and unmatched country/language/manga are silently dropped on every save | `ToMetadata(previousMd)` starts from a clone of the previous metadata and overwrites only widget-backed fields (1.6) | H |
| GM-05 | taggerwindow.py:1489-1511 `_credit_changed` (Merge) | removes `row` first, then updates `dupe_index` without adjusting it | edit row 2 into a duplicate of row 5 and choose Merge -> rows shift, index 5 now points to the wrong row (or past the end); duplicate remains / wrong credit overwritten | operate on object references (`List<CreditRow>`), not indices (1.11) | M |
| GM-06 | taggerwindow.py:1817-1822 `prompt_copy_tags` | `src`/`dest` alias the config lists; `dest.remove(src[0])` mutates `Runtime_Options__tags_write` | read=[cr], write=[cr, x]: Copy Tags removes `cr` from the user's write tags (persisted on close) | copy the lists (`ToList()`) before modifying | M |
| GM-07 | taggerwindow.py:1079 `form_to_metadata` | `parse_url` raises `LocationParseError` on an invalid web link; not caught | user types "not a url" in Web and saves -> unhandled-exception dialog, nothing saved | validate links on blur; save blocked with an inline error (1.12, 1.14) | M |
| GM-08 | taggerwindow.py:660 `_repackage_archive` | `DONT_CREATE` skips every archive without checking whether the target exists | default option "Don't Export" -> nothing is ever exported; all reported as "skipped due to file name conflicts" | skip only when the target exists (1.15) | H |
| GM-09 | taggerwindow.py:~298 (validator assignment) | `leAltIssueNum` gets `QIntValidator(1, 99999)` although alternate numbers are strings | alternate issue "12.1" / "1A" cannot be typed | free-text field normalised with `IssueString` like `leIssueNum` (1.5) | M |
| GM-10 | taggerwindow.py:657 `_repackage_archive` | `ca.path.with_suffix(".cbz")` on folder archives replaces whatever follows the last dot | folder "Batman v1.5" -> "Batman v1.cbz"; two folders "X v1.5"/"X v1.6" collide | replace only known archive extensions, append `.cbz` otherwise (1.15) | M |
| GM-11 | taggerwindow.py:2147-2165 `recalc_archive_info` | page sizes are wiped for every page but recalculated only when `preferred_hash` is set | embedding hashes disabled -> "Re-Calculate Archive Information" deletes all page size/width/height info | always recalc page sizes; compute the hash only when enabled (1.16) | M |
| GM-12 | taggerwindow.py:875-884 `clear_form` | clears the dirty flag after clearing the form | Clear Form on a tagged file, then switch file or save -> no warning that the form no longer matches the file; an accidental Clear + Save wipes the tags unprompted | snapshot-based dirty computation (1.7): clearing a loaded archive's form makes it dirty | L |
| GM-13 | taggerwindow.py:105 `QueryThread.run` | error dialog created on a worker thread; non-`TalkerError` exceptions uncaught | `TalkerError` during fetch -> Qt thread warnings / possible crash; other exceptions kill the thread silently, the form never updates | marshal all errors to the circuit (`InvokeAsync`), catch every exception type (2.1) | M |
| GM-14 | taggerwindow.py:905-910 `assign_text` (`and False` disables the `setPlainText` branch) | `QTextEdit.setText` auto-detects rich text | description containing HTML (`<p>...`) is rendered, `toPlainText()` saves the stripped text -> markup lost on save | bind text areas to raw strings; never interpret content | M |
| GM-15 | taggerwindow.py:464-468 `current_talker` | `raise SystemExit(2)` when the configured source is missing | plugin removed/disabled, user clicks Search Online -> the application exits | show "Metadata source '{id}' is not available" and keep the session (1.16) | H |
| GM-16 | ui/taggerwindow.ui:~1350 vs taggerwindow.py:1092 | "Other Tags" label says "1 Per Line" but tags are comma separated | user enters one tag per line -> stored as one tag containing newlines | label "comma separated" (or tag-chip input); split on "," and newline | L |
| GM-17 | taggerwindow.py:1785 `remove_tags` | read-only archives are skipped silently (neither success nor failure) | removing tags from a selection incl. CBR files -> summary looks successful, CBRs unchanged and unreported | report read-only archives as skipped (KI-REQ-04) | L |
| GM-18 | taggerwindow.py:1831-1833 `prompt_copy_tags` | `src_count` counts (archive, tag) pairs but is shown as "archive(s)" and used as progress range | 2 read tags on 3 archives -> "in 6 archive(s)", progress never reaches max | count archives having any source tag | L |
| GM-19 | taggerwindow.py:2043-2048 `open_auto_tag_match_window` | `auto_tagged_archives[m.original_path]` is built from the *current* selection | selection changed / archive removed while auto-tag ran -> `KeyError`, match window never opens | keep archive references in the job result, not the UI selection | M |
| GM-20 | optionalmsgdialog.py:81-83 (caller taggerwindow.py:2269) | caller-supplied `check_text` is replaced by a fixed text | version notice checkbox reads "Don't show this message again" but only suppresses this version | honour the caller's text (12) | L |
| GM-21 | fileselectionlist.py:199 `add_path_list` | progress dialog created only when `len(filelist) < 3` (inverted) | adding a folder with 5000 files shows no progress and cannot be cancelled | background scan with progress + cancel (3.2) | M |
| GM-22 | fileselectionlist.py:236-240 `add_path_list` | early `return` when nothing was added skips `setSortingEnabled(True)` | open a non-comic file -> sorting stays disabled until the next successful add | `try/finally` restore (port has no such state) | L |
| GM-23 | fileselectionlist.py:~142 `remove_selection` | after removing rows the current archive always jumps to row 0 | remove an unrelated row -> the form switches to the first file (no dirty check when current row is 0, handler called with prev=None) | keep the current archive if it was not removed; else select the neighbour with a dirty check (3.3) | M |
| GM-24 | fileselectionlist.py:436 `current_item_changed_cb` | `setCurrentIndex(prev)` passes a `QTableWidgetItem` where a `QModelIndex` is required -> `TypeError`; handler stays disconnected | dirty form, click another row, Cancel -> exception; later row changes no longer load archives | restore the previous current row explicitly (3.4) | H |
| GM-25 | ui/customwidgets.py:447 `CheckableOrderComboBox` | `dropdownClosed` emitted on every popup close even without changes | opening/closing the read-tag dropdown with a dirty form asks "Change Read Tags" and reloads the archive | raise `OnChanged` only when the ordered list differs (9.1) | L |
| GM-27 | coverimagewidget.py:136, 142 `increment_image`/`decrement_image` | wrap uses equality only | `imageIndex` beyond `imageCount` (count changed underneath) never wraps -> out-of-range page requests | `>=` / `< 0` checks, clamp (4.3) | L |
| GM-28 | coverimagewidget.py `PageLoader.run` / `load_page` (~:258) | empty page data emits nothing | broken page -> the previously shown image stays visible as if it were this page | show the default "no cover" image on failure (4.3) | L |
| GM-29 | coverimagewidget.py:258 `load_page` | concurrent `PageLoader` threads call `ca.get_page` on the same archive | fast navigation, or cover + page editor + browser at once -> concurrent reads on non-thread-safe readers (corrupt data / exceptions) | one `SemaphoreSlim` per open archive (4.3, KI-REQ-12) | M |
| GM-30 | pagelisteditor.py:99 (and :96, :101-102) | page-type shortcut Alt+S collides with "Search Online" Alt+S | Alt+S on the Pages tab -> ambiguous shortcut, one or neither action fires | page-type hotkeys only while the page list has focus (5.2) | L |
| GM-31 | pagelisteditor.py:376-377 `list_entry_text` | membership tested case-insensitively but `PageType(page.type)` is case-sensitive | page type "frontcover" set without `PageMetadata.set_type` normalisation -> `ValueError` while building the list (medium confidence: readers normally go through `set_type`) | case-insensitive lookup (5.3) | M |
| GM-32 | pagelisteditor.py:268-275 `change_page` | no guard for `currentRow() == -1` | selection cleared / list emptied -> `AttributeError` on `None.data` | guard empty selection | L |
| GM-33 | pagelisteditor.py:261-266 `change_page_type` | change applied only if the *current* page's type differs | select pages 1-5 where the current page is already "Story", choose Story -> pages 2-5 unchanged | apply to all selected pages unconditionally (5.4) | M |
| GM-34 | pagelisteditor.py:200-212 `set_selection` | `indexes[-1]` on an empty list | press ^/v with no selection -> `IndexError` | empty-selection guard (5.4) | L |
| GM-35 | pagelisteditor.py:153-159 `identify_scanner_page` | uses list *row* `idx` instead of the page whose `archive_index == idx` | pages reordered -> the wrong page is marked Deleted | look up by `archive_index` (5.3) | M |
| GM-36 | pagelisteditor.py:153-165 `identify_scanner_page` | does not emit `modified` | scanner page marked Deleted, user switches file -> no dirty prompt, change lost | raise `OnModified` | M |
| GM-37 | taggerwindow.py:758-760 `update_ui_for_archive` | page browser gets the new archive before its `metadata` is replaced | page browser open, load another archive -> first page resolved with the previous archive's page order | assign metadata first / use the live page list (6) | L |
| GM-38 | crediteditorwindow.py:113 `get_credit` | `currentData() or currentText()` prefers stale item data over typed text | pick "English", then type "German" -> saved as "en" | resolve from the typed text when it differs from the selected item's text (7) | L |
| GM-39 | taggerwindow.py:1521-1546 `_credit_added` + comicapi/genericmetadata.py:456 `add_credit` | "Duplicate" choice is undone because `add_credit` merges same person+role on save | user chooses Duplicate -> after save/reload only one credit exists | offer Merge / Cancel only (7) | L |
| GM-40 | applicationlogwindow.py:41, 63 | leftover debug "Test Me" button writing fake records; unbounded log buffer | user clicks "Test Me" -> fake ERROR "foobar" in the log; long sessions grow memory | no test button; ring buffer (10.2) | L |
| GM-41 | taggerwindow.py:1159-1161 `_load_single_file`, :739-746 `dropEvent` (new) | `add_path_item` returns row -1 for non-comics; `selectRow(-1)` is a silent no-op | "Open Folder as a Comic" on a folder without images, or Ctrl-drop of a text file -> nothing happens, no message | show "doesn't seem to be a comic archive" (2.5) | L |
| GM-42 | taggerwindow.py:2085-2104 `closeEvent` (new) | runtime state (dialog flags, prompt_on_save, last folder, blur, read/write tags, sort) saved only on clean window close | app crashes or is killed -> all such changes since start are lost (high confidence: only `closeEvent` and `SettingsWindow` call `save_file` in the GUI) | persist per-user state immediately, debounced (2.7) | L |
