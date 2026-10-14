# 01 – Metadata model, merge semantics and tag formats (ComicRack ComicInfo.xml)

Area key: `metadata`
Reference sources (relative to `reference/comictagger`):

| File | Lines | Content |
|---|---|---|
| `comicapi/genericmetadata.py` | 906 | Internal metadata model (`GenericMetadata`, `Credit`, `PageMetadata`, `PageType`, `ComicSeries`, `MetadataOrigin`, `ImageHash`, `FileHash`, `REMOVE`, `md_test` fixture) |
| `comicapi/merge.py` | 57 | Merge modes (`Mode.OVERLAY`, `Mode.ADD_MISSING`) and the attribute/list merge functions |
| `comicapi/tags/tag.py` | 126 | `Tag` – the plugin base class for a metadata ("tag") format |
| `comicapi/tags/__init__.py` | 5 | re-exports `Tag` |
| `comicapi/tags/comicrack.py` | 416 | `ComicRack` – read/write `ComicInfo.xml` (tag id `cr`) |
| `comicapi/__init__.py` | 3 | only `__author__ = "dromanin"` – nothing to port |
| `comictaggerlib/md.py` | 62 | `prepare_metadata()` (merge online data into existing tags, write the "Tagged with ComicTagger" note) and `read_selected_tags()` |

Related tests: `tests/genericmetadata_test.py`, `tests/tags_test.py`, `tests/comicarchive_test.py` (`test_read_tags`, `test_write_cr`, `test_page_type_*`), `tests/ctsettings_test.py`, `tests/utils_test.py` (`combine_notes`, `xlate*`), fixtures in `testing/comicdata.py` and `tests/conftest.py`, sample archive `testing/data/Cory Doctorow's Futuristic Tales of the Here and Now #001 - Anda's Game (2007).cbz`.

Extracted test vectors: `docs/spec/testdata/metadata-*.json` (see section 12).

Helper functions from `comicapi/utils.py` (`xlate`, `xlate_int`, `xlate_float`, `split`, `split_urls`, `norm_fold`, `combine_notes`, `get_publisher`, `ImprintDict`) and `comicapi/_url.py` (`Url`, `parse_url`) are owned by the utils spec, but their exact behaviour is restated in section 8 because the metadata/ComicInfo behaviour depends on them byte-for-byte.

---

## 1. Architecture overview

```
 Tag plugins (comicapi.tags entry point group)            Talkers (online sources)
   cr  -> ComicRack  (ComicInfo.xml inside archive)          comicvine, …
        |  read_tags(archiver) -> GenericMetadata               | -> GenericMetadata
        |  write_tags(md, archiver)                             v
        v                                               md.prepare_metadata(existing, new, config)
 ComicArchive.read_tags(tag_id)                                 = existing.copy().overlay(new, mode, merge_lists)
   -> tag.read_tags + md.apply_default_page_list(page names)      + notes + fix_publisher + cleanup_html
 md.read_selected_tags(tag_ids, ca, mode, merge_lists)
   -> overlays the metadata of several tag formats in order
 ComicArchive.write_tags(md, tag_id)
   -> apply_archive_info_to_metadata(md, calc_page_sizes=True, detect_double_page=True)
   -> tag.write_tags(md, archiver)
```

* `GenericMetadata` is the lingua franca: every tag format, every talker, the filename parser, the CLI `-m` metadata string and the GUI all produce/consume it. Conversions are lossy by design.
* A **tag format** ("tags", formerly "metadata style") is identified by a short id (`"cr"`). Only one format ships in this repo (ComicRack). Others exist as external plugins – see section 9.
* Merging is always done through `GenericMetadata.overlay(new_md, mode, merge_lists)`.

---

## 2. Data model (`comicapi/genericmetadata.py`)

### 2.1 Module-level sentinel `REMOVE`

```python
REMOVE = object()
```
A unique sentinel. When an attribute of the *new* metadata passed to `overlay()` is `REMOVE`, the corresponding attribute of the target is cleared (scalar → `None`; list/set → emptied in place). It is produced by the CLI metadata-string parser (`comictaggerlib/ctsettings/types.py:143`, e.g. `-m "year:"` means "remove year"). It never appears in data read from files or talkers.

**C# port:** do not use an `object` sentinel inside typed properties. Recommended: a separate "patch" type, e.g. `MetadataPatch` with `Optional<T>`-style tri-state per field (`Unset` / `Remove` / `Value(T)`), or keep `GenericMetadata` and add a `HashSet<string> RemovedFields` (field names) that `Overlay` consults before applying a field. Behaviour must match the table in 3.5.

### 2.2 `Credit` (dataclass)

| Field | Type | Default | Notes |
|---|---|---|---|
| `person` | `str` | `""` | display name |
| `role` | `str` | `""` | free text role (e.g. `"Writer"`, `"penciller"`, `"Cover"`) – not normalised |
| `primary` | `bool` | `False` | primary creator for that role |
| `language` | `str` | `""` | "Should be ISO 639 language code" (comment) |

`__str__`: `f"{role}: {person}{lang}"` where `role` part is `f"{self.role}: "` only if `self.role` is truthy (non-empty), and `lang` is `f" [{self.language}]"` only if language is non-empty. Examples: `Credit("A","Writer")` → `"Writer: A"`; `Credit("A","")` → `"A"`; `Credit("A","Writer",language="en")` → `"Writer: A [en]"`. `primary` is **not** part of the string (important: it is the dedupe key in `merge_lists`, see 4.2).

Equality (dataclass): all four fields compared (case-sensitive). Mutable, unhashable.

C#: `public sealed class Credit { string Person=""; string Role=""; bool Primary; string Language=""; }` with value equality (record class is fine but must stay mutable because `add_credit` mutates `Primary` of an existing element – or rewrite add_credit to replace the element).

### 2.3 `PageType` (StrEnum)

Values are identical to the names (CIX/ComicInfo `ComicPageType` enumeration), in this order:

```
FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted
```

`merge.StrEnum` = `comicapi.utils.StrEnum`: a `str` subclass enum; members compare equal to their plain string value (`PageType.FrontCover == "FrontCover"` is `True`, case-sensitive). `_missing_` makes `PageType("frontcover")` resolve case-insensitively (casefold) to the member, returning `None`→`ValueError` for unknown values. `str(member)` is the value.

C#: `public static class PageType { public const string FrontCover = "FrontCover"; … }` plus `static readonly string[] All` in the order above, and a helper `TryCanonicalize(string, out string)` (case-insensitive, `StringComparer.OrdinalIgnoreCase` is adequate for these ASCII names). Keep `PageMetadata.Type` a **string**, because unknown types read from files must round-trip verbatim.

### 2.4 `PageMetadata` (dataclass with custom `__eq__`/`__lt__`)

| Field | Type | Default | Meaning (as used by ComicTagger) |
|---|---|---|---|
| `filename` | `str` | required | file name of the image inside the archive (from the archive page list, *not* stored in ComicInfo) |
| `type` | `str` | required | page type string; normally a `PageType` value, `""` = unset; may hold unknown strings |
| `bookmark` | `str` | required | bookmark text, `""` = none |
| `display_index` | `int` | required | position of the page in reading order (0-based) |
| `archive_index` | `int` | required | index of the image in the archive's sorted image list (0-based) – used to fetch the image (`ca.get_page(archive_index)`) |
| `double_page` | `bool \| None` | `None` | `None` = unknown |
| `byte_size` | `int \| None` | `None` | size in bytes of the image file |
| `height` | `int \| None` | `None` | pixel height |
| `width` | `int \| None` | `None` | pixel width |

Methods:

* `set_type(value: str)`: `values = {x.casefold(): x for x in PageType}`; `self.type = values.get(value.casefold(), value)`. I.e. canonicalise case for known types; unknown strings are stored unchanged (no trimming).
* `is_double_page() -> bool`: `w = width or 0; h = height or 0; return double_page or (w >= h and w > 0 and h > 0)`. Note: an explicit `double_page=False` does **not** win over the dimension heuristic (Python `False or X` → `X`); square images (`w == h`) count as double pages.
* `__lt__(other)`: `False` if `other` is not a `PageMetadata`; else `archive_index < other.archive_index`. Used by `sorted()` in `apply_default_page_list`.
* `__eq__(other)`: `False` if not a `PageMetadata`; else **only** `archive_index == other.archive_index`. All other fields are ignored! Consequence: `GenericMetadata.__eq__` (dataclass, compares field tuples) considers two metadata objects equal if their page lists have the same length and the same archive indices, regardless of type/bookmark/size. The upstream tests rely on this (e.g. `test_read_tags` compares a read result containing pages without `filename` against a fixture with filenames).
  * C# port: implement **full structural equality** for `PageMetadata` in tests (via a comparer) and do not reproduce the archive-index-only equality in domain code. If you need "same page" semantics, use an explicit `SamePage(a,b)` helper.
* `_get_clean_metadata(*attributes)`: returns a new `PageMetadata` where each of `filename`, `type`, `bookmark`, `display_index`, `archive_index`, `double_page`, `byte_size`, `height`, `width` is copied if its **exact field name** is in `attributes`, else set to the default (`""`, `""`, `""`, `0`, `0`, `None`×4). Test-only helper (see 3.4).

### 2.5 `ComicSeries` (dataclass) – search result for a series (used by talkers / GUI, defined here)

| Field | Type | Default |
|---|---|---|
| `id` | `str` | required |
| `name` | `str` | required |
| `aliases` | `set[str]` | required |
| `count_of_issues` | `int \| None` | required |
| `count_of_volumes` | `int \| None` | required |
| `description` | `str` | required |
| `image_url` | `str` | required |
| `publisher` | `str` | required |
| `start_year` | `int \| None` | required |
| `format` | `str \| None` | required |
| `web_links` | `list[Url]` | `[]` |

`copy()` → `copy.deepcopy(self)`.

### 2.6 `MetadataOrigin` (NamedTuple)

`(id: str, name: str)`; `__str__` → `name`. Example: `MetadataOrigin("comicvine", "Comic Vine")`. Immutable value type → C# `public sealed record MetadataOrigin(string Id, string Name) { public override string ToString() => Name; }`.

Pitfall: it is a tuple, therefore "non-empty" for Python truthiness/`len()` even when both strings are empty. `merge.overlay` treats it as a Collection of length 2 → always "non-empty" (a `MetadataOrigin("","")` overwrites a real origin).

### 2.7 `ImageHash` (NamedTuple)

`(Hash: int, Kind: str, URL: str)`. Docstring: "A valid ImageHash requires at a minimum a Hash and Kind or a URL. If only a URL is given, it will be used for cover matching otherwise Hash is used. The URL is also required for the GUI to display covers. Available Kind's are "ahash" and "phash"". Talkers set e.g. `ImageHash(URL=super_url, Hash=0, Kind="")`. `Hash` is an unsigned 64-bit perceptual hash → C# `ulong` (Python int is unbounded; values in tests e.g. `212201432349720`). C#: `record ImageHash(ulong Hash, string Kind, string Url)`.

### 2.8 `FileHash` (NamedTuple)

`(name: str, hash: str)`.

* `__str__` → `name + ":" + hash` (e.g. `"sha256:abc"`).
* `parse(string)` (classmethod): `name, _, parsed_hash = string.partition(":")` (split at the **first** colon; if no colon: `name = string`, `parsed_hash = ""`). If `name in hashlib.algorithms_available` → `FileHash(name, parsed_hash)`; else `FileHash("", "")`. Comparison is **case-sensitive** and the set is platform dependent (OpenSSL build). On CPython 3.13/Windows it is: `blake2b, blake2s, md5, md5-sha1, ripemd160, sha1, sha224, sha256, sha384, sha3_224, sha3_256, sha3_384, sha3_512, sha512, sha512_224, sha512_256, shake_128, shake_256, sm3`.
* `__bool__` → `all(self)` → `True` only if both `name` and `hash` are non-empty.

C# port: fixed allow-list (use the list above, compare ordinal case-sensitive to stay compatible; additionally accept the same names case-insensitively only if you also normalise to lowercase on output). Vectors: `testdata/metadata-filehash.json`.

### 2.9 `GenericMetadata` (dataclass)

Class-level constant tuples (role synonym lists, all lowercase, used with `casefold()` comparisons):

```python
writer_synonyms     = ("writer", "plotter", "scripter", "script")
penciller_synonyms  = ("artist", "penciller", "penciler", "breakdowns", "pencils", "painting")
inker_synonyms      = ("inker", "artist", "finishes", "inks", "painting")
colorist_synonyms   = ("colorist", "colourist", "colorer", "colourer", "colors", "painting")
letterer_synonyms   = ("letterer", "letters")
cover_synonyms      = ("cover", "covers", "coverartist", "cover artist")
editor_synonyms     = ("editor", "edits", "editing")
translator_synonyms = ("translator", "translation")
```
Note the overlaps: `artist` → penciller **and** inker; `painting` → penciller, inker **and** colorist.

Instance fields in declaration order (this order matters for `__eq__`, `__str__` is separate):

| # | Field | Python type | Default | Semantics / used by ComicInfo element |
|---|---|---|---|---|
| 1 | `is_empty` | `bool` (property, see 3.1) | – | computed |
| 2 | `data_origin` | `MetadataOrigin \| None` | `None` | which source produced the data (talker id + display name) |
| 3 | `issue_id` | `str \| None` | `None` | talker issue id |
| 4 | `series_id` | `str \| None` | `None` | talker series id |
| 5 | `original_hash` | `FileHash \| None` | `None` | hash of the archive file before first tagging; CR stores as `sum:<name>:<hash>` in `ScanInformation` |
| 6 | `series` | `str \| None` | `None` | `Series` |
| 7 | `series_aliases` | `set[str]` | `set()` | – |
| 8 | `issue` | `str \| None` | `None` | `Number` (string! e.g. `"1"`, `"½"`, `"1.MU"`) |
| 9 | `issue_count` | `int \| None` | `None` | `Count` |
| 10 | `title` | `str \| None` | `None` | `Title` |
| 11 | `title_aliases` | `set[str]` | `set()` | – |
| 12 | `volume` | `int \| None` | `None` | `Volume` |
| 13 | `volume_count` | `int \| None` | `None` | – |
| 14 | `genres` | `set[str]` | `set()` | `Genre` |
| 15 | `description` | `str \| None` | `None` | `Summary` ("use same way as Summary in CIX") |
| 16 | `notes` | `str \| None` | `None` | `Notes` |
| 17 | `alternate_series` | `str \| None` | `None` | `AlternateSeries` |
| 18 | `alternate_number` | `str \| None` | `None` | `AlternateNumber` |
| 19 | `alternate_count` | `int \| None` | `None` | `AlternateCount` |
| 20 | `story_arcs` | `list[str]` | `[]` | `StoryArc` |
| 21 | `series_groups` | `list[str]` | `[]` | `SeriesGroup` |
| 22 | `gtin` | `str \| None` | `None` | ISBN/EAN (not written by CR) |
| 23 | `publisher` | `str \| None` | `None` | `Publisher` |
| 24 | `imprint` | `str \| None` | `None` | `Imprint` |
| 25 | `day` | `int \| None` | `None` | `Day` |
| 26 | `month` | `int \| None` | `None` | `Month` |
| 27 | `year` | `int \| None` | `None` | `Year` |
| 28 | `language` | `str \| None` | `None` | `LanguageISO` ("2 letter iso code") |
| 29 | `country` | `str \| None` | `None` | – |
| 30 | `web_links` | `list[Url]` | `[]` | `Web` (space separated) |
| 31 | `format` | `str \| None` | `None` | `Format` |
| 32 | `manga` | `str \| None` | `None` | `Manga` (free string; CIX values `Unknown`, `No`, `Yes`, `YesAndRightToLeft`) |
| 33 | `black_and_white` | `bool \| None` | `None` | `BlackAndWhite` |
| 34 | `maturity_rating` | `str \| None` | `None` | `AgeRating` |
| 35 | `critical_rating` | `float \| None` | `None` | `CommunityRating` ("rating in CBL; CommunityRating in CIX") |
| 36 | `scan_info` | `str \| None` | `None` | `ScanInformation` |
| 37 | `tags` | `set[str]` | `set()` | – (not written by CR) |
| 38 | `pages` | `list[PageMetadata]` | `[]` | `Pages/Page` |
| 39 | `page_count` | `int \| None` | `None` | `PageCount` |
| 40 | `characters` | `set[str]` | `set()` | `Characters` |
| 41 | `teams` | `set[str]` | `set()` | `Teams` |
| 42 | `locations` | `set[str]` | `set()` | `Locations` |
| 43 | `credits` | `list[Credit]` | `[]` | `Writer`, `Penciller`, `Inker`, `Colorist`, `Letterer`, `CoverArtist`, `Editor` |
| 44 | `price` | `float \| None` | `None` | CoMet only |
| 45 | `is_version_of` | `str \| None` | `None` | CoMet only |
| 46 | `rights` | `str \| None` | `None` | CoMet only |
| 47 | `identifier` | `str \| None` | `None` | CoMet only |
| 48 | `last_mark` | `str \| None` | `None` | CoMet only |
| 49 | `_cover_image` | `ImageHash \| None` | `None` | cover URL/hash from talker; "not generally part of the metadata" (never written to tags) |
| 50 | `_alternate_images` | `list[ImageHash]` | `[]` | alternate cover URLs/hashes from talker |

C# type recommendations:

* Strings: `string?` (null = unset). Keep the distinction `null` vs `""` where Python does (e.g. `fix_publisher` can produce `imprint == ""`), but treat both as "empty" in `IsEmpty` and in `Overlay` (see 3.5).
* Ints: `int?`; `critical_rating`/`price`: `decimal?` is acceptable but `double?` matches Python and `str(float)` formatting (see 6.6 for output formatting).
* Sets of strings: use an **insertion-ordered** set (e.g. a small `OrderedSet<string>` wrapper around `List<string>` + `HashSet<string>` with `StringComparer.Ordinal`). Python sets are unordered and their iteration order changes per process (string hash randomisation) – this is the source of a churn bug (B-14). Ordinal (case-sensitive) set semantics must be kept: `{"Batman","batman"}` is two elements.
* `web_links`: `List<Uri>` is *not* a drop-in replacement (Python `Url` normalisation differs, and invalid URLs are tolerated). Recommended: `List<string>` holding the normalised URL text produced by a port of `parse_url(...).url`, or a small `WebLink` record (`Text`, `Uri? Parsed`).
* `pages`: `List<PageMetadata>`; `credits`: `List<Credit>`.

---

## 3. `GenericMetadata` behaviour

### 3.1 `is_empty` (property)

```python
@property
def is_empty(self) -> bool:
    for key, value in self.__dict__.items():
        if value and key != "is_empty":
            return False
    return True

@is_empty.setter
def is_empty(self, value: bool) -> None: ...   # no-op!
```

* The metadata is empty iff **every** instance attribute is Python-falsy. Falsy values: `None`, `""`, `0`, `0.0`, `False`, empty set/list. Therefore `GenericMetadata(day=0)`, `GenericMetadata(black_and_white=False)`, `GenericMetadata(critical_rating=0.0)` are **empty**; `GenericMetadata(issue="0")` is not (non-empty string). NamedTuples (`MetadataOrigin`, `FileHash`, `ImageHash`) and `Url` are always truthy (non-empty tuples), even `FileHash("","")`.
* The setter is a no-op. Every `md.is_empty = False` in the code base (e.g. `comicrack.py:345,403`, `comicarchive.py:metadata_from_filename`) has **no effect**. Because the dataclass field `is_empty: bool = True` is shadowed by the property, the dataclass default for the `is_empty` init parameter is the *property object* and `GenericMetadata(is_empty=False)` is silently ignored as well.
* `replace(is_empty=False)` writes `"is_empty": False` into `__dict__` (ignored by the property and skipped by the loop).
* Consequence: a ComicInfo.xml that contains no recognised data (e.g. `<ComicInfo/>` or only unknown elements) yields an **empty** `GenericMetadata` from `ComicRack.read_tags` (before page list application). See B-09 for the consequences.

C#: `public bool IsEmpty => …` computed over all fields with the same falsy rules (null/""/0/0.0/false/empty collection). Do not provide a setter. Vectors: `testdata/metadata-is-empty.json`.

### 3.2 `copy()` / `replace(**kwargs)`

* `copy()` → `copy.deepcopy(self)` (all nested lists/sets/Credits/Pages are cloned).
* `replace(**kwargs)` → deep copy, then `tmp.__dict__.update(kwargs)`. No validation: unknown names silently create new attributes; values from `kwargs` are **not** copied (aliasing).
* C#: `Clone()` implementing a full deep copy (new collections, cloned `Credit` and `PageMetadata` objects). Use object initialisers / `with`-like helpers instead of `replace`.

### 3.3 `__eq__`

Dataclass-generated: compares the tuple of all fields in declaration order (`is_empty` included, via the property). Combined with `PageMetadata.__eq__` (archive index only) and `Url` (tuple equality) – see 2.4.

### 3.4 `_get_clean_metadata(*attributes)` (test helper)

Used only by `tests/tags_test.py` to reduce metadata to what a tag format supports before comparing. Algorithm:

```
new_md = GenericMetadata()
list_handled = []
for attr in sorted(attributes):                       # lexicographic order
    if "." in attr:                                   # e.g. "pages.type", "credits.person"
        lst, _, name = attr.partition(".")
        if lst in list_handled: continue
        old_value = getattr(self, lst); new_value = getattr(new_md, lst)
        if old_value:
            if hasattr(old_value[0], "_get_clean_metadata"):          # PageMetadata
                list_attributes = [x.removeprefix(lst + ".") for x in attributes if x.startswith(lst)]
                for x in old_value: new_value.append(x._get_clean_metadata(*list_attributes))
                list_handled.append(lst); continue
            if not new_value:                                         # e.g. Credit
                for x in old_value: new_value.append(x.__class__())
            for i, x in enumerate(old_value):
                if isinstance(x, dict):
                    if name in x: new_value[i][name] = x[name]
                else:
                    setattr(new_value[i], name, getattr(x, name))
    else:
        old_value = getattr(self, attr)
        if isinstance(old_value, list): continue                      # lists are only copied via "x.y" entries
        setattr(new_md, attr, old_value)                              # NOT a copy (sets are shared)
return new_md
```

Observations (affect the reliability of the upstream round-trip test, not production):
* list-typed fields without dotted entries (`story_arcs`, `series_groups`, `web_links`) are **never copied** → the upstream round-trip test never verifies them;
* `"pages.image_index"` and `"pages.size"` (names used in `supported_attributes`) do not match the field names `archive_index`/`display_index`/`byte_size`, so these fields are reset to `0`/`None` – the test cannot detect page index bugs;
* the base `Tag.supported_attributes` contains `"web_link"` (typo); calling `_get_clean_metadata` with it raises `AttributeError`.

C#: not needed in production. For tests, write explicit per-format comparers instead.

### 3.5 `overlay(new_md, mode=Mode.OVERLAY, merge_lists=False)` – THE merge algorithm

Mutates `self`. Steps:

```
attribute_merge = merge.attribute[mode]       # see 4.1
list_merge      = merge.lists[mode]           # see 4.1

assign(old, new):       if new is REMOVE: return None
                        return attribute_merge(old, new)
assign_list(old, new):  if new is REMOVE: old.clear(); return old      # in-place clear
                        if merge_lists: return list_merge(old, new)
                        else:           return assign(old, new)
```

`if not new_md.is_empty: self.is_empty = False` – no-op (setter).

Then, in this exact order (the order matters only for credits/pages and for logging; results are per-field independent):

| Field | Merge function |
|---|---|
| `data_origin`, `issue_id`, `series_id`, `original_hash` | `assign` |
| `series` | `assign` |
| `series_aliases` | `assign_list` |
| `issue`, `issue_count`, `title` | `assign` |
| `title_aliases` | `assign_list` |
| `volume`, `volume_count` | `assign` |
| `genres` | `assign_list` |
| `description`, `notes`, `alternate_series`, `alternate_number`, `alternate_count` | `assign` |
| `story_arcs`, `series_groups` | `assign_list` |
| `gtin`, `publisher`, `imprint`, `day`, `month`, `year`, `language`, `country` | `assign` |
| `web_links` | `assign_list` |
| `format`, `manga`, `black_and_white`, `maturity_rating`, `critical_rating`, `scan_info` | `assign` |
| `tags`, `characters`, `teams`, `locations` | `assign_list` |
| `credits` | special (below) |
| `price`, `is_version_of`, `rights`, `identifier`, `last_mark`, `_cover_image` | `assign` |
| `_alternate_images` | `assign_list` |
| `pages` | `assign` – **never list-merged** ("if we did merge we would end up with duplicate pages") |
| `page_count` | `assign` |

Credits:
```python
tmp_credits = self.credits
self.credits = []
for c in assign_list(tmp_credits, new_md.credits):
    self.add_credit(c)          # drops person=="" and de-duplicates (see 3.8)
```
So even without list merging, credits are always re-normalised through `add_credit` (empty persons removed, duplicates by (person, role) collapsed). Note the `REMOVE` case: `tmp_credits.clear()` then iterate the (now empty) list → credits become `[]`.

**Resulting semantics** (verify with `testdata/metadata-overlay.json`, `metadata-merge-attribute.json`, `metadata-merge-lists.json`):

| mode | merge_lists | scalar field | collection field |
|---|---|---|---|
| OVERLAY (default) | False | new wins unless new is `None` or an *empty Collection* (`""`, empty set/list). **`0`, `0.0`, `False` from new DO overwrite.** | new collection replaces old entirely if new is non-empty; else old kept |
| OVERLAY | True | same as above | `merge_lists(old, new)` – union, deduped by `norm_fold(str(item))`, **new item's spelling wins** on collision |
| ADD_MISSING | False | old kept unless old is `None` or empty Collection; then new | old kept if non-empty, else new |
| ADD_MISSING | True | same as above | `merge_lists(new, old)` – union, **old item's spelling wins** on collision; for lists the order is new-first then old-only (see B-12) |

Notes:
* Strings are Collections in Python: `""` never overwrites. Whitespace-only strings (`" "`) **do** overwrite (non-empty).
* `REMOVE` always clears regardless of mode.
* Aliasing: when the new value is taken, the very same object (set/list/Credit/PageMetadata) from `new_md` is stored in `self` – no copy (B-11). The port must deep-copy values taken from `new_md`.
* `pages` in OVERLAY replace the whole page list if `new_md.pages` is non-empty.

Upstream fixtures (from `testing/comicdata.py`) – all present in `testdata/metadata-overlay.json`:
1. `md_test.overlay(GenericMetadata(series="test", issue="2", title="never"))` == `md_test.replace(series="test", issue="2", title="never")`.
2. `md_test.overlay(GenericMetadata())` == `md_test`.
3. OVERLAY, no list merge: `{series1, tags{test,tags}, credits[test/writer, test/artist(P)]}` + `{title2, tags{testing}, credits[""/writer, test2/inker]}` → `{series1, title2, tags{testing}, credits[test2/inker]}` (new list replaces; empty-person credit dropped).
4. ADD_MISSING + merge lists (`metadata_add`): old `{series=test,title=test,issue=1,volume_count=1,page_count=3,day=3,genres{test,test2},story_arcs[arc],credits[test/writer, test/artist(P)]}` + new `{series=test2,title="",issue_count=2,page_count=2,day=0,genres{fake},characters{bob,fred},scan_info=nothing,credits[Bob/writer, test/artist(P)]}` → `{series=test,title=test,issue=1,issue_count=2,volume_count=1,day=3,page_count=3,genres{fake,test,test2},story_arcs[arc],characters{bob,fred},scan_info=nothing,credits[Bob/writer, test/artist(P), test/writer]}`.
5. OVERLAY + merge lists (`metadata_combine`): same inputs (with identical `web_links`) → `series=test2, title=test, day=0 (0 overwrites 3!), page_count=2, genres{fake,test,test2}, web_links` deduped to one.
6. `characters{"Macintosh","Søren Kierkegaard","Barry"}` + `{"MacIntosh","Soren Kierkegaard"}` → `{"MacIntosh","Soren Kierkegaard","Søren Kierkegaard","Barry"}` – `norm_fold` uses NFKD + casefold, and NFKD does **not** strip the slash of `ø` (ø has no decomposition), so "Søren" ≠ "Soren"; `Macintosh`/`MacIntosh` collide and the new spelling wins.
7. `story_arcs ["arc 1","arc2","arc 3"]` + `["Arc 1","Arc2"]` → `["Arc 1","Arc2","arc 3"]` (position of old kept, value replaced by new spelling).

### 3.6 `apply_default_page_list(page_list: Sequence[str])`

"apply a default page list, with the first page marked as the cover". `page_list` is the archive's sorted image filename list (`ComicArchive.get_page_name_list()`).

```
pages = {p.archive_index: p for p in self.pages}       # later duplicates win
cover_set = False
for i, filename in enumerate(page_list):
    page = pages.get(i, PageMetadata(archive_index=i, display_index=i, filename="", type="", bookmark=""))
    page.filename = filename                            # mutates existing objects
    pages[i] = page
    cover_set = page.type == PageType.FrontCover or cover_set     # case-sensitive compare
self.pages = sorted(pages.values())                    # by archive_index (stable)
self.page_count = len(self.pages)
if self.page_count != len(page_list):
    logger.warning("Wrong count of pages: expected %d got %d", len(self.pages), len(page_list))   # args swapped
if not cover_set:
    first_page = self.get_archive_page_index(0)        # archive index of display position 0
    self.pages[first_page].type = PageType.FrontCover  # uses archive index as LIST POSITION
```

Behaviour details:
* Existing page entries whose `archive_index` is ≥ `len(page_list)` are **kept** (with whatever filename they had, `""` for CR) and counted in `page_count` (B-06).
* Only pages within `page_list` are inspected for an existing FrontCover.
* If no FrontCover: the page at display position 0 becomes `FrontCover`; this mutates metadata on every read (`ComicArchive.read_tags` calls this), so files without a cover marker get `Type="FrontCover"` written on next save. This is intended.
* Empty `page_list` and no pages → `IndexError` (B-05).
* Called by: `ComicArchive.read_tags` (after a successful tag read), `ComicArchive.apply_archive_info_to_metadata` (before every write), CLI (`cli.py:251`), GUI (`taggerwindow.py:754`), tests.

Vectors: `testdata/metadata-pages.json` (`kind: apply_default_page_list`).

### 3.7 `get_archive_page_index(pagenum)` / `get_cover_page_index_list()`

```python
def get_archive_page_index(self, pagenum: int) -> int:
    if pagenum < len(self.pages):
        return int(sorted(self.pages, key=lambda p: p.display_index)[pagenum].archive_index)
    return 0
```
"convert the displayed page number to the page index of the file in the archive". Out of range → `0`. Negative `pagenum` uses Python negative indexing (`-1` → last page in display order) – C# must special-case (recommend: `pagenum < 0` → 0).

```python
def get_cover_page_index_list(self) -> list[int]:
    if not self.pages: return [0]
    coverlist = [p.archive_index for p in self.pages if p.type == PageType.FrontCover]   # in list order
    if not coverlist: coverlist.append(self.get_archive_page_index(0))
    return coverlist
```
Returns **archive indices** (list order of `self.pages`, which is archive order after `apply_default_page_list`). Type compare is exact/case-sensitive (`"frontcover"` assigned directly would not match; `set_type` canonicalises when reading CR). Users: GUI cover display (`[0]`), `issueidentifier.py:407-416` (which then wrongly passes the archive index through `get_archive_page_index` again – note for the identifier spec), `quick_tag.py:340`, autotag progress window.

### 3.8 `add_credit(person | Credit, role=None, primary=False, language="")`

```
credit = person if isinstance(person, Credit) else Credit(person=person, role=role, primary=primary, language=language)
        (assert role is not None for the string overload)
if credit.role is None: raise TypeError("GenericMetadata.add_credit takes either a Credit object or a person name and role")
if credit.person == "": return                      # only exact empty string is dropped; " " is kept
person = norm_fold(credit.person); role = norm_fold(credit.role)
for c in self.credits:
    if norm_fold(c.person) == person and norm_fold(c.role) == role:
        c.primary = c.primary or primary            # NOTE: uses the *parameter* `primary`, not credit.primary
        found → break
if not found: self.credits.append(credit)           # appends the caller's object (no copy)
```
* Dedupe key = (NFKD+casefold person, NFKD+casefold role). Language is ignored for dedupe; the first credit's language/casing wins.
* Bug B-08: when a `Credit` object is passed, its `primary` flag is ignored on duplicates.
* Vectors: `testdata/metadata-credits.json` (`kind: add_credit`).

### 3.9 `get_primary_credit(role) -> Credit | None`

```python
primary = None
role = role.casefold()
for credit in self.credits:
    if (not primary and credit.role.casefold() == role) or (credit.primary and credit.role.casefold() == role):
        primary = credit
return primary
```
Returns the **last** credit flagged `primary` for that role if any, otherwise the **first** credit with that role. Role compare: `casefold()` only (no NFKD, no trimming, no synonyms – `"penciler"` ≠ `"penciller"`). Used by the file renamer (`filerenamer.py:389`). Upstream vectors: `("writer"|"writeR") → Credit("Dara Naraghi","Writer")`; with two identical `writer` credits → the first. All in `testdata/metadata-credits.json`.

### 3.10 `__str__`

Used for CLI `--print` output. If `is_empty` → `"No metadata"`. Otherwise builds `(tag, value)` pairs via `add_string(tag, val)`:
* if `val` is a `Sequence` (str, list, tuple – note: NamedTuples are Sequences!) or `set`: added only if truthy (non-empty);
* else added if `val is not None` (so `0`/`False` are printed).

Order and value expressions:
```
data_origin            (MetadataOrigin → printed via str() = name)
series
original_hash          (FileHash, a tuple → only if non-empty tuple, always true when set; printed "name:hash")
series_aliases         ",".join(series_aliases)
issue, issue_count, title
title_aliases          ",".join(title_aliases)
publisher, year, month, day, volume, volume_count
genres                 ", ".join(genres)
language, country, critical_rating
alternate_series, alternate_number, alternate_count, imprint
web_links              [str(x) for x in web_links]       → Python list repr, e.g. "['https://…/']"
format, manga, gtin
price, is_version_of, rights, identifier, last_mark
black_and_white        only if truthy (prints "True")
maturity_rating
story_arcs             list repr "['Here and Now']"
series_groups          list repr
scan_info
characters, teams, locations     ", ".join(set)
description, notes
tags                   ", ".join(tags)
credit                 one entry per credit: f"{credit}{' [P]' if primary else ''}"
```
Formatting: `flen = max(len(tag)) + 1`; each line is `"{0: <flen} {1}\n".format(tag + ":", value)` – i.e. `tag:` left-justified to width `flen`, one space, `str(value)`, newline. Floats print Python style (`3.0`). The expected output for `md_test` is in `testdata/metadata-str.json` (also copy in `tests/genericmetadata_test.py::test_str`).

C# port: reproduce the layout; for list fields either reproduce the Python repr (`['a', 'b']` with single quotes, Python's escaping rules) or (recommended, since this is display only) print `a, b` and update the test vector. Sort set contents for determinism.

### 3.11 `fix_publisher()` (auto-imprint)

```
if self.publisher is None: return
if self.imprint is None: self.imprint = ""
imprint, publisher = utils.get_publisher(self.publisher)     # (found_imprint, canonical_publisher)
self.publisher = publisher
if self.imprint.casefold() in publisher.casefold(): self.imprint = None     # SUBSTRING test ("" is always in)
if self.imprint is None or self.imprint == "": self.imprint = imprint       # may set "" (not None)
elif self.imprint.casefold() in imprint.casefold(): self.imprint = imprint  # canonical casing
```
`utils.get_publisher(name)`: iterate `utils.publishers` (dict `publisher → ImprintDict`, insertion order from `comicapi/data/publishers.json` + user additions); for each `pub[name]` → `ImprintDict.__getitem__`: if `name.casefold() == pub.publisher.casefold()` → `("", pub.publisher, True)`; else look up `name.casefold()` in the imprint mapping (keys are lower-cased imprint names/aliases, values = proper imprint name, `""` meaning "alias of the publisher itself"): missing → `("", name, False)`, found → `(value, pub.publisher, True)`. First `True` wins; if none → `("", name)`.

Observed behaviour (probe with `{"Marvel": {"marvel comics": "", "aircel": "Aircel Comics"}, "DC Comics": {"vertigo": "Vertigo"}}`):

| publisher, imprint in | → publisher, imprint out |
|---|---|
| `aircel`, None | `Marvel`, `Aircel Comics` |
| `Marvel`, `Mar` | `Marvel`, `""` (substring bug B-17) |
| `Marvel`, `aircel` | `Marvel`, `aircel` |
| `nothing`, None | `nothing`, `""` |
| `vertigo`, `Black Label` | `DC Comics`, `Black Label` |
| `DC Comics`, `DC` | `DC Comics`, `""` |
| `DC Comics`, None | `DC Comics`, `""` |

Called from `md.prepare_metadata` when `Auto_Tag__auto_imprint` is on, and from the GUI "auto imprint" action. Imprint test vectors from `testing/comicdata.py` (`imprints`, `additional_imprints`) belong to the utils spec.

### 3.12 `md_test` fixture

A fully populated module-level `GenericMetadata` used throughout the tests (Anda's Game, IDW, 24 pages, …). Complete serialisation: `testdata/metadata-fixtures.json` (`name: "md_test"`; also `md_saved` = `md_test` with `data_origin`, `issue_id`, `series_id` = `None`, which is exactly what reading the sample archive's ComicInfo.xml returns). Notable values: `locations = set(utils.split("lonely  cottage ", ","))` = `{"lonely  cottage"}` (inner double space kept), `critical_rating=3.0`, page 0 `FrontCover`, page 23 `Letters` with bookmark `Interview`, page sizes/dimensions per page.

---

## 4. Merge primitives (`comicapi/merge.py`)

### 4.1 `Mode`

```python
class Mode(StrEnum):
    OVERLAY = auto()       # value "overlay"
    ADD_MISSING = auto()   # value "add_missing"
```
`auto()` on this StrEnum yields the lower-cased member name. Lookup by value is case-insensitive (`Mode("OVERLAY")` works, via `_missing_` + casefold). The values are the strings used in settings/CLI (`--tag-merge {overlay,add_missing}`, `--metadata-merge …`, default `overlay` for both; `--tag-merge-lists` and `--metadata-merge-lists` default `True`).

Dispatch tables (`utils.DefaultDict` = dict whose missing-key lookup returns `default(key)`):

```python
attribute = DefaultDict({Mode.OVERLAY: overlay,
                         Mode.ADD_MISSING: lambda old, new: overlay(new, old)},
                        default=lambda x: overlay)
lists     = DefaultDict({Mode.OVERLAY: merge_lists,
                         Mode.ADD_MISSING: lambda old, new: merge_lists(new, old)},
                        default=lambda x: overlay)
```
An unknown mode therefore behaves like plain `overlay` for scalars **and** for lists (no list merge even when `merge_lists=True`).

C#: `public enum MergeMode { Overlay, AddMissing }` + string conversion `"overlay"`/`"add_missing"` (case-insensitive parse; reject unknown values at configuration load instead of silently falling back).

Settings UI help texts (from `settingswindow.ui`, reuse in the web UI):
* Overlay: "Overlays all non-empty values of the new metadata (e.g. Comic Vine) on top of the existing metadata. … existing(Series=the batman, Issue=1, Tags=[batman,joker,robin]) + new(Series=Batman, Publisher=DC Comics, Tags=[mystery,action]) = (Series=Batman, Issue=1, Publisher=DC Comics, Tags=[mystery,action])"
* Add Missing: "Adds any metadata that is missing in the existing metadata but present in the new metadata. … existing(Series=batman, Issue=1, Tags=[batman,joker,robin]) + new(Series=Superman, Issue=10, Publisher=DC Comics, Tags=[mystery,action]) = (Series=batman, Issue=1, Tags=[batman,joker,robin], Publisher=DC Comics)"
* Lists: "Checking the "Merge Lists" check box will enable merging of list items, otherwise it will follow the merge mode … (Tags=[batman,joker,robin]) + (Tags=[mystery,action]) = (Tags=[batman,joker,robin,mystery,action])"

Note the documented example for list merge shows "existing first, then new" order – which the original only honours for OVERLAY (see B-12).

### 4.2 `merge_lists(old, new)`

"Dedupes normalised (NFKD), casefolded values using 'new' values on collisions".

```python
if not new: return old if isinstance(old, set) else list(old)
if not old: return new if isinstance(new, set) else list(new)
new_dict = {norm_fold(str(n)): n for n in new}     # later duplicates inside `new` win
old_dict = {norm_fold(str(c)): c for c in old}
old_dict.update(new_dict)                          # existing keys keep their POSITION but take the NEW value; new keys appended in `new` order
return set(old_dict.values()) if isinstance(old, set) else list(old_dict.values())
```
* Result type follows `old` (set or list).
* Key function is `norm_fold(str(item))`:
  * strings → the string;
  * `Credit` → `"role: person [language]"` (primary ignored) – two credits differing only in `primary` collide and the new one wins;
  * `Url` → its URL text;
  * `ImageHash` → Python repr `ImageHash(Hash=…, Kind='…', URL='…')`.
* Duplicates *within* `old` collapse as well (last one wins, at the first one's position).
* When one side is empty the other is returned **as the same object** for sets (aliasing, see B-11).

Vectors: `testdata/metadata-merge-lists.json` (column `overlay` = `merge_lists(old,new)`; `add_missing_original` = `merge_lists(new,old)`; `add_missing_port` = recommended fix, see B-12).

### 4.3 `overlay(old, new)`

"When the `new` object is not empty, replace `old` with `new`."
```python
if new is None or (isinstance(new, Collection) and len(new) == 0): return old
return new
```
`Collection` includes `str`, `list`, `set`, `dict`, tuples/NamedTuples. Numbers and bools are never "empty". Vectors: `testdata/metadata-merge-attribute.json`.

C# "empty" test for the merge: `value is null || (value is string s && s.Length == 0) || (value is ICollection c && c.Count == 0)`; numbers/bools are never empty. Keep `" "` (whitespace) as non-empty to stay compatible, **and** trim UI input before it reaches the model (web text boxes easily produce whitespace-only values).

### 4.4 `norm_fold(s)` (from utils)

`unicodedata.normalize("NFKD", s).casefold()`. C#: `s.Normalize(NormalizationForm.FormKD)` followed by a **full Unicode case fold** (Unicode `CaseFolding.txt`, statuses C + F). `ToLowerInvariant()`/`ToUpperInvariant()` are *not* equivalent: Python folds `ß`→`ss`, `ς`→`σ`, `ẞ`→`ss`, `İ`→`i̇`, Cherokee small letters to capitals, etc. Vectors exercising this: `Straße`/`STRASSE`, `ﬁre`/`fire` (NFKD), `Café` composed/decomposed, `Søren`/`Soren` (must NOT match – `ø` has no decomposition) in `metadata-merge-lists.json` and `metadata-credits.json`. Implementation advice: generate a static `FrozenDictionary<int, string>` from `CaseFolding.txt` (C+F rows) at build time (source generator or a checked-in generated file) and apply per code point (`Rune` enumeration). Note that Python's `unicodedata` version follows the CPython release (Unicode 15.1 for 3.13); .NET's normalisation tables come from ICU/NLS of the OS on Windows and from ICU on Linux – differences are limited to newly assigned characters and can be ignored.

---

## 5. Tag plugin interface (`comicapi/tags/tag.py`) and registry

### 5.1 `Tag` base class

Class attributes: `enabled: bool = False`, `id: str = ""` (short identifier used in settings, CLI `--tags-read/--tags-write`, and as dictionary key).

`__init__(self, version: str)`: stores `self.version` (application version, passed by `main.py`; default in `load_tag_plugins` is `f"ComicAPI/{version}"`) and `self.supported_attributes`: the set of `GenericMetadata` attribute names (plus dotted sub-attributes) the format can store. The base set lists everything:

```
data_origin, issue_id, series_id, original_hash, series, series_aliases, issue, issue_count, title, title_aliases,
volume, volume_count, genres, description, notes, alternate_series, alternate_number, alternate_count, gtin,
story_arcs, series_groups, publisher, imprint, day, month, year, language, country, web_link, format, manga,
black_and_white, maturity_rating, critical_rating, scan_info, tags, pages, pages.type, pages.bookmark,
pages.double_page, pages.image_index, pages.size, pages.height, pages.width, page_count, characters, teams,
locations, credits, credits.person, credits.role, credits.primary, credits.language, price, is_version_of,
rights, identifier, last_mark
```
(`web_link` is a typo for `web_links`; `pages.image_index`/`pages.size` are GUI widget names, not field names.)

`supported_attributes` is consumed by the GUI (`taggerwindow.py:531,1394,1414`, `pagelisteditor.py:408`, `crediteditorwindow.py:122`) to enable/disable edit widgets for the selected *write* formats; the widget property names equal these strings. The web port should do the same (grey out fields not stored by any selected write format) using corrected names.

Methods – contract ("Should always return …; failures should return …"):

| Method | Returns | Contract |
|---|---|---|
| `supports_credit_role(role: str)` | `bool` | can this role be stored? base: `False` |
| `supports_tags(archive)` | `bool` | can tags be saved in this archive? typically `archive.supports_comment()` or `archive.supports_files()`; failures → `False` |
| `has_tags(archive)` | `bool` | are tags present? failures → `False` |
| `remove_tags(archive)` | `bool` | remove tags; failures → `False` |
| `read_tags(archive)` | `GenericMetadata` | failures → empty `GenericMetadata()` |
| `read_raw_tags(archive)` | `str` | raw text (binary formats: a roughly similar text form); failures → `""` |
| `write_tags(metadata, archive)` | `bool` | failures → `False` |
| `name()` | `str` | display name, e.g. `"Comic Rack"`; failures → `""` |

All methods swallow exceptions by contract – which hides root causes (B-16). The port should return result objects with diagnostics internally and only convert to bool at the UI boundary, always logging the cause.

C# interface proposal:
```csharp
public interface ITagFormat {
    string Id { get; }                 // "cr"
    string DisplayName { get; }        // "Comic Rack"
    bool Enabled { get; }
    IReadOnlySet<string> SupportedAttributes { get; }
    bool SupportsCreditRole(string role);
    bool SupportsTags(IArchive archive);
    bool HasTags(IArchive archive);
    TagReadResult ReadTags(IArchive archive);          // Metadata (never null) + warnings/error
    string ReadRawTags(IArchive archive);
    TagWriteResult WriteTags(GenericMetadata md, IArchive archive);
    TagWriteResult RemoveTags(IArchive archive);
}
```

### 5.2 Registry and archive glue (`comicapi/comicarchive.py`, for context – owned by the archive spec)

* Discovery via the Python entry-point group `comicapi.tags` (setup.cfg: `cr = comicapi.tags.comicrack:ComicRack`) plus "local plugins" from the user plugin directory.
* Builtins = entry points whose module starts with `comicapi`; external plugins override builtins with the same `id` (warning logged); among plugins the last one wins; local plugins override everything.
* Each class is instantiated once with the version string; the global `tags: dict[str, Tag]` maps id → instance (shared → implementations must be stateless/thread-safe; important for a multi-user web server).
* `ComicArchive.read_tags(tag_id)`: returns the cached `self.md[tag_id]` if `load_cache` filled it (**without** page list applied, B-10); else if `tag.enabled and tag.has_tags(archiver)`: `md = tag.read_tags(archiver)`; `md.apply_default_page_list(self.get_page_name_list())`; returns `md` (or an empty `GenericMetadata`). Unknown `tag_id` → `KeyError`.
* `ComicArchive.write_tags(md, tag_id)`: drops the cache entry; returns `False` if disabled; calls `apply_archive_info_to_metadata(md, calc_page_sizes=True, detect_double_page=True, hash_archive=self.hash_archive)`, which **mutates the caller's `md`** (`page_count`, `pages` via `apply_default_page_list`, `original_hash`, page `byte_size/height/width/double_page`), then `tag.write_tags(md, archiver)`.

C# port: register formats through DI (`services.AddSingleton<ITagFormat, ComicRackTagFormat>()`), build an `ITagFormatRegistry` keyed by `Id` (ordinal; reject duplicates at startup). Do not port dynamic Python plugin loading. `WriteTags` must work on a **clone** of the caller's metadata.

