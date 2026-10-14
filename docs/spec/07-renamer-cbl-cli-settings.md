# 07 — File Renamer, CBL Transformer, CLI (batch operations), Settings Model

Area key: `cli`. Reference source: `O:/source/Comicbäcker/reference/comictagger` (ComicTagger, Python).

Covered Python files:

| Python file | Lines | Topic |
|---|---|---|
| `comictaggerlib/filerenamer.py` | 416 | rename template language, `MetadataFormatter`, `FileRenamer`, `get_rename_dir` |
| `comictaggerlib/defaults.py` | 29 | default smart-cleanup replacement tables |
| `comictaggerlib/cbltransformer.py` | 90 | "CBL transform" metadata post-processing |
| `comictaggerlib/gtinvalidator.py` | 51 | GTIN check digit validation |
| `comictaggerlib/log.py` | 58 | log setup / rotating log file |
| `comictaggerlib/versionchecker.py` | 52 | GitHub latest-release check |
| `comictaggerlib/cli.py` | 714 | all CLI commands (become batch operations) |
| `comictaggerlib/main.py` | 347 | app bootstrap, settings load/save, plugin load, dispatch |
| `comictaggerlib/ctsettings/*.py` | ~1660 | complete settings model (defaults, types, validation, CLI flags) |

Related tests: `tests/rename_test.py`, `testing/filenames.py` (`file_renames`, `folder_names`), `tests/ctsettings_test.py`, `tests/integration_test.py`, `tests/conftest.py`.

Test vectors extracted to `docs/spec/testdata/cli-*.json` (see section 12).

Conventions in this document:
* "Python truthy" = not `None`, not `""`, not `0`, not empty collection, not `False`.
* `casefold()` = Python full Unicode case folding (`"ß".casefold() == "ss"`). .NET has no direct equivalent; use `ToLowerInvariant()` **plus** a small fold table (ß→ss, ẞ→ss, ﬁ→fi, ς→σ …) or ICU4N `UCharacter.FoldCase`. For comparisons only, `string.Equals(a, b, StringComparison.OrdinalIgnoreCase)` is close enough; for output (`!l` conversion) the difference is visible.
* Sorting of strings in Python is **ordinal by code point, case-sensitive** (`"Zebra" < "apple"`). Use `StringComparer.Ordinal` everywhere the spec says "sorted".

---

## 1. File renamer (`comictaggerlib/filerenamer.py`, `comictaggerlib/defaults.py`)

### 1.1 Overview

The renamer builds a new file name (and optionally a relative directory path) for a comic archive from its metadata using a **template**. The template is a Python `str.format`-style string evaluated by a custom formatter (`MetadataFormatter`, subclass of `string.Formatter`) with ComicTagger-specific extensions:

* case-insensitive field names,
* custom conversions (`!u`, `!l`, `!c`, `!S`, `!t`, `!j`, `!R`, `!C`, `!0`..`!9`),
* "if-null" / "if-not-null" replacements inside the field (`{title-Untitled}`, `{title+ - }`),
* unknown fields are left verbatim in the output (`{test}` stays `{test}`),
* optional **smart cleanup** that removes dangling literal text/punctuation around empty values and normalizes whitespace,
* configurable character replacement tables (colon, slash, backslash),
* platform-dependent filename sanitizing (via the `pathvalidate` library),
* `/` and `\` in the template separate directory components (used when "move" is enabled).

Callers: `cli.py::CLI.rename_file` (section 7.10), GUI `renamewindow.py`, `settingswindow.py` (template preview), `scripts/name_fixer.py`.

### 1.2 Constants

```python
STANDARD_CREDIT_ROLES = ("writer", "penciller", "inker", "colorist", "letterer", "cover artist", "editor", "translator")
```

Default template inside `FileRenamer.__init__` (only used when the caller never calls `set_template`; the settings default is different, see section 10):

```
{publisher}/{series}/{series} v{volume} #{issue} (of {issue_count}) ({year})
```

Settings default template (`File_Rename__template`, used by CLI and GUI):

```
{series} #{issue} ({year})
```

### 1.3 Replacement tables (`defaults.py`)

```python
class Replacement(NamedTuple):
    find: str
    replce: str          # sic, typo in the original field name; positional use only
    strict_only: bool

class Replacements(NamedTuple):
    literal_text: list[Replacement]   # applied to literal template text
    format_value: list[Replacement]   # applied to formatted field values

DEFAULT_REPLACEMENTS = Replacements(
    literal_text=[
        Replacement(": ", " - ", True),
        Replacement(":", "-", True),
    ],
    format_value=[
        Replacement(": ", " - ", True),
        Replacement(":", "-", True),
        Replacement("/", "-", False),
        Replacement("//", "--", False),   # dead entry: "/" was already replaced by the previous rule
        Replacement("\\", "-", True),
    ],
)
```

Replacements are applied **in list order**, each as a plain (non-regex) "replace all occurrences" (`str.replace`). An entry with `strict_only=True` is only applied when the platform is "strict" (Windows or Universal, see 1.6). Replacement tables are user-configurable (`File_Rename__replacements`, persisted as JSON `[[[find, replace, strict], ...], [[find, replace, strict], ...]]`, see settings section 10).

Replacements are applied **only when smart cleanup is enabled** (both tables). With smart cleanup off, only `pathvalidate` sanitizing removes illegal characters (so `:` is deleted instead of becoming `-`).

.NET: `record Replacement(string Find, string Replace, bool StrictOnly)`, `record Replacements(List<Replacement> LiteralText, List<Replacement> FormatValue)`. Use `string.Replace(find, replace, StringComparison.Ordinal)`. Skip entries whose `Find` is empty (Python `"abc".replace("", "-")` inserts `-` between every char: `"-a-b-c-"`; the GUI allows creating empty rows — treat empty `find` as a no-op, see bug list).

### 1.4 `get_rename_dir(ca, rename_dir) -> Path`

```
folder = absolute(parent directory of ca.path)
if rename_dir is not None:
    if rename_dir is str: rename_dir = Path(rename_dir.strip())
    folder = absolute(rename_dir)          # relative paths resolve against the PROCESS CWD
return folder
```

Test vectors (`folder_names`, archive in `testing/data`):

| input | result |
|---|---|
| `None` | directory containing the archive |
| `""` | process current working directory (`Path("")` == `.`) |
| `"test"` | `CWD/test` |
| `CWD/test` (Path) | `CWD/test` |

Port note: the web app has no meaningful CWD. Resolve relative `rename_dir` against a configured base (or the archive's directory) and **reject** anything outside the configured path roots. Treat `""`/whitespace as "not set" (= archive directory). See bug R-3.

### 1.5 Template parsing (Python `string.Formatter.parse` semantics)

The template is split into chunks by the standard Python format-string grammar (`_string.formatter_parser`). Each chunk is a 4-tuple `(literal_text, field_name, format_spec, conversion)`:

* Literal text runs until the next unescaped `{` or `}`. `{{` produces a literal `{`, `}}` a literal `}`.
* A lone `}` that is not doubled raises `ValueError("Single '}' encountered in format string")`.
* A `{` with no matching `}` raises `ValueError("expected '}' before end of string")`.
* Inside `{...}`:
  * `field_name` = everything up to the first `!` or `:` (characters inside `[...]` are part of the field name and `:`/`!` there do not terminate it), may be empty, may contain spaces and `+`/`-`.
  * `!` must be followed by **exactly one** character (the conversion) and then `:` or `}`; otherwise `ValueError("expected ':' after conversion specifier")`. Therefore the index conversions are limited to `!0`..`!9`.
  * `:` starts the format spec, which extends to the matching `}`; it may contain nested `{...}` fields (one nesting level is evaluated, see recursion below).
* For text after the last field the tuple is `(literal, None, None, None)`.

A port must implement this parser exactly (it is small: a hand-written scanner over the string). Recommended .NET shape:

```csharp
record FormatChunk(string Literal, string? FieldName, string? FormatSpec, char? Conversion);
IEnumerable<FormatChunk> Parse(string template);   // throws TemplateSyntaxException with the messages above
```

Field name resolution (`string.Formatter.get_field`): the field name is split into a *first* part and an accessor chain: `.name` = attribute access, `[key]` = item access (`key` is int if it is all digits, else str). `get_value(first)` = `kwargs[first]` (positional args are never used — the renamer passes `args=[]`). Then each accessor is applied (`getattr` / `obj[key]`). Any exception in this chain (missing attribute, `None[0]`, …) is caught by the renamer (see 1.7 step 5).

Attribute access is a real (if undocumented) feature: `{date.year}`, `{credit_item_writer.language}`, `{data_origin.id}`, `{original_hash.hash}`. The port should support attribute access on a fixed whitelist of value types (DateTime: `year`, `month`, `day`; Credit: `person`, `role`, `primary`, `language`; MetadataOrigin: `id`, `name`; FileHash: `name`, `hash`; Url: `url`, `host`, `path`, …). Item access `[n]` on lists is **deprecated** in favour of `!n` and always yields a warning (1.7 step 4).

### 1.6 Platform & strictness

`platform` string is normalized by `pathvalidate.normalize_platform`: case-insensitive, trimmed; accepted values `"universal"`, `"posix"`, `"linux"`, `"macos"`, `"windows"`, `"auto"` (= OS the program runs on: Windows → `windows`, Linux → `linux`, macOS → `macos`).

`is_strict()` is `True` for `universal` and `windows`, `False` otherwise.

Settings: the GUI/CLI default comes from `File_Rename__strict_filenames` (bool, default `False`): `platform = "universal" if strict_filenames else "auto"`.

Port recommendation: the web server's OS decides "auto". Because files are often shared via SMB to Windows clients, default the web app to `strict_filenames = true` (universal) or at least expose the option prominently.

### 1.7 `MetadataFormatter._vformat` — exact algorithm

Inputs: `format_string`, `kwargs` (a `Default` dict, see 1.9), `recursion_depth` (starts at 2 from `vformat`), `smart_cleanup`, `replacements`, `platform`. Output: the formatted string. Side effect: appends strings to `self.warnings`.

```
if recursion_depth < 0: raise ValueError("Max string recursion exceeded")
result = []            # list of string pieces
lstrip = False
for (literal_text, field_name, format_spec, conversion) in parse(format_string):

    # ---- 1. literal text ----
    if literal_text:                               # non-empty
        if lstrip:
            literal_text = literal_text.lstrip("-_)}]#")     # strip leading chars from the set { - _ ) } ] # }
        if smart_cleanup:
            literal_text = handle_replacements(literal_text, replacements.literal_text)
            lspace = literal_text[0].isspace()  if literal_text else False
            rspace = literal_text[-1].isspace() if literal_text else False
            literal_text = " ".join(literal_text.split())     # collapse all Unicode whitespace runs, trim
            if literal_text == "":
                literal_text = " "                             # NOTE: also when lstrip removed everything
            else:
                if lspace: literal_text = " " + literal_text
                if rspace: literal_text += " "
        result.append(literal_text)

    lstrip = False

    # ---- 2. no field -> next chunk ----
    if not field_name:            # None (trailing literal) OR "" (e.g. "{}", "{!u}", "{:>5}") -> field silently dropped
        continue

    # ---- 3. split "+"/"-" replacement ----
    field_name, r, replacement = split_replacement(field_name)
    field_name = field_name.casefold()             # replacement part is NOT casefolded

    # ---- 4. warnings / validation ----
    if field_name.endswith("]"):
        warnings.append("You appear to be trying to get an item from a list instead of {story_arc[2]} use {story_arc!2}")
    if field_name.isdigit():
        raise ValueError("cannot use a number as a field name")     # propagates out of determine_name

    # ---- 5. lookup ----
    try:
        obj, arg_used = get_field(field_name, args, kwargs)   # arg_used = part before first '.'/'['
        used_args.add(arg_used)
        if arg_used in STANDARD_CREDIT_ROLES:
            warnings.append(f"Please use {{credit_{arg_used}}} instead of {{{arg_used}}}")
        if arg_used not in kwargs:                 # unknown key: Default.__missing__ returned "{key}" without storing it
            result.append(_re_format(f"{field_name}{r}{replacement}", format_spec, conversion))
            continue
    except Exception:
        result.append(_re_format(f"{field_name}{r}{replacement}", format_spec, conversion))
        continue

    # ---- 6. replacement / conversion ----
    obj = none_replacement(obj, field_name, replacement, r, args, kwargs)
    obj = convert_field(obj, conversion)
    if r == "-":
        obj = none_replacement(obj, field_name, replacement, r, args, kwargs)   # catches values that became "" after conversion (e.g. empty list)

    # ---- 7. nested format spec ----
    format_spec, _ = _vformat(format_spec, args, kwargs, used_args, recursion_depth - 1)   # same smart-cleanup rules apply inside the spec!

    # ---- 8. format ----
    fmt_obj = format_field(obj, format_spec)

    # ---- 9. smart cleanup around empty values ----
    if fmt_obj == "" and result and smart_cleanup:
        if str_contains(result[-1], "({["):      # previous piece contains ANY of ( { [  anywhere
            lstrip = True                         # => strip leading closing chars of the NEXT literal
        if result[-1].startswith(" "):
            result[-1] = ""                       # drop whole previous piece (handles " v{volume}")
        result[-1] = rstrip(result[-1])           # strip trailing punctuation/space from previous piece
    if smart_cleanup:
        fmt_obj = handle_replacements(fmt_obj, replacements.format_value)
        fmt_obj = strip_internal(fmt_obj)
    result.append(fmt_obj)

return "".join(result)
```

Notes:
* `result[-1]` in step 9 is "the previous piece", which may be a **field value**, not literal text (e.g. `{title}{price}`); then trailing punctuation of the value is stripped (bug R-6).
* `_re_format(name, spec, conv)` = `"{" + name + ("!" + conv if conv) + (":" + spec if spec) + "}"`. The name is the **casefolded** one, the spec is the raw (unexpanded) spec. So `{Test}` is output as `{test}`.
* `str_contains(chars, string)` returns True if any character of `chars` occurs in `string`; the call `str_contains(result[-1], "({[")` therefore means "previous piece contains `(`, `{` or `[`".
* `vformat` = `_vformat(format_string, args, kwargs, used_args=set(), recursion_depth=2)` followed by the no-op `check_unused_args`.

#### 1.7.1 `split_replacement(field_name) -> (name, op, replacement)`

Find the first `+` and the first `-` in `field_name`. Whichever occurs first wins and the string is partitioned at it: `"title+ - "` → `("title", "+", " - ")`, `"price-0"` → `("price", "-", "0")`, `"year+"` → `("year", "+", "")`. If neither occurs: `(field_name, "", "")`.

Consequence: a field whose real name contains `-` or `+` cannot be referenced (no such standard field exists; credit roles with `-` in them, e.g. `credit_co-writer`, are unreachable — they become `credit_co` with if-null replacement `writer`).

#### 1.7.2 `none_replacement(value, field_name, replacement, r)`

```
if (r == "-" and value is None) or value == "":     # Python precedence: `and` binds tighter than `or`
    return __get_object(field_name, replacement)
if r == "+" and value is not None:
    return __get_object(field_name, replacement)
return value
```

`__get_object(original, name)`:
```
if name.startswith("_"): return name[1:]                 # "{title+_volume}" -> literal "volume"
if name not in kwargs or name == original: return name    # literal text (no case folding!)
try: obj, _ = get_field(name, args, kwargs) except: obj = name
return obj                                               # value of another field, e.g. "{title+volume}" -> 1
```

Semantics as implemented (including quirks, see bug R-5):

| op | value | result |
|---|---|---|
| none | `None` | `None` → `""` |
| none | `""` | `__get_object("")` → `""` |
| `-` | `None` or `""` | replacement (literal or other field value) |
| `-` | empty list/set | after conversion becomes `""` → second call → replacement |
| `+` | not `None` (incl. empty list/set) | replacement |
| `+` | `""` | replacement (precedence quirk — arguably wrong, see R-5) |
| `+` | `None` | `None` → `""` |

The replacement result then goes through `convert_field` with the field's conversion (`{year+year!u}` → `YEAR`).

#### 1.7.3 `convert_field(value, conversion) -> Any`

```
if value is None: return ""
if value is Iterable and not str and not tuple:          # list, set, frozenset, dict, generator ... ; NamedTuples (Url, MetadataOrigin, FileHash) are tuples => scalar path
    if conversion == "C":
        return str(len(value)) if Sized else ""
    if conversion is a decimal digit:
        if not Collection: return ""
        i = int(conversion)
        if i < len(value):
            try: return sorted(value)[i]                  # NOTE: index into the SORTED collection (ordinal sort)
            except: pass                                  # unsortable (e.g. Credit objects) -> insertion order
            return list(value)[i]                         # returns the element object itself (not str)
        return ""
    reverse = (conversion == "R"); if reverse: conversion = "s"
    if conversion == "j": conversion = "s"
    try: value = sorted((v for v in value if v is not None), reverse=reverse)
    except: pass                                          # unsortable => original order, NOT reversed
    return ", ".join(str(convert_field(v, conversion)) for v in value if v is not None)
if not conversion:                    # None or ""
    return value                      # unchanged object (int stays int -> numeric format specs work)
if conversion == "u": return str(value).upper()
if conversion == "l": return str(value).casefold()
if conversion == "c": return str(value).capitalize()     # first char upper(title-case), REST LOWER
if conversion == "S": return str(value).swapcase()
if conversion == "t": return str(value).title()
if conversion is decimal digit: return ""
return super().convert_field(value, conversion)          # "s" -> str(v), "r" -> repr(v), "a" -> ascii(v), else ValueError("Unknown conversion specifier X")
```

Conversion reference (user facing):

| conv | on scalar | on list/set |
|---|---|---|
| (none) | value unchanged | all items, sorted (ordinal) if sortable, joined with `", "` |
| `!s` | `str(v)` | same as none but items str() |
| `!r` / `!a` | Python repr / ascii repr (port: treat as `!s`) | per-item |
| `!u` | upper case | per-item upper, joined |
| `!l` | casefold (lower) | per-item |
| `!c` | capitalize (`"cORY"`→`"Cory"`) | per-item |
| `!S` | swapcase | per-item |
| `!t` | Python title case (`"Doctorow's"`→`"Doctorow'S"`) | per-item |
| `!j` | **ValueError** (crash) | join `", "`, sorted |
| `!R` | **ValueError** (crash) | join `", "`, reverse sorted (only if sortable) |
| `!C` | **ValueError** (crash) unless value is None | count of items as string |
| `!0`..`!9` | `""` | i-th item of the ordinal-sorted collection (insertion order if unsortable), `""` if out of range |
| other | ValueError | per-item → ValueError |

Python string-method semantics the port must replicate (do NOT use `TextInfo.ToTitleCase`, which keeps all-caps words and treats apostrophes differently):
* `upper()`/`swapcase()`: full Unicode mapping (`"ß".upper() == "SS"`). .NET `ToUpperInvariant()` keeps `ß`; acceptable deviation but document it, or special-case ß.
* `capitalize()`: first character → title case, remaining characters → lower case.
* `title()`: walk characters; a character is upper/title-cased if the previous character is **not cased** (cased = Unicode categories Lu, Ll, Lt), otherwise lower-cased. Apostrophes and digits are not cased: `"they're 1st"` → `"They'Re 1St"`.
* `casefold()`: see conventions.

#### 1.7.4 `format_field(value, format_spec)`

```
if value is None or value == "": return ""
return format(value, format_spec)      # Python format-spec mini-language
```

Behaviour by value type (what the port has to support):
* `str`: spec `[[fill]align][0][width][.precision]` with alignments `<` (default for str), `>`, `^`; `=` alignment and sign/`,`/type letters other than `s` raise ValueError. **A leading `0` before the width only sets the fill char to `0` and keeps the default LEFT alignment** (Python ≥ 3.10): `format("7", "03") == "700"`. Because `issue` is a (pre-padded) **string**, `{issue:04}` turns `"001"` into `"0010"` (bug R-7, verified). `.precision` truncates (`{title:.10}`).
* `int` (`volume`, `year`, `month`, `day`, `issue_count`, `volume_count`, `alternate_count`, `page_count`): full int mini-language, typically `02`/`03` zero-padding, `>4`, `,`.
* `float` (`price`, `critical_rating`): `.2f`, `.1f`, `%`, etc. Python `str(3.0) == "3.0"`; with empty spec floats print with Python repr rules (`3.0`, `0.1`, `1e-05`); .NET `double.ToString("R", Invariant)` prints `3`! Port must emulate: if value is integral print `"{0}.0"`.
* `bool` (`black_and_white`): `str(True) == "True"`; note `format(True, "")` = `"True"`, but `format(True, "d")` = `"1"`.
* `datetime` (`date`): empty spec → `str(dt)` = `"YYYY-MM-DD HH:MM:SS"` (here always `00:00:00`); non-empty spec → `strftime(spec)` (`%Y %m %d %B %b %A %a %j %y` …). Month/day names follow the **process locale**: `main.configure_locale()` calls `locale.setlocale(LC_ALL, "")`, so on a German system `%B`/`{month_name}` yield `März` (verified); the unit tests run without `setlocale` and therefore expect English. Port: map strftime tokens to .NET explicitly (do not pass to `DateTime.ToString`).
* other objects with non-empty spec (e.g. `Credit`, NamedTuples) → TypeError (crash).
* other objects with empty spec → `str(obj)`.

`str()` of special types (used by `!s`, joins and empty specs):
* `Credit`: `f"{role}: {person}"` (role part only if role non-empty) + `f" [{language}]"` if language non-empty. E.g. `Writer: Dara Naraghi`.
* `Url`: the full URL string (e.g. `https://comicvine.gamespot.com/cory-doctorows-futuristic-tales-of-the-here-and-no/4000-140529/`).
* `MetadataOrigin`: its `name` (`Comic Vine`).
* `FileHash`: `name + ":" + hash`.
* `PageMetadata`: Python dataclass repr — useless; port may render `""`.
* `float`: Python repr (`3.0`, `2.99`).
* `int`: decimal; `bool`: `True`/`False`; `None`: never reached (converted to "").

#### 1.7.5 `rstrip(s)` (smart cleanup helper)

Remove trailing characters while the last char's Unicode general category is one of `Po` (other punctuation, e.g. `! " # % & ' * , . / : ; ? @ \ ¡ · ¿`), `Ps` (open punctuation `( [ {`), `Pd` (dash `- – —`), `Zl`, `Zp`, `Zs` (space separators). Closing brackets (`Pe`), quotes (`Pi`/`Pf`), symbols (`$ + < = > ^ | ~`) and tabs (`Cc`) are **not** stripped.

.NET: `char.GetUnicodeCategory(c)` → `OtherPunctuation`, `OpenPunctuation`, `DashPunctuation`, `LineSeparator`, `ParagraphSeparator`, `SpaceSeparator`. Iterate by Rune to be safe with surrogate pairs (Python strings are code-point based).

#### 1.7.6 `strip_internal(s)`

Collapse every run of whitespace characters to the **last** (right-most) whitespace character of the run (Python `isspace()`). Leading/trailing single whitespace is kept. `"lonely  cottage"` → `"lonely cottage"`; `"a \t b"` → `"a b"` (keeps the final `" "`).

#### 1.7.7 `handle_replacements(s, table)`

For each `(find, replace, strict_only)` in order: if `is_strict() or not strict_only`: `s = s.replace(find, replace)`.

### 1.8 `FileRenamer`

State (constructor defaults):

| attribute | default | meaning |
|---|---|---|
| `template` | `"{publisher}/{series}/{series} v{volume} #{issue} (of {issue_count}) ({year})"` | overwritten by `set_template` |
| `smart_cleanup` | `True` | |
| `issue_zero_padding` | `3` | |
| `metadata` | `metadata or GenericMetadata()` | |
| `move` | `False` | keep directory components of the template |
| `platform` | ctor arg, default `"auto"` | |
| `replacements` | ctor arg, default `DEFAULT_REPLACEMENTS` | |
| `original_name` | `""` | file name (with extension) of the source archive, used by `move_only` |
| `move_only` | `False` | keep the original file name, only move into the templated directory |
| `warnings` | `[]` | cleared at the start of each `determine_name` |

Setters: `set_metadata(md, original_name)`, `set_issue_zero_padding(n)`, `set_smart_cleanup(bool)`, `set_template(str)`.

### 1.9 `FileRenamer.determine_name(ext) -> str`

`ext` includes the dot (e.g. `".cbz"`), callers pass the archive's current extension (`ca.extension()`).

```
class Default(dict):                       # used as kwargs
    __missing__(key):
        if key.startswith("credit_"):  self[key] = None; return None      # unknown credit roles => empty
        return "{" + key + "}"                                            # unknown field => literal text (NOT stored)

warnings.clear()
fmt = MetadataFormatter(smart_cleanup, platform, replacements)
md_dict = vars(md)          # !!! the metadata object's own __dict__ -> every write below MUTATES the metadata (bug R-1)
md_dict.update(month_name=None, month_abbr=None, date=None, genre=None, story_arc=None,
               series_group=None, web_link=None, character=None, team=None, location=None)

md_dict["issue"] = IssueString(md.issue).as_string(pad=issue_zero_padding)     # "1" -> "001"; None -> ""; "1.5" -> "001.5"; "-1" -> "-001"; "½" -> "½"

if (md.month is int or (str and isdigit)) and 0 < int(md.month) < 13:
    month_name = calendar.month_name[m]       # "January".."December" in the C locale; LOCALISED in the real app (see 1.7.4)
    month_abbr = calendar.month_abbr[m]       # "Jan".."Dec"

if md.year is not None and 1 <= md.year <= 9999:
    date = datetime(year, month or 1, day or 1)          # ValueError for month>12 / invalid day -> crash (bug R-2)

if md.genres:         genre        = sorted(md.genres)[0]       # ordinal-sorted first
if md.story_arcs:     story_arc    = md.story_arcs[0]           # first in list order
if md.series_groups:  series_group = md.series_groups[0]        # first in list order
if md.web_links:      web_link     = md.web_links[0]            # Url object
if md.characters:     character    = sorted(md.characters)[0]
if md.teams:          team         = sorted(md.teams)[0]
if md.locations:      location     = sorted(md.locations)[0]

for role in { c.role.casefold() for c in md.credits }:         # set; order irrelevant
    if f"credit_{role}" in md_dict: continue                   # (already set by a previous call on the same object)
    credit = md.get_primary_credit(role)                       # see below
    if credit is None: continue
    if role in STANDARD_CREDIT_ROLES: md_dict[role] = credit.person         # deprecated alias, e.g. {writer}
    md_dict[f"credit_{role}"] = credit.person                                # e.g. {credit_writer}, {credit_cover}
    md_dict[f"credit_item_{role}"] = credit                                  # Credit object, e.g. {credit_item_writer.language}

for role in STANDARD_CREDIT_ROLES:
    if role not in md_dict:
        md_dict[role] = md_dict[f"credit_{role}"] = md_dict[f"credit_item_{role}"] = None

new_name = ""; new_basename = ""
for component in PureWindowsPath(template).parts:             # split on BOTH "/" and "\" (also drive "X:" / UNC prefixes!)
    new_component = fmt.vformat(component, args=[], kwargs=Default(md_dict))   # copy of the dict per component
    warnings.extend(fmt.warnings)                              # fmt.warnings accumulates -> duplicates (bug R-9)
    new_basename = str(sanitize_filename(new_component, platform=platform)).strip()
    new_name = os.path.join(new_name, new_basename)            # OS separator

if move_only: return os.path.join(new_name, splitext(original_name)[0]) + ext   # directory from template + ORIGINAL stem
if move:      return new_name.strip() + ext                    # relative path incl. directories
return new_basename.strip() + ext                              # last component only
```

`GenericMetadata.get_primary_credit(role)`: iterate credits in order; a credit with matching (casefolded) role is taken if none was taken yet, or if it is `primary` (a later primary credit replaces an earlier one, the last primary wins).

`PureWindowsPath(...).parts` details: `"a/b\\c"` → `["a","b","c"]`; repeated separators collapse; a trailing separator is ignored; a leading `/` yields a first part `"\\"` (sanitized to `""`, so absolute templates become relative); `"X:{series}"` yields drive part `"X:"`; `".."` parts are kept verbatim (path traversal, bug R-4).

`pathvalidate.sanitize_filename(s, platform)` (pathvalidate ≥3):
1. If `s` is empty → returns `""`.
2. Remove (replace with `""`) every invalid character:
   * windows/universal: code points `U+0000`–`U+001F`, and `/ \ : * ? " < > |`
   * linux/posix/macos: `U+0000`–`U+001F` and `/`
3. Truncate to 255 **characters** (`max_len=255`), before the extension is appended (bug R-8).
4. Windows/universal: reserved device names (`CON PRN AUX CLOCK$ NUL COM1..COM9 LPT1..LPT9`, also with superscript digits ¹²³, case-insensitive, also when followed by `.ext`) get a trailing `_` (`CON` → `CON_`). If the name ends with space or period: strip leading spaces, strip trailing spaces and periods (unless the name is `.` or `..`).
5. `.` and `..` are returned unchanged on all platforms.

.NET replacement: no NuGet package replicates pathvalidate faithfully; implement a small `FileNameSanitizer` with the rules above (+ fix R-8: limit **UTF-8 byte length** of `stem + ext` to 255, and for Windows count UTF-16 units ≤ 255).

### 1.10 Available template fields

All `GenericMetadata` attributes (names are matched case-insensitively), plus computed ones. Type determines which format specs work.

| field | type | notes |
|---|---|---|
| `series` | str | |
| `issue` | str | **zero padded** to `issue_zero_padding` via `IssueString.as_string`; `""` if no issue |
| `title` | str | |
| `volume` | int | `{volume:02}` works |
| `issue_count`, `volume_count`, `alternate_count`, `page_count` | int | |
| `year`, `month`, `day` | int | |
| `month_name`, `month_abbr` | str | only if 1 ≤ month ≤ 12; English in tests, OS-locale in the app. Port: setting `File_Rename__culture` (default `InvariantCulture` = English) |
| `date` | datetime | only if year set; month/day default 1; `{date:%Y-%m-%d}` (but `/` in the spec breaks, R-10) |
| `publisher`, `imprint` | str | |
| `alternate_series`, `alternate_number` | str | |
| `description`, `notes` | str | long text; illegal chars removed |
| `gtin` | str | |
| `language`, `country` | str | ISO codes |
| `format`, `manga`, `maturity_rating`, `scan_info`, `is_version_of`, `rights`, `identifier`, `last_mark` | str | |
| `black_and_white` | bool | prints `True`/`False` |
| `critical_rating`, `price` | float | |
| `issue_id`, `series_id` | str | talker IDs |
| `data_origin` | MetadataOrigin | prints the source name |
| `original_hash` | FileHash | `name:hash` |
| `genres`, `characters`, `teams`, `locations`, `tags`, `series_aliases`, `title_aliases` | set[str] | joined sorted with `", "`; `!0`, `!C`, … |
| `story_arcs`, `series_groups` | list[str] | joined **sorted** (not list order!) |
| `web_links` | list[Url] | joined |
| `credits` | list[Credit] | joined in list order (unsortable) as `Role: Person` |
| `pages` | list[PageMetadata] | not useful |
| `genre`, `character`, `team`, `location` | str | ordinal-first of the set |
| `story_arc`, `series_group` | str | first in list order |
| `web_link` | Url | first web link |
| `credit_<role>` | str | primary person for any credit role present (role casefolded, may contain spaces: `{credit_cover artist}`); undefined roles → `""` |
| `credit_item_<role>` | Credit | e.g. `{credit_item_writer.language}` |
| `writer`, `penciller`, `inker`, `colorist`, `letterer`, `cover artist`, `editor`, `translator` | str | deprecated aliases; emit warning `Please use {credit_X} instead of {X}` |
| `is_empty` | bool | (internal) |
| `_cover_image`, `_alternate_images` | — | names start with `_`, but `{_x}` can't be reached (field names are not special-cased; harmless) |

Unknown field `{foo}` → output literally as `{foo}` (casefolded), no warning.

### 1.11 Examples (from `testing/filenames.py::file_renames`)

All 47 vectors are in `testdata/cli-rename-templates.json` (metadata = `md_test`, see `testdata/metadata-fixtures.json`; `original_name = "cory doctorow #1.cbz"`, ext `.cbz`). Highlights:

| template | smart | platform | result |
|---|---|---|---|
| `{series} #{issue} ({year}) {credits}` (move) | on | universal | `Cory Doctorow's Futuristic Tales of the Here and Now #001 (2007) Writer - Dara Naraghi, Penciller - Esteve Polls, Inker - Esteve Polls, Letterer - Neil Uyetake, Cover - Sam Kieth, Editor - Ted Adams.cbz` |
| `{series} v{price} #{issue} ({year})` | on | universal | `... Now #001 (2007).cbz` (the ` v` before the empty price is removed) |
| `{series} - {title} #{issue} (of {price})` | on | universal | `... - Anda's Game #001.cbz` |
| `{title} {web_link}` | on | universal | `Anda's Game https---comicvine.gamespot.com-cory-doctorows-futuristic-tales-of-the-here-and-no-4000-140529-.cbz` |
| `{title} {web_link}` | on | Linux | `Anda's Game https:--comicvine.gamespot.com-...-140529-.cbz` |
| `{series}: {title} #{issue} ({year})` | on | universal | `... Now - Anda's Game #001 (2007).cbz` |
| `{series}: {title} #{issue} ({year})` | on | Linux | `... Now: Anda's Game #001 (2007).cbz` |
| `{series!t} {price} {year}` | on | universal | `Cory Doctorow'S Futuristic Tales Of The Here And Now 2007.cbz` |
| `{title} {price-0} {year}` | on | universal | `Anda's Game 0 2007.cbz` |
| `{title} {price} {year+year!u}` | on | universal | `Anda's Game YEAR.cbz` |
| `{series} - {title} {test} #{issue} ({year})` | on | universal | `... - Anda's Game {test} #001 (2007).cbz` |
| `{series} - {title} {1} #{issue} ({year})` | on | universal | raises `ValueError` |
| `{series} - {title} #{issue} ({year})` (move_only) | on | universal | `Cory Doctorow's ... - Anda's Game #001 (2007)/cory doctorow #1.cbz` |

### 1.12 Porting notes for the renamer

* Build the field dictionary from a **copy** of the metadata (`Dictionary<string, object?>` with `StringComparer.Ordinal` keys after casefolding the template name); never mutate the source metadata (R-1).
* Implement the formatter as: `TemplateParser` (1.5) + `FieldResolver` (dictionary + accessor whitelist) + `ConversionApplier` (1.7.3) + `PyFormatSpec` (subset of Python mini-language for str/int/float/DateTime) + `SmartCleanup` (1.7, 1.7.5, 1.7.6). Keep the exact smart-cleanup step order – the test vectors depend on it.
* Python `str.split()` (no args) splits on Unicode whitespace: `\t \n \v \f \r \x1c-\x1f space \x85 \xa0 \u1680 \u2000-\u200a \u2028 \u2029 \u202f \u205f \u3000`. `char.IsWhiteSpace` in .NET matches this set closely (it additionally… nothing relevant); use `char.IsWhiteSpace`.
* Errors (syntax errors, numeric fields, bad conversions, bad format specs) must not abort a batch: return a per-file error (`TemplateException` with message) and show it in the preview. The original lets `ValueError`/`TypeError` propagate.
* Provide a live preview in the web UI (the settings window does the same with `md_test`-like sample data).
* The result is a **relative** path (with `move`) using the server OS separator. Join it to the rename dir, then `Path.GetFullPath` and verify it is inside the allowed roots and inside the target dir (R-4).

---

## 2. CBL transformer (`comictaggerlib/cbltransformer.py`)

### 2.1 Purpose

Optional post-processing of a `GenericMetadata` ("CBL" = ComicBookLover legacy naming). It promotes lone credits to primary, copies characters/teams/locations/story arcs into `tags`, and appends notes / web links to the description. Controlled by the `Metadata Options` settings (all default `False`).

Callers:
* `md.py::prepare_metadata` – when `Metadata_Options__apply_transform_on_import` is true, applied to the **downloaded** metadata (`new_md`) before it is merged into the local metadata (auto-tag, CLI `-s -o`, GUI auto-tag).
* `cli.py::CLI.fetch_metadata` – when `apply_transform_on_import` (interactive choice path). NOTE: `fetch_metadata`'s result is then passed to `prepare_metadata`, which applies the transform **a second time** (bug C-1; harmless for the set-based parts, but C-3 makes the description grow).
* `cli.py::CLI._copy_tags` – when `apply_transform_on_bulk_operation` **and** destination tag id is `"cbi"` (ComicBookInfo; only available through the "archived tags" plugin).
* GUI `taggerwindow.py` (manual "apply CBL transform" action, and bulk copy).

### 2.2 `CBLTransformer(metadata, config)`

Constructor stores `metadata.copy()` (deep copy) and the config. `apply()` mutates the copy and returns it.

### 2.3 `apply()` algorithm

```
if assume_lone_credit_is_primary:
    def set_lone_primary(role_list):            # role_list are lower-case names
        lone_credit = None; count = 0
        for c in md.credits:
            if c.role.casefold() in role_list:
                count += 1
                lone_credit = c
            if count > 1:
                lone_credit = None
                break
        if lone_credit is not None:
            lone_credit.primary = True
        return lone_credit, count

    set_lone_primary(["writer"])
    c, count = set_lone_primary(["artist"])
    if c is None and count == 0:                         # no "artist" credit at all
        c, count = set_lone_primary(["penciler", "penciller"])
        if c is not None:                                # exactly one penciller
            c.primary = False                            # resets the flag just set - and also an originally-true flag (bug C-2)
            md.add_credit(c.person, "Artist", True)      # adds "Artist" credit (or sets primary on an existing same person/role)

if copy_characters_to_tags: md.tags |= md.characters
if copy_teams_to_tags:      md.tags |= md.teams
if copy_locations_to_tags:  md.tags |= md.locations
if copy_storyarcs_to_tags:  md.tags |= set(md.story_arcs)

if copy_notes_to_comments and md.notes is not None:
    if md.description is None: md.description = ""
    else:                      md.description += "\n\n"          # appended even if notes already present (bug C-3)
    if md.notes not in md.description:                          # substring test
        md.description += md.notes

if copy_weblink_to_comments:
    for web_link in md.web_links:                                # Url objects
        temp = md.description
        temp = "" if temp is None else temp + "\n\n"
        if web_link.url and web_link.url not in temp:            # substring test
            md.description = temp + web_link.url

return md
```

`add_credit(person, role, primary)` (from `GenericMetadata`): ignores empty person; looks for an existing credit with the same `norm_fold(person)` and `norm_fold(role)` (NFKD + casefold); if found, `primary = existing.primary or primary`; otherwise appends `Credit(person, role, primary, language="")`.

Notes:
* `tags` is a set, so exact duplicates are impossible; case variants ("Batman" vs "batman") both survive.
* Role matching uses exact casefolded names. Synonyms (e.g. `"Script"`, `"Pencils"`, `"Plotter"`) are NOT considered (GenericMetadata defines synonym tuples but this class ignores them).
* When the description is `""` (empty, not None) and notes are copied, the result starts with `"\n\n"`.

### 2.4 Port notes

* Implement as a pure function `GenericMetadata Apply(GenericMetadata md, CblOptions o)` that deep-copies first.
* Fix C-2 and C-3 (idempotency: never append separators unless something is appended; trim before containment checks).
* Web-link containment should check whole lines rather than a substring (`https://x/1` is a substring of `https://x/12`).
* Expose as a batch operation "Apply metadata transform" in the web app, and as options on auto-tag/import.

Test vectors (derived from the code, no upstream tests exist): `testdata/cli-cbl-transform.json` (fields `expected_original` = Python behaviour, `expected_fixed` = recommended behaviour where they differ).

---

## 3. GTIN validator (`comictaggerlib/gtinvalidator.py`)

`is_valid_gtin(gtin: str) -> bool` – used by the GUI to colour the GTIN field when invalid (`taggerwindow.py`: `is_valid = is_valid_gtin(gtin) if gtin else True`).

```
gtin = gtin.strip().replace("-", "").replace(" ", "")
if not gtin or len(gtin) not in (8, 12, 13, 14): return False
digits = [int(d) for d in gtin]            # ValueError -> False  (NOTE: Python int() also accepts Unicode digits, e.g. Arabic-Indic)
control = sum(d * (1 if i % 2 == 0 else 3) for i, d in enumerate(digits[:-1]))    # weights counted from the LEFT  (bug G-1)
control = (10 - control % 10) % 10
return control == digits[-1]
```

**Bug G-1 (high confidence):** the GS1 algorithm weights digits **from the right** (the digit left of the check digit has weight 3). Counting from the left is only correct for 13-digit codes (EAN-13/ISBN-13). Valid UPC-A (12), EAN-8 (8) and GTIN-14 codes are rejected, e.g. UPC-A `036000291452` returns `False`. Correct algorithm:

```csharp
static bool IsValidGtin(string s) {
    s = s.Trim().Replace("-", "").Replace(" ", "");
    if (s.Length is not (8 or 12 or 13 or 14) || !s.All(c => c is >= '0' and <= '9')) return false;
    int sum = 0;
    for (int i = s.Length - 2, w = 3; i >= 0; i--, w = 4 - w) sum += (s[i] - '0') * w;
    return (10 - sum % 10) % 10 == s[^1] - '0';
}
```

Port recommendations: accept only ASCII digits; additionally accept ISBN-10 (mod-11 with `X`) and the US direct-market 17-digit "UPC + 5-digit add-on" form (validate the first 12 digits as UPC-A), because those are common on comics. The canonical vectors are already in `testdata/gui-main-gtin.json` (fields `originalResult` = Python behaviour, `correctedResult` = fixed behaviour); this area reuses them and does not duplicate them.

---

## 4. Logging (`comictaggerlib/log.py`)

* Logger names: `comictagger`, `comicapi`, `comictaggerlib`, `comictalker` (all set to DEBUG).
* `setup_logging(verbose, log_dir)`:
  * creates `log_dir` (`<config>/log` or the platform user log dir),
  * log file `ComicTagger.log`, `RotatingFileHandler(encoding="utf-8", backupCount=10)` without `maxBytes` (never rotates by size); **at every start-up**, if the file exists and is non-empty, `doRollover()` is called, i.e. one log file per program run, 10 backups.
  * rotated file names via `get_filename`: `"ComicTagger.log.3"` becomes `"ComicTagger.3.log"` (algorithm: `name, _, number = filename.rpartition(".")`; `name.removesuffix("log") + number + ".log"`).
  * console handler level: `verbose == 0` WARNING, `1` INFO, `>=2` DEBUG. `basicConfig(level=WARNING)` sets the root level, but the four named loggers are DEBUG, so their DEBUG records reach both handlers: the file receives DEBUG records from ComicTagger modules and WARNING+ from third-party libraries.
  * format: `"{asctime} | {name:<30} | {levelname:<7} | {message}"`, `datefmt="%Y-%m-%dT%H:%M:%S"`, `style="{"`.
  * first line: `"ComicTagger Version: %s running on: %s PyInstaller: %s"`.
* Known issue L-1: two concurrently started instances on Windows: `doRollover` fails with `PermissionError` (file is open in the other process) and start-up crashes.

Port: use `Microsoft.Extensions.Logging` + Serilog (`Serilog.Sinks.File` with `rollingInterval: Day`, `retainedFileCountLimit: 10`) or NLog. Per-batch-job logs should additionally be captured into the job record (the CLI's per-file output, see 7.2) so the web UI can show them.

---

## 5. Version checker (`comictaggerlib/versionchecker.py`)

`VersionChecker.get_request_url()` returns `("https://api.github.com/repos/comictagger/comictagger/releases/latest", {})`.

`get_latest_version() -> (version, name)`:
```
try:
    release = requests.get(url, params={}, headers={"user-agent": "comictagger/" + version}).json()
except Exception:
    return "", ""
new_version = release["tag_name"]                 # KeyError when GitHub answers {"message": "API rate limit exceeded ..."}  (bug V-1)
if new_version is None or new_version == "": return "", ""
return new_version.strip(), release["name"]
```

Used only by the GUI (`taggerwindow.py`, on start-up when `General__check_for_new_version` is true; result compared against `Dialog_Flags__dont_notify_about_this_version`).

Bugs: V-1 KeyError escapes the `try` (GUI thread exception); V-2 no `timeout`, can hang indefinitely.

Port: the web app should check **its own** releases (or drop the feature). If kept: `HttpClient` with 10 s timeout, `GET` with `User-Agent` header, parse with `System.Text.Json`, `TryGetProperty("tag_name")`, cache the result for 24 h, never throw.
