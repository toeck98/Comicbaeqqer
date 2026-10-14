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

Test vectors extracted to `docs/spec/testdata/cli-*.json` (see section 8).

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

Callers: `cli.py::CLI.rename` (section 6.10), GUI `renamewindow.py`, `settingswindow.py` (template preview), `scripts/name_fixer.py`.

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

Port: use `Microsoft.Extensions.Logging` + Serilog (`Serilog.Sinks.File` with `rollingInterval: Day`, `retainedFileCountLimit: 10`) or NLog. Per-batch-job logs should additionally be captured into the job record (the CLI's per-file output, see 6.2) so the web UI can show them.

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

---

## 6. CLI (`comictaggerlib/main.py`, `comictaggerlib/cli.py`, `comictaggerlib/resulttypes.py`)

The CLI is the reference for the web app's **batch operations**: every command below becomes a job type that runs over a set of files (selected in the library UI instead of on a command line), produces one `Result` per file plus a job summary, and is logged into the job record. Identification internals (`identify_comic`, `QuickTag`, `prepare_metadata`) are specified in `06-identification.md`; archive operations (`write_tags`, `remove_tags`, `export_as_zip`, `rename`, `unique_file`) in `03-archives.md`; metadata `overlay`/`__str__` in `01-metadata-and-tags.md`.

### 6.1 Process bootstrap (`main.py::App.run`)

Order of operations (each step depends on the previous one):

1. `configure_locale()`: on macOS without `LANG`, runs `defaults read -g AppleLocale` and sets `LANG=<code>.utf-8`; `locale.setlocale(LC_ALL, "")`, on `locale.Error` falls back to `"C"` and logs `"Couldn't set the locale: unsupported locale setting; falling back to 'C' locale"`; reconfigures stdin/stdout/stderr to `sys.getdefaultencoding()` (utf-8).
2. `initialize()`: a minimal pre-parser (`initial_commandline_parser`, `add_help=False`, `parse_known_intermixed_args`) reads only `--config`, `-v/--verbose` (count) and `--enable-quick-tag/--no-enable-quick-tag`; then `setup_logging(verbose, config.user_log_dir)` (section 4). Needed because the log directory and the plugin directory must be known before the full settings can be registered.
3. `initialize_dirs(paths)`: `mkdir(parents=True, exist_ok=True)` for `user_config_dir`, `user_cache_dir`, `user_log_dir`, `user_plugin_dir`; logs each at DEBUG.
4. `load_plugins(conf)`: `plugin_finder.find_plugins(user_plugin_dir)`; any local talker whose `entry_name == "metron"` or whose `website`/`__module__` contains `"metron"` (casefolded) is removed and remembered as `metron_location = "Local package <abs path>"`; then `load_archive_plugins`, `load_tag_plugins(version=...)`, `comictalker.get_talkers(version, user_cache_dir, local_plugins=...)` which returns `(talkers, metron_location)`.
5. `register_settings(enable_quick_tag)`: builds a `settngs.Manager` with description `"A utility for reading and writing metadata to comic archives.\n\n\nIf no options are given, %(prog)s will run in windowed mode.\nPlease keep the '-v' option separated '-so -v' not '-sov'"` and epilog `"For more help visit the wiki at: https://github.com/comictagger/comictagger/wiki"`; registers commandline, file and plugin settings (section 7).
6. `parse_settings(paths)`: `ctsettings.parse_config(manager, user_config_dir / "settings.json", None)` → namespace; sets `Runtime_Options__config = paths`; then `validate_commandline_settings` → `validate_file_settings` → `validate_plugin_settings` (section 7.5).
7. `main()`:
   * `error = ("Failed to load any talkers, please re-install and check the log located in '<log dir>' for more details", True)` if no talkers.
   * `signal(SIGINT, SIG_DFL)` (Ctrl+C kills immediately, no cleanup).
   * logs every installed Python distribution (`"%s\t%s"`, name/version) at DEBUG.
   * `comicapi.utils.load_publishers()` then `update_publishers(config)`: if `<user_config_dir>/publishers.json` exists it is merged via `comicapi.utils.update_publishers(json)` (errors logged, ignored). See `02-utils-issuestring-publishers.md`.
   * Every known publisher name is casefolded and, if it contains no space and is not already a lexer keyword, added to `comicapi.filenamelexer.key` as `ItemType.Publisher` (this makes the filename lexer recognise one-word publishers; see `04-filename-parser.md`).
   * `--list-plugins` → `list_plugins(...)`, return (6.13).
   * `--only-save-config` → if `config_load_success`: `save_file(config, settings.json)`, print `"Settings saved"`, return. If loading failed the command falls through and ends with the fatal-error message below (exit 1).
   * if loading failed: `error = ("Failed to load settings, check the log located in '<log dir>' for more details", True)`.
   * GUI branch (`not Runtime_Options__no_gui`): metron error message; import Qt; `gui.open_tagger_window(talkers, config, error)`; on `ImportError` sets `no_gui = True` and logs WARNING `"PyQt6 is not available. ComicTagger is limited to command-line mode."`.
   * CLI branch: if `metron_location`: prints `"Metron is no longer supported please remove the metron plugin: <loc>.\nSee https://github.com/comictagger/comictagger/issues/783 for more details. True"` (the trailing ` True` is a stray `print` argument, CLI-6) and exits **9**. If `error` is fatal: prints `"A fatal error occurred please check the log for more information: <msg>"`, exit **1**. Otherwise `raise SystemExit(CLI(config[0], talkers).run())`; any other exception is logged `"CLI mode failed"` and the process exits **0** (CLI-5).

Port: the web app has no bootstrap-per-command. Startup = load `settings.json` (section 7) + plugins/talkers once (singleton services); each batch job receives an immutable **snapshot** of the settings plus per-job options (the "Runtime Options" group, section 7.3.2). The publisher lexer extension must happen once at startup and again whenever `publishers.json` changes.

### 6.2 Output model, results and exit codes

`CLI.__init__`: `batch_mode = False`; `output_file = sys.stdout`, but `sys.stderr` when `--json` (so stdout carries only JSON).

`CLI.output(*args, file=None, force_output=False, already_logged=False, **kwargs)`:
1. `file` defaults to `output_file`.
2. Log args: no args → `("",)`; first arg is `str` → if it is exactly `""` then `already_logged = True`; log args = `(args[0].strip("\n"), *args[1:])`; otherwise args unchanged.
3. Unless `already_logged`: `logger.info(*log_args)` (printf-style: extra args are %-formatted by logging but space-joined by `print`, CLI-7 / SRC-04).
4. If `verbose > 0`: **return without printing** (the INFO record already reaches the console handler; `force_output` is ignored).
5. `print(*args, file=file)` if `not quiet or force_output`.

So: default → human text on stdout (stderr with `--json`); `-q` → only `force_output` lines (summary and interactive choices); `-v` → everything as log lines.

`Result` (dataclass, serialized with `dataclasses.asdict` + `OutputEncoder`: `Path` → `str`, non-string collections → list, `indent=2`):

| field | type | default |
|---|---|---|
| `action` | `Action` | required |
| `status` | `Status \| None` | required |
| `original_path` | `Path` | required |
| `renamed_path` | `Path \| None` | `None` |
| `online_results` | `list[IssueResult]` | `[]` (`IssueResult = (score: Score(score, url, remote_hash, local_hash_name, local_hash), series: ComicSeries, md: GenericMetadata)`; `distance` = `score.score` or 100) |
| `match_status` | `MatchStatus \| None` | `None` |
| `md` | `GenericMetadata \| None` | `None` |
| `tags_read` / `tags_deleted` / `tags_written` | `list[str]` | `[]` |

`Result.__str__`: `"<path_to_short_str(original_path, renamed_path)>: <matches>"` where matches is `None`, the single `IssueResult`, or `"\n" + "".join(f" -  {x}" for x in online_results)`.

Enums (StrEnum, values are the lower-case names): `Action = gui, print, delete, copy, save, rename, export, save_config, list_plugins`; `MatchStatus = good_match, no_match, multiple_match, low_confidence_match`; `Status = success, match_failure, write_failure, fetch_data_failure, existing_tags, read_failure, write_permission_failure, rename_failure`.

`OnlineMatchResults` buckets (lists of `Result`): `good_matches, no_matches, multiple_matches, low_confidence_matches, write_failures, fetch_data_failures`.

Exit codes:

| code | cause |
|---|---|
| 0 | all files `Status.success`; `--list-plugins`; `--only-save-config` success; `-p` without files (always 0, SRC-04); **unhandled exception inside `CLI.run`** (CLI-5) |
| 1 | no files (`"You must specify at least one filename.  Use the -h option for more info"`), any `parser.exit(status=1)` validation failure (7.5), fatal startup error, **`--version`** (CLI-4) |
| 2 | argparse usage errors (unknown option, invalid choice, two commands from the mutually exclusive "Commands" group); configured `--source` talker not found (`"Could not find the '%s' talker"`, `SystemExit(2)` from `current_talker()`, aborts mid-batch) |
| 3 | at least one file's `Result.status != success` (includes `existing_tags` skips and `read_failure` for non-comics) |
| 9 | a local Metron plugin is installed |

Port: job status = `Succeeded` / `CompletedWithErrors` / `Failed`; per-file `Status` kept verbatim (stable API); `existing_tags` reported as "skipped", not as an error.

### 6.3 `CLI.run()` — the batch loop

```
if len(files) < 1:
    if command == print:
        res = self.print(None)                   # prints "--------- CLI tags ---------" + -m metadata if given
        if --json: print(json(res))
        return 0                                 # return_code=3 assigned but discarded (SRC-04)
    logger.error("You must specify at least one filename.  Use the -h option for more info"); return 1
return_code = 0; results = []; match_results = OnlineMatchResults()
batch_mode = len(files) > 1
for f in files:                                  # files already expanded + os_sorted in validation (7.5)
    res, match_results = process_file_cli(command, f, match_results)
    results.append(res)
    self.output("")                              # blank separator line (not logged)
    if res.status != success: return_code = 3
    if --json: print(json.dumps(asdict(res), cls=OutputEncoder, indent=2))   # stdout; one pretty JSON object per file (not an array, not JSON Lines)
    flush stdout+stderr
post_process_matches(match_results)              # 6.12
if Auto_Tag__online and results and results[-1].online_results:   # only checks the LAST file (CLI-9)
    output(f"\nFiles tagged with metadata provided by {talker.name} {talker.website}")
return return_code
```

File list resolution happens in `validate_commandline_settings` (7.5): Windows `--glob` expansion, then recursive expansion (default) or `--directory` (folders are opened as folder archives), de-duplication via `set`, natural sort (`utils.os_sorted`, see `testdata/utils-os-sorted.json`).

Port: one job = ordered list of file ids; per-file results streamed to the UI (SignalR) and persisted; the JSON shape above is the export format for "download results" (emit a JSON array or JSON Lines instead of concatenated pretty objects).

### 6.4 `process_file_cli(command, filename, match_results)`

1. `not os.path.lexists(filename)` → `logger.error("Cannot find %s")`, `Result(command, read_failure, Path(filename))`.
2. `ca = ComicArchive(filename, "<graphics>/nocover.png", hash_archive=Runtime_Options__preferred_hash)`.
3. `not ca.seems_to_be_a_comic_archive()` → `logger.error("Sorry, but %s is not a comic archive!")`, `Result(Action.rename, read_failure, ca.path)` — action is always `rename` (SRC-04).
4. `not ca.is_writable()` and command in `(delete, copy, save, rename)` → `logger.error("This archive is not writable")`, `Result(command, write_permission_failure)`. (`print` and `export` are allowed on read-only archives, e.g. CBR without `rar` executable.)
5. Dispatch: `print` → 6.6, `delete` → 6.7, `copy` → 6.8, `save` → 6.9, `rename` → 6.10, `export` → 6.11; anything else (`gui` with `--no-gui`) → `Result(None, read_failure)`. (Line 703 `command == Action.copy is not None` is a chained comparison equivalent to `command == Action.copy`; harmless.)

Port: these checks become a shared pre-step of every job item; the web app must additionally enforce KI-REQ-07 (path inside configured roots) before step 1.

### 6.5 `create_local_metadata(ca, tags_to_read, /, tags_only=False) -> (md, tags_used)`

```
md = GenericMetadata(); md.apply_default_page_list(ca.get_page_name_list())
filename_md = GenericMetadata()
if Auto_Tag__parse_filename and not tags_only:
    filename_md = ca.metadata_from_filename(Filename_Parsing__filename_parser, remove_c2c, remove_fcbd,
                    remove_publisher, split_words, allow_issue_start_with_letter, protofolius_issue_number_scheme)
file_md = GenericMetadata(); tags_used = []
for tag_id in tags_to_read:                         # order matters: later tags overlay earlier ones
    if ca.has_tags(tag_id):
        try:
            t_md = ca.read_tags(tag_id)
            if not t_md.is_empty:
                file_md.overlay(t_md, Metadata_Options__tag_merge, Metadata_Options__tag_merge_lists)
                tags_used.append(tag_id)
        except Exception as e: logger.error("Failed to load metadata for %s: %s", ca.path, e)
filename_merge = OVERLAY if Auto_Tag__prefer_filename else ADD_MISSING
md.overlay(file_md, mode=OVERLAY, merge_lists=False)
if not tags_only:
    md.overlay(filename_md, mode=filename_merge, merge_lists=False)
    md.overlay(Auto_Tag__metadata, mode=OVERLAY, merge_lists=True)   # -m always wins; REMOVE sentinel deletes a field
return md, tags_used
```

Precedence (lowest → highest): default page list < tags (in `-t` order) < filename (only fills missing fields, unless `--prefer-filename`) < `-m`.

Important: the CLI reads **only** the tags given with `-t/--tags-read`; it does **not** fall back to the GUI setting `internal__read_tags`. Without `-t`, `save`/`rename` see only filename + `-m` data (e.g. `-r` without `-t`/`-f` fails with "Can't rename without series name").

### 6.6 `print` (`-p/--print`)

* `ca is None` (no files): if `-m` metadata non-empty, outputs `"--------- CLI tags ---------"` and the metadata; returns `Result(print, success, None)`.
* If `-t` was **not** given, a one-line brief: `"[<path>: ]<archiver name> archive (<page count right-aligned width 3> pages)  tags:[ <space-separated names of tags present> ]"` (path prefix only in batch mode). Example: `"ZIP archive ( 24 pages)  tags:[ ComicRack ]"`.
* `-q` → return `Result(print, success, path)` right after the brief.
* Otherwise a blank line, then for each registered tag (registration order) that is selected (`-t` empty = all) and present: `"--------- <Tag name> tags ---------"` followed by `ca.read_raw_tags(tag_id)` with `--raw`, else `str(ca.read_tags(tag_id))`. Read errors are logged (`"Failed to read tags from %s: %s"`) and skipped.
* If `-m` is non-empty and not `--raw`: `create_local_metadata(ca, tags_read or all tags)` and output `"--------- Combined CLI, <names of tags used> tags ---------"` + metadata (preview of what `-s` would write, without online data). `tags_read` in the result is then set to **all** tag ids (inaccurate, low impact).
* Always `Status.success`, even when every read failed.

Port: "Show metadata" job; output per file as structured data (one block per tag format + raw XML/JSON view), not text.

### 6.7 `delete` (`-d/--delete`; requires `--tags-write`, which defaults to `-t`)

For each `tag_id` in `tags_write`, `delete_tags`:
* present + not dry-run: `ca.remove_tags(tag_id)` → `"<path>: Removed <Tag> tags."` (success) or `"<path>: Tag removal seemed to fail!"` (`write_failure`).
* present + dry-run: `"<path>: dry-run. <Tag> tags not removed"` (success).
* absent: `"<path>: This archive doesn't have <Tag> tags to remove."` (success).
Successful tag ids go to `tags_deleted`; the last failing status becomes `res.status`.

### 6.8 `copy` (`-c/--copy SRC[,SRC...]`; requires `--tags-write`)

1. `src_tag_names` = names of all `-c` tags; `res.tags_read` = those present in the archive.
2. None present → `"<path>: This archive doesn't have any <names> tags to copy."`, `read_failure`.
3. `res.md, res.tags_read = create_local_metadata(ca, res.tags_read, tags_only=True)` (no filename, no `-m`; multiple sources overlaid in `-c` order with `tag_merge`). Exception → logged, returns `res` with **status success** and nothing written (CLI-10).
4. For each `dst` in `tags_write` that is **not** in `-c` (a destination equal to a source is silently skipped), `_copy_tags`:
   * `--skip-existing-tags` and `dst` present → `"<path>: Already has <Tag> tags. Not overwriting."`, `existing_tags`.
   * The check "exactly one source and it equals dst → `Destination and source are same: <Tag>. Nothing to do.`" is unreachable because of the skip above.
   * not dry-run: if `apply_transform_on_bulk_operation` and `dst == "cbi"` the CBL transform (section 2) is applied (only for the ComicBookLover destination); `ca.write_tags(md, dst)` → `"<path>: Copied <src names> tags to <Tag>."` or `"<path>: Tag copy seemed to fail!"` (`write_failure`).
   * dry-run: `"<path>: dry-run.  <src names> tags not copied"` (two spaces).
   Successful destinations → `tags_written`.

Copy does **not** call `prepare_metadata` (no "Tagged with ComicTagger" note, no HTML cleanup).

### 6.9 `save` (`-s/--save`; requires `--tags-write`; help says "Must specify also at least -o, -f, or -m" — not enforced)

```
if --skip-existing-tags and ANY tags_write tag present:
    output("<path>: Already has <Tag> tags. Not overwriting."); return Result(save, existing_tags)
if batch_mode: output(f"Processing {path_to_short_str(ca.path)}...")
md, tags_read = create_local_metadata(ca, tags_read)
res = Result(save, success, ca.path, md=prepare_metadata(md, GenericMetadata(), config), tags_read=tags_read)
if Auto_Tag__online: res, match_results = online_tag(ca, md, tags_read, match_results)
if res.status != success: return res                 # match failures are not written
res.tags_written = tags_write
if write_tags(ca, res.md): match_results.good_matches.append(res)
else: res.status = write_failure; match_results.write_failures.append(res)
```

`prepare_metadata(md, new_md, config)` (`md.py`, see spec 06): CBL transform of `new_md` when `apply_transform_on_import`; `--clear-tags` starts from empty metadata; overlay with `metadata_merge` / `metadata_merge_lists`; `--auto-imprint` → `fix_publisher()`; note `"Tagged with ComicTagger <version>[ using info from <origin name>] on <%Y-%m-%d %H:%M:%S>.[ [Issue ID <id>]]"` merged via `combine_notes(..., "Tagged with ComicTagger")`; `description = cleanup_html(description, remove_html_tables) or None`; `is_empty=False`. So even an offline `-s -f` save stamps the note.

`online_tag(ca, md, tags_read, match_results)`:
* `--id <issue_id>`: `talker.fetch_comic_data(issue_id=..., on_rate_limit=None)`; `TalkerError` → `logger.error("Error retrieving issue details. Save aborted. %s")`, `fetch_data_failure` (→ `fetch_data_failures`); other exception types propagate (→ CLI-5); `None`/empty → `logger.error("No match for ID %s was found.")`, `match_failure`/`no_match` (→ `no_matches`); else `good_match`, `md = prepare_metadata(md, ct_md)` (not appended to any bucket here; `save` appends it to `good_matches`). The `--id` applies to **every** file of the batch.
* `--enable-quick-tag`: `try_quick_tag` outputs `"starting quick tag"`; `QuickTag(Quick_Tag__url, host of talker.website, talker, config, output).id_comic(ca, md, set(Quick_Tag__hash), Quick_Tag__exact_only, interactive, Quick_Tag__aggressive_filtering, Quick_Tag__max)`; `None`/empty → `"Failed to find match via quick tag"`; exceptions → `logger.exception("Quick Tagging failed: %s")`; success → `"Successfully matched via quick tag"`, `good_match`, `prepare_metadata(md, qt_md)`. On failure it falls through to normal identification.
* `query_md = md.copy()`; if issue empty and `--assume-issue-one`: `query_md.issue = "1"` — but `md`, not `query_md`, is passed on (SRC-03).
* `identify_comic(ca, md, tags_read, match_results, config, talker, partial(output, already_logged=True), on_rate_limit=None)` (spec 06) fills `online_results`, `match_status`, appends to the matching bucket; `--save-on-low-confidence` decides whether a single low-confidence match is written.

`write_tags(ca, md)`: not dry-run → `ca.write_tags(md, tag_id)` for each `tags_write` in order; first failure → `logger.error("The tag save seemed to fail for: %s!")`, return False (earlier formats already written — partial write, CLI-11); all ok → `"Save complete."`. Dry-run → with `-q`: `"dry-run option was set, so nothing was written"`; else `"dry-run option was set, so nothing was written, but here is the final set of tags:"` + `str(md)`.

### 6.10 `rename` (`-r/--rename`)

```
msg_hdr = f"{ca.path}: " if batch_mode else ""
md, tags_read = create_local_metadata(ca, tags_read)
if md.series is None: logger.error("%sCan't rename without series name"); return Result(rename, read_failure)
new_ext = ca.extension() if File_Rename__auto_extension else ""
renamer = FileRenamer(None, platform="universal" if strict_filenames else "auto", replacements=File_Rename__replacements)
renamer.set_metadata(md, ca.path.name); set_template(template); set_issue_zero_padding(issue_number_padding)
renamer.set_smart_cleanup(use_smart_string_cleanup); renamer.move = File_Rename__move; renamer.move_only = File_Rename__only_move
try: new_name = renamer.determine_name(ext=new_ext)
except ValueError: logger.exception("%sInvalid format string!\nYour rename template is invalid!\n\n%s\n\nPlease consult the template help in the settings and the documentation on the format at https://docs.python.org/3/library/string.html#format-string-syntax"); return Result(rename, rename_failure, md=md)
except Exception: logger.exception("Formatter failure: %s metadata: %s"); return Result(rename, rename_failure, md=md)
folder = get_rename_dir(ca, File_Rename__dir if File_Rename__move else None)       # section 1.4
full_path = folder / new_name
if full_path == ca.path: output(msg_hdr + "Filename is already good!"); return Result(rename, success, original, full_path, md=md)
if not dryrun:
    try: ca.rename(utils.unique_file(full_path))       # case-only rename problem: SRC-07
    except OSError: logger.exception("Failed to rename comic archive: %s"); return Result(rename, write_failure, original, full_path, md=md)
else: suffix = " (dry-run, no change)"
output(f"renamed '{original_path.name}' -> '{new_name}' {suffix}")      # trailing space when no suffix
return Result(rename, success, original_path, tags_read=tags_read, md=md)   # renamed_path NOT set (CLI-2)
```

Template semantics: section 1. The renamer is created per file. The printed new name is the requested one, not the `unique_file` result (CLI-3). `series == ""` passes the check.

Port: "Rename/Move" job with a mandatory **preview** (dry-run = preview: old → new, conflicts, case-only renames) before execution; KI-REQ-07 containment for `File_Rename__dir` and template output; two-step rename for case-only changes (SRC-07).

### 6.11 `export` (`-e/--export-to-zip`)

```
if ca.is_zip(): logger.error("%sArchive is already a zip file."); return Result(export, success, ca.path)
new_file = ca.path.with_suffix(".cbz")               # "x.cbr" -> "x.cbz"; folder "Batman v1.5" -> "Batman v1.cbz" (CLI-12)
if --abort-on-conflict and new_file.exists():
    output("%s%s already exists in the that folder.", msg_hdr, new_file.name)   # print() shows the raw "%s%s ..." followed by the values (SRC-04)
    return Result(export, write_failure, ca.path)
new_file = utils.unique_file(new_file)               # "x (1).cbz" ...
if not dryrun:
    if ca.export_as_zip(new_file):
        export_success = True
        if --delete-original:
            try: ca.path.unlink(missing_ok=True); delete_success = True
            except OSError: logger.exception("%sError deleting original archive after export")
    else: new_file.unlink(missing_ok=True)
else:
    output(msg_hdr + f"Dry-run:  Would try to create {new_file.name}" + (" and delete original." if delete_original else ""))
    return Result(export, success, ca.path, new_file)
output(msg_hdr + ("Archive exported successfully to: <name>" + (" (Original deleted) " if deleted) if export_success else "Archive failed to export!"))
return Result(export, success, ca.path, new_file)    # success even on failure (SRC-04)
```

No writability check (a new file is created next to the original). `--delete-original` on a folder archive: `unlink` of a directory raises `OSError` → only logged.

Port: "Convert to CBZ" job; verify the written ZIP (entry count) before deleting the original; deleting originals is a destructive option requiring explicit confirmation in the UI.

### 6.12 `post_process_matches` and interactive selection

```
if --summary (default True):
    for (header, bucket) in [("Successful matches:", good_matches), ("No matches:", no_matches),
                             ("File Write Failures:", write_failures), ("Network Data Fetch Failures:", fetch_data_failures)]:
        if bucket: output("", force); output(header, force); output("------------------", force); for r in bucket: output(r, force)   # str(Result)
if not summary and not interactive: return
if multiple_matches:
    output("\nArchives with multiple high-confidence matches:\n------------------", force)
    for m in multiple_matches: display_match_set_for_choice("Multiple high-confidence matches", m)
if low_confidence_matches:
    output("\nArchives with low-confidence matches:\n------------------", force)
    for m in ...: display_match_set_for_choice("Single low-confidence match" if len(m.online_results) == 1 else "Multiple low-confidence matches", m)
```

For an offline `-s`, every written file appears under "Successful matches:"; `print`/`rename`/`delete`/`copy`/`export` never fill buckets (only the blank `output("")` lines).

`display_match_set_for_choice(label, match_set)`:
* outputs `"<original_path> -- <label>:"`; sorts `online_results` in place by `md.year or 0`; lists `"    {n}. {series.name} #{md.issue} [{series.publisher}] ({md.month}/{md.year}) - {md.title}"` (n from 1; `None` printed literally).
* With `-i/--interactive`: loops `input("Choose a match #, or 's' to skip: ")` until a valid number or `s` (EOF → `EOFError`, CLI-13). On a number: re-opens the archive, `create_local_metadata(ca, tags_read)`, `fetch_metadata(issue_id)` (applies CBL transform if `apply_transform_on_import`), `prepare_metadata(md, ct_md)` (applies it **again**, C-1), `write_tags`. Fetch errors are logged `"Error retrieving issue details '%s'. Save aborted."` but an empty `GenericMetadata` is returned and the local metadata is **still written** (CLI-8). The write result is not reflected in exit code or buckets.

Port: no console prompts. Ambiguous/low-confidence files go to a **review queue** in the web UI (spec 06 / 09 match selection); the user picks a candidate later, which enqueues a single-file "apply issue" job. `--summary` becomes the job summary view.

### 6.13 Other commands

* `--version`: `parser.exit(status=1, message="ComicTagger <version>:  Copyright (c) 2012-2022 ComicTagger Team\nDistributed under Apache License 2.0 (http://www.apache.org/licenses/LICENSE-2.0)\n")` — exit code 1 (CLI-4). Web: About page.
* `--list-plugins` text output:
  ```
  Metadata Sources: (ID: Name, URL)
  {id:<10}: {name:<21}, {website}
  <blank>Comic Archive: (Enabled, Name: extension, exe)
  {enabled!s:<5}, {name():<10}: {extension():<5}, {exe}
  <blank>Tags: (Enabled, ID: Name)
  {enabled!s:<5}, {id:<10}: {name()}
  ```
  With `--json`: one compact JSON object per line: `{"type": "talker", "id", "name", "website"}`, `{"type": "archiver", "enabled", "name", "extension", "exe"}` (constructor exception → `name`/`extension` = `""`, class attributes for the rest), `{"type": "tag", "enabled", "name", "id"}`. The text variant does not catch archiver constructor exceptions (CLI-14). Web: "Plugins / formats" status page.
* `--only-save-config`: persists the merged file settings (including file-backed options given on the same command line, e.g. `--template`, `--comicvine-key`) to `settings.json` and prints `"Settings saved"` — the return value of `save_file` is ignored (CLI-15). This is the only CLI path that changes persisted settings; ordinary CLI runs apply command-line overrides transiently. Web: settings page "Save".
* No command (`Action.gui`) without `--no-gui` → GUI. With `--no-gui` and no command → `run()` with `command == gui`: every file yields `Result(None, read_failure)` (exit 3); without files the validation exits 1 ("Command requires at least one filename!").

### 6.14 Mapping CLI → web batch operations

| CLI | Web job | Per-job options |
|---|---|---|
| `-p [-t ..] [--raw] [-m ..]` | Show metadata / metadata report | tag formats, raw view, preview overrides |
| `-d --tags-write X` | Remove tags | formats to remove, dry-run |
| `-c SRC --tags-write DST` | Convert tag format | ordered sources, destinations, skip-existing, dry-run, CBL transform for CBL |
| `-s -f -m ..` | Apply metadata (offline bulk edit) | parse filename (+ parser options), prefer filename, field overrides (`-m` equivalent: field editor with "clear field" = `REMOVE`), clear existing, read formats, write formats, skip-existing, dry-run |
| `-s -o [--id ..]` | Auto-tag (online identification) | source, issue id, quick tag (+ settings), assume issue 1, use year, ignore leading numbers, save on low confidence, publisher filter, auto-imprint, review queue |
| `-r` | Rename / move | template (+ preview), padding, smart cleanup, auto extension, move + target dir, only move, strict filenames, dry-run |
| `-e [--delete-original] [--abort-on-conflict]` | Convert to CBZ | delete original, conflict policy (abort / unique name) |
| `--list-plugins` | Plugin status page | — |
| `--only-save-config` | Settings save | — |

All jobs: cancellable between files, dry-run available, per-file `Result` persisted, a per-archive lock so two jobs never write the same archive concurrently.

---

## 7. Settings model (`comictaggerlib/ctsettings/*.py`, `defaults.py`, plugin settings)

### 7.1 Framework (`settngs==0.11.0`) — semantics the port must reproduce

* Settings are registered in **groups** (`manager.add_group(name, func, exclusive_group)` or `add_persistent_group(...)`). Each setting has a `dest` (from the long flag, `-`→`_`, or the positional name), `default`, optional `type`, `choices`, `action`, `nargs`, `help`, `display_name`, and two flags: `file` (persisted in `settings.json`, default True) and `cmdline` (exposed as a CLI flag, default True).
* Flattened attribute name = `<group with non-alphanumerics replaced by "_">__<dest>`, e.g. group `"Auto-Tag"` → `Auto_Tag__online`, `"Source comicvine"` → `Source_comicvine__comicvine_key`. `settngs_namespace.py` is a **generated** typed view (`build-tools/generate_settngs.py`) of the namespace for the default plugin set; it is not a source of defaults.
* Settings file: `<user_config_dir>/settings.json`, UTF-8 JSON object `{ "<Group name>": { "<dest>": value, ... }, ... }` containing only `file=True` settings (written with `indent=2` + trailing newline). Group names are the display names with spaces (`"Issue Identifier"`, `"Auto-Tag"`, `"Source comicvine"`).
* Load pipeline (`ctsettings.parse_config`): `settngs.parse_file(definitions, path)` → `(values, success)` (`success` False when the file exists but cannot be read/parsed; a missing file is a normal first start — moderate confidence, this is library behaviour) → `validate_types` (7.5.1) → `settngs.parse_cmdline(definitions, description, epilog, args, file_options)` where **file values become the argparse defaults** (command line overrides file) → `normalize_config(file=True, cmdline=True)` fills missing values with defaults.
* Exclusive group (`"Commands"`, registered with `exclusive_group=True`): all its flags (`--version`, `-p`, `-d`, `-c`, `-s`, `-r`, `-e`, `--only-save-config`, `--list-plugins`) are mutually exclusive → argparse error, exit 2.
* Persistent groups (`"Runtime Options"`, `"Archive"`, `"Source <id>"`): values present in the file for settings that are not registered in this run (e.g. a plugin that is not installed) are preserved when the file is saved instead of being dropped.
* Saving (`ctsettings.save_file`): `settngs.clean_config(config, file=True)` (only file settings) → `"Quick Tag".url` converted with `str()` → create parent dirs + touch file if missing → `json.dumps(..., cls=SettingsEncoder, indent=2)` (`Path` → `str`; anything else non-JSON raises `TypeError`, caught: `"Failed to save config file: %s"`, returns False) → `write_text(json + "\n", "utf-8")` (not atomic, CLI-16).
* Who saves: the GUI (settings dialog OK, window close: see spec 08/09) and `--only-save-config`. Normal CLI runs never write the file.

.NET port: a `SettingsDocument` with one strongly typed class per group (`System.Text.Json`, `JsonPropertyName` = Python dest, group property names = Python group names so a ComicTagger `settings.json` can be **imported**), a `SettingsService` singleton holding the current immutable snapshot, atomic save (temp file + `File.Replace`), and a per-job `RuntimeOptions` record for the non-persisted group. Unknown groups/keys are preserved on save (persistent-group behaviour) and logged (KI-REQ-13). The `cmdline` flag is irrelevant; the `file=False` settings become per-job options.

### 7.2 Paths (`types.py::ComicTaggerPaths`, `--config`)

`ComicTaggerPaths(config_path=None)` extends `appdirs.AppDirs("ComicTagger", appauthor=None, version=None, roaming=False, multipath=False)`. If `config_path` is truthy, `path = Path(config_path).absolute()`.

| property | with `--config DIR` | without (appdirs; Windows / Linux / macOS) |
|---|---|---|
| `user_config_dir` | `DIR` | `%LOCALAPPDATA%\ComicTagger` / `~/.config/ComicTagger` / `~/Library/Application Support/ComicTagger` |
| `user_data_dir`, `user_state_dir` | `DIR` | appdirs defaults |
| `user_cache_dir` | `DIR/cache` | `%LOCALAPPDATA%\ComicTagger\Cache` / `~/.cache/ComicTagger` / `~/Library/Caches/ComicTagger` |
| `user_log_dir` | `DIR/log` | `%LOCALAPPDATA%\ComicTagger\Logs` / `~/.cache/ComicTagger/log` / `~/Library/Logs/ComicTagger` |
| `user_plugin_dir` | `DIR/plugins` | `<appdirs user_config_dir>/plugins` |
| `site_data_dir`, `site_config_dir` | appdirs (unaffected by `--config`) | |

`__str__`: `"logs: <log>, config: <config>, cache: <cache>"` (shown as the `--config` default in `--help`). Files inside: `settings.json`, `publishers.json` (optional user publisher/imprint additions), cache DBs (spec 05), `ComicTagger.log*`.

Port: one configurable data root (`appsettings.json` → `ComicBaecker:DataDir`, default `%LOCALAPPDATA%/Comicbaecker` or `/data` in containers) with the same sub-folders; library roots for KI-REQ-07 also come from server configuration, never from the web UI.

### 7.3 Complete settings catalogue

Column legend: **F** = persisted in `settings.json`, **C** = command-line flag. "Read by" lists the modules (outside `ctsettings`) that read the value. Booleans with `BooleanOptionalAction` have a `--no-<flag>` counterpart. All enum values are lower-case strings in JSON.

#### 7.3.1 Group `Commands` (exclusive, not persisted)

| name | flag(s) | type | default | meaning | read by |
|---|---|---|---|---|---|
| `version` | `--version` | bool | False | print version, exit 1 | commandline |
| `command` | `-p/--print`, `-d/--delete`, `-s/--save`, `-r/--rename`, `-e/--export-to-zip`, `--only-save-config`, `--list-plugins` (all `store_const` into `command`) | `Action` | `Action.gui` | command to run (section 6) | cli, main, commandline |
| `copy` | `-c/--copy` | `list[str]` via `tag()` | `[]` | source tag ids for copy; non-empty sets `command = Action.copy` | cli, commandline |

#### 7.3.2 Group `Runtime Options` (persistent group, every setting `file=False`) → per-job options

| name | flag(s) | type | default | meaning / validation | read by |
|---|---|---|---|---|---|
| `config` | `--config` | `ComicTaggerPaths` | `ComicTaggerPaths()` | data directory (7.2); also parsed by the pre-parser | main, tag, quick_tag, GUI windows |
| `verbose` | `-v/--verbose` (count) | int | 0 | console log level 0=WARNING,1=INFO,≥2=DEBUG; >0 suppresses `print` output (6.2). Must not be combined in short-option clusters (`-sov` is parsed differently by the pre-parser) | log, cli |
| `enable_quick_tag` | `--[no-]enable-quick-tag` | bool | False | registers the `Quick Tag` group and enables quick tag in `save -o`; also read by the pre-parser | cli |
| `enable_embedding_hashes` | `--[no-]enable-embedding-hashes` | bool | False | when False, `preferred_hash` is forced to `""` | commandline, taggerwindow |
| `preferred_hash` | `--preferred-hash` | str, `choices=hashlib.algorithms_available` | `"shake_256"` | hash algorithm passed to `ComicArchive(hash_archive=...)` (spec 03 / 01 FileHash); `""` = none | cli, fileselectionlist, taggerwindow |
| `quiet` | `-q/--quiet` | bool | False | minimal output; also passed to `IssueIdentifier` (quiet progress) | cli, tag, seriesselectionwindow |
| `json` | `-j/--json` | bool | False | JSON results on stdout, text on stderr; forced False with `--interactive` | cli, main |
| `raw` | `--raw` | bool | False | `-p` prints raw tag blocks | cli |
| `interactive` | `-i/--interactive` | bool | False | console match selection (6.12), passed to quick tag | cli |
| `dryrun` | `-n/--dryrun` | bool | False | no modification for delete/copy/save/rename/export | cli |
| `summary` | `--[no-]summary` | bool | True | print the match summary | cli |
| `directory` | `--directory`, `--no-recursive` | bool | False | do not recurse; directories are treated as (folder) comics | commandline |
| `glob` | `-g/--glob` | bool | False | Windows only: expand wildcards with `glob.glob` (non-matching patterns silently vanish) | commandline |
| `no_gui` | `--no-gui` | bool | False | force CLI; forced True when a command or `-c` is given | commandline, main |
| `abort_on_conflict` | `--abort-on-conflict` | bool | False | export: fail instead of unique name | cli |
| `delete_original` | `--delete-original` | bool | False | export: delete source after success | cli |
| `tags_read` | `-t/--tags-read` | `list[str]` via `tag()` | `[]` | tag formats to read, overlaid in order | cli, commandline, autotag windows, taggerwindow |
| `tags_write` | `--tags-write` | `list[str]` via `tag()` | `[]` → defaults to `tags_read` | tag formats to write/delete/copy-to | cli, commandline, autotag windows, taggerwindow |
| `skip_existing_tags` | `--[no-]skip-existing-tags` | bool | False | save/copy: skip archives that already have a target format | cli |
| `files` | positional `files` (`nargs="*"`) | `list[str]` | `[]` | inputs; expanded/sorted in validation | cli, commandline, gui |

`tag(types: str) -> list[str]` (`types.py`): casefolds the argument, splits with `utils.split(types, ",")` (trims, drops empty parts; spec 02), each part must be an **enabled** tag id, else `ArgumentTypeError("invalid choice: <typ> (choose from <ENABLED IDS UPPERCASE, comma-space separated>)")`; returns the canonical `tags[typ].id` list (duplicates kept). In this ComicTagger version the only built-in tag plugin is `cr` (ComicRack / ComicInfo.xml, `setup.cfg` entry point `comicapi.tags`); `cbi` (ComicBookLover) and `comet` (CoMet) exist only as optional/archived plugins — see spec 01. Note `-t` is validated against the tags enabled **before** `--no-cr` disables `cr`, see 7.5.2.

#### 7.3.3 Group `Quick Tag` (only registered with `--enable-quick-tag`; `file=True`, `cmdline=True`)

| name | flag(s) | type | default | meaning | read by |
|---|---|---|---|---|---|
| `url` | `--url`, `-u` | `utils.Url` via `utils.parse_url` | `https://comic-hasher.narnian.us` | hash search server; saved as string | cli → QuickTag |
| `max` | `--max` | int | 8 | maximum hash distance accepted (lower = stricter) | cli → QuickTag |
| `aggressive_filtering` | `--[no-]aggressive-filtering` | bool | False | stricter result filtering | cli → QuickTag |
| `hash` | `--hash` (`nargs="+"`) | `list[HashType]` (`phash`, `dhash`, `ahash`) | all three | hash kinds used for the search | cli → QuickTag |
| `exact_only` | `--[no-]exact-only` | bool | True | skip non-exact matches when exact ones exist | cli → QuickTag |

Details of their effect: `06-identification.md` (quick tag). Because the group only exists when enabled, its saved values are dropped from `settings.json` by a save made in a run without `--enable-quick-tag` (non-persistent group; moderate confidence).

#### 7.3.4 Group `internal` (`cmdline=False`; GUI state)

| name | type | default | meaning | read by |
|---|---|---|---|---|
| `install_id` | str | `uuid.uuid4().hex` (new random value at every start until saved) | single-instance IPC key of the GUI (`QLocalServer` name) | gui |
| `embedded_hash_type` | str | `"shake_256"` | hash type remembered by the GUI | taggerwindow |
| `write_tags` | `list[str]` | `["cix"]` if a `cix` tag plugin is loaded else `["cr"]` (effectively `["cr"]`) | GUI selected write formats; migrated (7.5.3) | taggerwindow |
| `read_tags` | `list[str]` | same as above | GUI selected read formats; migrated | taggerwindow |
| `last_opened_folder` | str | `""` | GUI file dialog start folder | taggerwindow |
| `window_width`, `window_height`, `window_x`, `window_y` | int | 0 | main window geometry | taggerwindow |
| `form_width`, `list_width` | int | -1 | splitter sizes (-1 = default) | taggerwindow |
| `sort_column` | int | -1 | file list sort column (-1 = none) | taggerwindow |
| `sort_direction` | int | 0 | Qt sort order | taggerwindow |
| `remove_archive_after_successful_match` | bool | False | auto-tag dialog: remove matched files from the list | autotag windows, taggerwindow |

Port: window/splitter geometry → per-user browser preferences (`localStorage`), not server settings; `install_id` not needed; `read_tags`/`write_tags` → per-user default tag formats for the editor and job dialogs.

#### 7.3.5 Group `Issue Identifier`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `series_match_identify_thresh` | `--series-match-identify-thresh` | int | 91 | minimum series-name similarity (0-100) to auto-identify | tag, autotagstartwindow, seriesselectionwindow |
| `series_match_search_thresh` | `--series-match-search-thresh` | int | 90 | minimum similarity for a search result to be kept | same |
| `border_crop_percent` | `-b/--border-crop-percent` | int | 10 | add a border-cropped cover variant when cropping removes ≥ this % of height | tag, seriesselectionwindow |
| `tpb_detection` | `--[no-]tpb-detection` | bool | False | TPB detection in identification | tag, seriesselectionwindow |
| `sort_series_by_year` | `--[no-]sort-series-by-year` | bool | True | series list sorting in the selection dialog | seriesselectionwindow |
| `exact_series_matches_first` | `--[no-]exact-series-matches-first` | bool | True | exact series name matches on top — only the settings dialog reads it (no effect found in matching code; moderate confidence, CLI-17) | settingswindow |

No range validation (negative or >100 values accepted). Port: `[Range(0,100)]`. Semantics in spec 06/09.

#### 7.3.6 Group `Filename Parsing`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `filename_parser` | `--filename-parser` | `utils.Parser` (`original`, `complicated`, `comicfn2dict`) | `original` | parser implementation (spec 04) | cli, GUI windows |
| `remove_c2c` | `--[no-]remove-c2c` | bool | False | complicated parser: drop "c2c" | cli, GUI |
| `remove_fcbd` | `--[no-]remove-fcbd` | bool | False | complicated parser: drop FCBD / free comic book day | cli, GUI |
| `remove_publisher` | `--[no-]remove-publisher` | bool | False | complicated parser: drop publisher names | cli, GUI |
| `split_words` | `--split-words` (`store_true`, **`file=False`**) | bool | False | split concatenated words before parsing (`judgedredd` → `judge dredd`) | cli, autotag windows |
| `protofolius_issue_number_scheme` | `--[no-]protofolius-issue-number-scheme` | bool | False | leading letter encodes format; implies `allow_issue_start_with_letter` (7.5.3) | cli, GUI |
| `allow_issue_start_with_letter` | `--[no-]allow-issue-start-with-letter` | bool | False | allow issue like `#X01` | cli, GUI |

#### 7.3.7 Group `Sources`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `source` | `--source` | str | `"comicvine"` | talker id used for online operations; not validated at load time — an unknown id fails only when used (`SystemExit(2)` in CLI) | cli, taggerwindow, talkeruigenerator |

#### 7.3.8 Group `Metadata Options`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `assume_lone_credit_is_primary` | `--[no-]assume-lone-credit-is-primary` | bool | False | CBL transform (section 2) | cbltransformer |
| `copy_characters_to_tags` | `--[no-]copy-characters-to-tags` | bool | False | CBL transform | cbltransformer |
| `copy_teams_to_tags` | `--[no-]copy-teams-to-tags` | bool | False | CBL transform | cbltransformer |
| `copy_locations_to_tags` | `--[no-]copy-locations-to-tags` | bool | False | CBL transform | cbltransformer |
| `copy_storyarcs_to_tags` | `--[no-]copy-storyarcs-to-tags` | bool | False | CBL transform | cbltransformer |
| `copy_notes_to_comments` | `--[no-]copy-notes-to-comments` | bool | False | CBL transform | cbltransformer |
| `copy_weblink_to_comments` | `--[no-]copy-weblink-to-comments` | bool | False | CBL transform | cbltransformer |
| `apply_transform_on_import` | `--[no-]apply-transform-on-import` | bool | False | apply CBL transform to downloaded metadata (`prepare_metadata`, `fetch_metadata`) | md, cli |
| `apply_transform_on_bulk_operation` | `--[no-]apply-transform-on-bulk-operation` | bool | False | apply CBL transform when copying to `cbi` (CLI and GUI copy) | cli, taggerwindow |
| `remove_html_tables` | `--[no-]remove-html-tables` (display name "Remove HTML tables") | bool | False | `cleanup_html`: drop tables instead of converting to text | md |
| `use_short_tag_names` | — (`cmdline=False`) | bool | False | GUI shows short tag names (ids) | taggerwindow |
| `cr` | `--[no-]cr` | bool | True | when False and other tags are enabled, the `cr` tag plugin is disabled at startup (7.5.2) | commandline, settingswindow |
| `tag_merge` | `--tag-merge` | `merge.Mode` (`overlay`, `add_missing`) | `overlay` | merge mode when overlaying multiple read tag formats | cli, GUI |
| `metadata_merge` | `--metadata-merge` | `merge.Mode` | `overlay` | merge mode for downloaded metadata | md |
| `tag_merge_lists` | `--[no-]tag-merge-lists` | bool | True | merge (vs replace) list fields when reading tags | cli, GUI |
| `metadata_merge_lists` | `--[no-]metadata-merge-lists` | bool | True | merge list fields for downloaded metadata | md |

Merge semantics: `01-metadata-and-tags.md` (`overlay`, `merge_lists`), KI-REQ-01.

#### 7.3.9 Group `File Rename`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `template` | `--template` | str | `"{series} #{issue} ({year})"` | rename template (section 1) | cli, renamewindow, settingswindow |
| `issue_number_padding` | `--issue-number-padding` | int | 3 | zero padding of `{issue}` | same |
| `use_smart_string_cleanup` | `--[no-]use-smart-string-cleanup` | bool | True | smart cleanup (1.7) | same |
| `auto_extension` | `--[no-]auto-extension` | bool | True | append archive's natural extension | same |
| `dir` | `--dir` | str | `""` | target directory when `move` (resolution in `get_rename_dir`, section 1.4) | same |
| `move` | `--[no-]move` | bool | False | move renamed files into `dir` | same |
| `only_move` | `--[no-]only-move` | bool | False | keep file name, only move | same |
| `strict_filenames` | `--[no-]strict-filenames` | bool | False | `platform="universal"` (valid on all OSs) instead of `"auto"` | same |
| `replacements` | — (`cmdline=False`) | `Replacements(literal_text: list[Replacement], format_value: list[Replacement])`, `Replacement(find, replce, strict_only)` | `DEFAULT_REPLACEMENTS` (section 1.3) | character replacement tables; stored in JSON as `[[[find, replce, strict_only], ...], [[...], ...]]` | cli, renamewindow, settingswindow |

#### 7.3.10 Group `Auto-Tag`

| name | flag(s) | F | type | default | meaning | read by |
|---|---|---|---|---|---|---|
| `online` | `-o/--online` | no | bool | False | search online during `-s` | cli, autotagstartwindow |
| `save_on_low_confidence` | `--[no-]save-on-low-confidence` | yes | bool | False | write single low-confidence matches | tag, autotag windows, taggerwindow |
| `use_year_when_identifying` | `--[no-]use-year-when-identifying` | yes | bool | True | year used in search | tag, autotag windows, taggerwindow |
| `assume_issue_one` | `-1`, `--[no-]assume-issue-one` | yes | bool | False | empty issue → `"1"` (CLI ineffective, SRC-03) | cli, autotag windows, taggerwindow |
| `ignore_leading_numbers_in_filename` | `--[no-]ignore-leading-numbers-in-filename` | yes | bool | False | strip leading digits of the series for searching | tag, autotag windows, taggerwindow |
| `parse_filename` | `-f/--parse-filename` | no | bool | False | use filename metadata (6.5) | cli, autotagstartwindow |
| `prefer_filename` | `--prefer-filename` | no | bool | False | filename overlays tags instead of filling gaps | cli, autotagstartwindow |
| `issue_id` | `--id` (`dest=issue_id`, `type=str`) | no | `str \| None` | None | fixed issue id for every file | cli, autotagstartwindow |
| `metadata` | `-m/--metadata` | no | `GenericMetadata` via `parse_metadata_from_string` (7.4) | `GenericMetadata()` | explicit overrides | cli, commandline, autotagstartwindow |
| `clear_tags` | `--[no-]clear-tags` | yes | bool | False | start from empty metadata when importing online data | md, autotagstartwindow, settingswindow |
| `publisher_filter` | `--publisher-filter` (`action="extend"`, `nargs="+"`) | yes | `list[str]` | `["Panini Comics", "Abril", "Planeta DeAgostini", "Editorial Televisa", "Dino Comics"]` | publishers hidden from search results; `Name-` removes an entry (7.5.3) | tag, seriesselectionwindow, settingswindow, autotagstartwindow |
| `use_publisher_filter` | `--[no-]use-publisher-filter` | yes | bool | False | enable the filter | same |
| `auto_imprint` | `-a`, `--[no-]auto-imprint` | yes | bool | False | `fix_publisher()` maps imprints to parent publisher | md, autotagstartwindow |

Because the file value is the argparse default and `action="extend"` appends, `--publisher-filter X` adds to the saved list rather than replacing it.

#### 7.3.11 Group `General`

| name | flag | type | default | meaning | read by |
|---|---|---|---|---|---|
| `check_for_new_version` | — | bool | False | GUI release check (section 5) | taggerwindow, settingswindow |
| `blur` | — | bool | False | GUI page-list editor "Blur" checkbox state (blurs page thumbnails); synced back when toggled | taggerwindow |
| `prompt_on_save` | `--[no-]prompt-on-save` | bool | True | GUI confirmation before saving tags | taggerwindow, settingswindow |

#### 7.3.12 Group `Dialog Flags` (`cmdline=False`)

| name | type | default | meaning | read by |
|---|---|---|---|---|
| `show_disclaimer` | bool | True | show the first-start disclaimer | taggerwindow |
| `dont_notify_about_this_version` | str | `""` | suppressed release version | taggerwindow |
| `notify_plugin_changes` | bool | True | show plugin-change notice | taggerwindow |

Port: per-user flags.

#### 7.3.13 Plugin groups (`plugin.py`, dynamic)

* Group `Archive` (persistent): for every loaded archiver with a non-empty `exe`, a setting `--<sanitize_name(exe)>` with `default = archiver.exe`, help `"Path to the %(default)s executable"`; with the default plugins only `rar` (`Archive__rar`, default `"rar"`). Archivers sharing an exe share one setting (later registration overwrites). Validation (`validate_archive_settings`): reads the **non-default** file/cmdline values (`normalize_config(..., default=False)`); for each archiver whose exe setting is set: if the value differs from its basename it is a path and is made absolute (`os.path.abspath`); the class attribute `archiver.exe` is overwritten globally.
* Group `Source <talker.id>` (persistent), per talker: `--<id>-key` (display "API Key", default `None`), `--<id>-url` (display "URL", default `None`), plus `talker.register_settings(...)` (overwrites same names). For Comic Vine (`Source comicvine`): `comicvine_key` (`str|None`, None), `comicvine_url` (`str|None`, None), `cv_use_series_start_as_volume` (bool, False, "Use series start as volume"), `comicvine_custom_parameters` (`str|None`, None, "Custom URL Parameters", url-encoded query string such as `refresh_cache=true`).
* `validate_talker_settings`: for each talker `cfg[group] = talker.parse_settings(cfg[group])`; base implementation (`comictalker.py:135-151`): non-None key/url are applied (`api_url` through `fix_url`); a key/url equal to `""` or the built-in default is reset to the default and stored back as `None` (so the default is never persisted and can change between versions). Comic Vine additionally sets `use_series_start_as_volume`, `custom_url_parameters = dict(parse_qsl(custom_parameters))`, and the rate limiter (default key → shared default limiter, own key → custom limiter; spec 05). On exception the talker is meant to be removed — see CLI-18.

Port: archiver executables are **not** configurable from the web UI (server config only, or not at all when a managed RAR library is used, KI-REQ-10) — a web-editable executable path is a remote-code-execution vector. API keys are stored encrypted (ASP.NET Data Protection) and shown masked; "empty = use default key" semantics preserved.

### 7.4 `-m/--metadata` parser (`types.py::parse_metadata_from_string`)

```
md = GenericMetadata()
if not mdstr: return md                                  # is_empty stays True
if mdstr[0] == "@": p = Path(mdstr[1:]); if not p.is_file(): raise ArgumentTypeError("Invalid filepath"); mdstr = p.read_text()   # locale encoding (CLI-19)
if mdstr[0] != "{": mdstr = "{" + mdstr + "}"          # "series: X, issue: '1'" becomes a YAML flow mapping
md_dict = yaml.safe_load(mdstr)
empty = True
for key, value in md_dict.items():
    if not hasattr(md, key): raise ArgumentTypeError(f"'{key}' is not a valid tag name")
    t = get_type(key)        # from get_type_hints(GenericMetadata): Optional[X] -> X; list[X]/set[X] -> (list|set, X); dict -> dict
    if value is None: value = REMOVE                       # "year:" (empty) erases the field on overlay
    elif t is a (collection, item) tuple:
        if value == "": value = collection()               # "series_aliases: ''" -> empty set
        else:
            if isinstance(value, str): value = [value]
            if not a Collection: raise ArgumentTypeError(f"Invalid syntax for tag '{key}'")
            each item not already of item type -> convert_value(item_type, v)
            value = collection(values)
    else: value = convert_value(t, value)
    empty = False; setattr(md, key, value)
md.is_empty = empty
```

`convert_value(t, value)`: already instance → unchanged; mapping → `t(**value)` (e.g. a `Credit` from `{person: X, role: Writer}`); non-string collection → `t(*value)`; `t is utils.Url` and str → `utils.parse_url(value)`; else `t(value)` (e.g. `int("2009")`). `ValueError`/`TypeError` → `ArgumentTypeError(f"Invalid syntax for tag {key!r}: {value!r}")`. Any other exception (YAML syntax error, non-mapping YAML, empty `@file`, attribute without type hint such as a method name) → logged `"Unable to read metadata from the commandline '%s'"` and re-raised as plain `Exception("Unable to read metadata from the commandline")` (argparse then exits with a traceback-free error only for `ArgumentTypeError`; the plain exception crashes, CLI-19). Examples from `tests/ctsettings_test.py`: `""` → no change; `"year:"` → year cleared; `"year: 2009"`; `"series:"` → cleared; `"series_aliases:"`, `"credits:"`, `"story_arcs:"` → cleared (REMOVE on overlay).

Port: replace with a typed field-override editor in the job dialog (field + value or "clear"); optionally accept YAML import via YamlDotNet with a strict whitelist of `GenericMetadata` data fields (never methods/properties).

### 7.5 Validation (run in this order after parsing)

#### 7.5.1 `validate_types` (`__init__.py`)
For every setting whose file value is **not** the default and that has a `type`: if the value is a `str`, or the default is an `Enum`, or the type is an `Enum` subclass → convert: lists of an Enum type element-wise `type(x)`, otherwise `type(value)`. Invalid values (e.g. `"tag_merge": "foo"`, `"issue_number_padding": "x"`) raise `ValueError` that is not caught → start-up crash (CLI-20, violates KI-REQ-13).

#### 7.5.2 `validate_commandline_settings` (`commandline.py:269-375`)
1. `--version` → exit 1 with version text.
2. If `Metadata_Options__cr` is False and the `cr` tag is registered and enabled and more than one tag is enabled → `tags["cr"].enabled = False` (global, affects the GUI too). This happens **after** `-t/--tags-write/-c` were type-checked, so `-t cr --no-cr` passes `tag()` and is removed again in step 6.
3. `no_gui = command != gui or no_gui or bool(copy)`.
4. Windows + `--glob`: `files = concat(glob.glob(p) for p in files)`.
5. `json and interactive` → `json = False`.
6. `tags_read` non-empty and `tags_write` empty → `tags_write = tags_read` (same list object). Then all disabled tag ids are removed from `tags_read`/`tags_write` (DEBUG `"Removing disabled tags: %s"`). `copy` is not filtered.
7. `no_gui` and no enabled tag at all and command != list_plugins → `"There are no tags enabled see --list-plugins\n"`, exit 1.
8. `no_gui` and no files: allowed for `print` with non-empty `-m`, `save_config`, `list_plugins`; otherwise `"Command requires at least one filename!\n"`, exit 1.
9. `delete` without `tags_write` → `"Please specify the tags to delete with --tags-write\n"`, exit 1; `save` without → `"Please specify the tags to save with --tags-write\n"`, exit 1.
10. `copy` non-empty → `command = Action.copy`; no `tags_write` → `"Please specify the tags to copy to with --tags-write\n"`, exit 1.
11. Files: not `--directory` → `os_sorted(set(get_recursive_filelist(files)))`; else `os_sorted(files)` (spec 02 `utils-recursive-filelist.json`, `utils-os-sorted.json`).
12. Not `enable_embedding_hashes` → `preferred_hash = ""`.
13. RAR lookup when `rar` is not on `PATH`: Windows → `add_to_path` for `C:\Program Files\WinRAR` and `C:\Program Files (x86)\WinRAR` (drive list `["C"] + {"C","D" that exist}`, so C may be added twice); macOS → parse `/usr/libexec/path_helper -s` output and prepend its PATH entries; non-Windows → also `/opt/homebrew/bin`. (Mutates the process `PATH`.)

#### 7.5.3 `validate_file_settings` (`file.py:380-392`)
1. `parse_filter`: for each publisher filter entry: `strip()`, ignore empty; ending with `-` → removal list (`x.strip("-")`, which also strips leading dashes); else append if not already present (case-sensitive, order kept). Then remove every removal entry. Result replaces the setting (and is persisted on next save).
2. `migrate_settings`: `internal__write_tags`/`internal__read_tags` that are not lists are migrated from the pre-1.6 format: int 0/1/2 → `["cbi"]`/`["cr"]`/`["comet"]`; str → `[str]`; anything else → `["cr"]`. (Note: old id `cr` may be a disabled or renamed tag in newer versions; see spec 01 for `cr`/`cix`.)
3. `protofolius_issue_number_scheme` → `allow_issue_start_with_letter = True` (persisted on next save).
4. `File_Rename__replacements` rebuilt from JSON lists: `Replacements([Replacement(*x[:3]) for x in r[0]], [... r[1]])`; malformed JSON (fewer than 3 items, not two lists) → `IndexError` crash (CLI-20).

#### 7.5.4 `validate_plugin_settings` (`plugin.py`)
`validate_archive_settings` then `validate_talker_settings` (7.3.13).

### 7.6 Port notes for the settings model

* Model: `record ComicTaggerSettings(IssueIdentifierSettings IssueIdentifier, FilenameParsingSettings FilenameParsing, SourcesSettings Sources, MetadataOptions MetadataOptions, FileRenameSettings FileRename, AutoTagSettings AutoTag, GeneralSettings General, Dictionary<string, JsonElement> Unknown ...)` + `Dictionary<string, TalkerSettings>` for sources; enums serialized as lower-case strings (`JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)`).
* Validation with DataAnnotations/`IValidateOptions<T>`: thresholds 0-100, padding 0-10, `Quick_Tag__max` ≥ 0, template parse check (section 1), `File_Rename__dir` inside library roots (KI-REQ-07), `Sources__source` must be a registered talker. Invalid values → default + warning (KI-REQ-13), never a crash.
* Scope split: **server** (paths, executables, roots), **global library settings** (Issue Identifier, Filename Parsing, Sources, Metadata Options, File Rename, Auto-Tag persisted parts, Source API keys), **per user** (internal GUI state, Dialog Flags, General), **per job** (Runtime Options, Auto-Tag `file=False` options, Quick Tag toggle).
* Settings changes apply to new jobs only; running jobs keep their snapshot (KI-REQ-12).
* Import/export of a ComicTagger `settings.json` (same group/key names) is a cheap compatibility feature.

---

## 8. Test vectors for this area

| file | content | section |
|---|---|---|
| `testdata/cli-rename-templates.json` | 47 template → file name cases (`md_test`, `"cory doctorow #1.cbz"`) | 1.11 |
| `testdata/cli-rename-extra.json` | 77 additional renamer cases with their own metadata definitions (first element) | 1.9-1.12 |
| `testdata/cli-formatter-helpers.json` | `rstrip`, `strip_internal`, `split_replacement`, `convert_field`, `handle_replacements`, `is_strict`, `IssueString.as_string`, `log.get_filename` | 1.7, 4 |
| `testdata/cli-cbl-transform.json` | CBL transform, `expected_original` vs `expected_fixed` | 2 |
| `testdata/gui-main-gtin.json` | GTIN validation (shared with spec 08) | 3 |
| `testdata/utils-recursive-filelist.json`, `utils-os-sorted.json`, `utils-unique-file.json`, `archives-unique-file.json` | file list expansion/sorting, unique names used by rename/export | 6.3, 6.10, 6.11 |
| `tests/ctsettings_test.py` (8 cases, listed in 7.4) | `-m` parser | 7.4 |

CLI/settings behaviour (6, 7) has no extracted JSON vectors; port tests should be written per job type from the pseudo-code above (one test per output message / status branch) and per validation rule in 7.5.

---

## Known bugs & fixes

Severity: **high** = data loss/corruption, security or crash in normal use; **medium** = wrong result or misleading status in normal use; **low** = cosmetic or rare. Locations are in `reference/comictagger`. Cross-cutting items from `10-known-github-issues.md` are referenced, not repeated. (CLI-1 is intentionally unused: the double CBL transform is C-1.)

| ID | location (file:line) | defect | failing scenario | fix for the port | severity |
|---|---|---|---|---|---|
| R-1 | `comictaggerlib/filerenamer.py:346` (= SRC-05) | `md_dict = vars(md)` is the live `__dict__`; formatting writes zero-padded issue and helper keys into the metadata. | Rename preview in the GUI, then save: issue `"1"` is saved as `"001"`; helper keys leak. | Build the field dictionary from a copy; renderer is pure (1.12). | high |
| R-2 | `filerenamer.py:369` (SRC-06) | `datetime(year, month or 1, day or 1)` raises for invalid month/day. | Metadata month 13 or 31 Feb → whole rename fails with "Formatter failure". | Build `date` only for valid dates, else `None`. | medium |
| R-3 | `filerenamer.py:43-48` | Relative / empty `rename_dir` resolves against the process CWD; `""` = CWD. | `--move --dir ""` moves files into the program's working directory. | Treat empty as "archive directory"; resolve relative to a configured base; KI-REQ-07 containment. | medium |
| R-4 | `filerenamer.py:405-409` (SRC-06) | `..` components from template or metadata kept verbatim → path traversal; absolute templates silently made relative. | Series `".."` or template `"../{series}"` moves files outside the library. | Reject `.`/`..` components; full-path containment check (1.12). | high |
| R-5 | `filerenamer.py:153` | Operator precedence: `r == "-" and value is None or value == ""` → `{x+repl}` with `""` returns the replacement. | `{title+X}` with empty title renders `X`. | Keep for template compatibility but document; or parenthesise (`r == "-" and (value is None or value == "")`) behind a compatibility flag. Confidence: high that it is unintended. | low |
| R-6 | `filerenamer.py:258-264` | Smart cleanup strips trailing punctuation from the previous piece even if it is a field value. | `{title}{price}` with title "Why?" and no price → "Why". | Only clean literal text pieces. | low |
| R-7 | `filerenamer.py:76` (format_field) | `{issue:04}` on the pre-padded string left-aligns with `0` fill. | `"001"` → `"0010"`. | Treat numeric-looking issue specially or document; preview shows the result. | low |
| R-8 | `filerenamer.py:408` (pathvalidate `max_len=255`) | Truncation by characters before the extension is appended. | Long titles with multi-byte chars exceed 255 bytes → OS error on Linux; extension pushes Windows names over 255. | Limit `stem + ext` by UTF-8 bytes (Linux) / UTF-16 units (Windows). | medium |
| R-9 | `filerenamer.py:407` | `fmt.warnings` accumulates across components → duplicate warnings. | Template with folders shows the same warning several times. | Collect per call, distinct. | low |
| R-10 | `filerenamer.py:405` | Template split on `/` and `\` before formatting, so a format spec containing `/` breaks. | `{date:%m/%d/%Y}` produces folders / garbage. | Parse fields first, split path separators only in literal text. | low |
| C-1 | `cli.py:141-142` + `md.py:15-16` | CBL transform applied twice in the interactive selection path (`fetch_metadata` then `prepare_metadata`). | `-s -o -i` with `apply_transform_on_import` and `copy_notes_to_comments`: description gets duplicated separators (C-3). | Apply the transform exactly once (in `prepare_metadata`). | low |
| C-2 | `cbltransformer.py:56` | Lone penciller: `c.primary = False` resets the flag just set and an originally-true flag. | Single penciller marked primary loses primary. | Restore the original flag; only add the Artist credit. | low |
| C-3 | `cbltransformer.py:76-78` | `"\n\n"` appended before the containment check → non-idempotent growth. | Running the transform twice adds blank lines each time. | Append separator only when notes are appended; trim before checking. | low |
| G-1 | `comictaggerlib/gtinvalidator.py:45` | GS1 weights counted from the left. | Valid UPC-A `036000291452` rejected. | Weights from the right (section 3). | medium |
| L-1 | `comictaggerlib/log.py:23` | `doRollover()` at start-up fails when another instance holds the file (Windows). | Second concurrent start crashes with `PermissionError`. | Serilog/NLog with shared rolling files; single server process. | low |
| V-1 | `comictaggerlib/versionchecker.py:49` | `release["tag_name"]` outside the `try`. | GitHub rate-limit JSON → `KeyError` in GUI thread. | `TryGetProperty`, never throw. | low |
| V-2 | `versionchecker.py:41` | `requests.get` without timeout. | Hanging network → check never returns. | `HttpClient.Timeout = 10 s`. | low |
| CLI-2 | `cli.py:625` | Successful (non-dry-run) rename returns `Result` without `renamed_path`. | `-r --json` output has `"renamed_path": null` for every renamed file; summary/`str(Result)` shows only the old path. | Set `renamed_path` to the final path actually used. | medium |
| CLI-3 | `cli.py:617,624` | Message prints the requested name, not the `unique_file` result. | Target exists → file becomes `"X (1).cbz"` but output says `-> 'X.cbz'`. | Report the actual destination; flag conflicts in the preview. | low |
| CLI-4 | `ctsettings/commandline.py:270-275` | `--version` exits with status 1. | Scripts treat `comictagger --version` as failure. | N/A in web (About page); if a CLI is kept, exit 0. | low |
| CLI-5 | `main.py:340-343` | Exceptions inside `CLI.run` are logged and the process exits 0. | A crash in the middle of a batch looks like success to scripts. | Job status `Failed` + error message; per-file isolation (KI-REQ-03). | medium |
| CLI-6 | `main.py:330-333` | Stray `True` argument printed after the Metron message. | Output ends with `" True"`. | Cosmetic; not ported. | low |
| CLI-7 | `cli.py:72-95`, `cli.py:640` (part of SRC-04) | `output()` logs printf-style but prints space-joined; callers pass printf args. | `--abort-on-conflict` prints `"%s%s already exists in the that folder. <hdr> <name>"`. | Structured messages (template + args) rendered once. | low |
| CLI-8 | `cli.py:133-139,194-198` (related SRC-02) | Interactive choice: fetch failure returns empty metadata, local metadata is still written with a "Tagged with" note; result not reflected in exit code/summary. | Network error after choosing a match → file rewritten without online data, user told "Save aborted". | Abort the write on fetch failure; result `FetchFailed`. | medium |
| CLI-9 | `cli.py:127-130` | "Files tagged with metadata provided by …" depends only on the last file's `online_results`. | Batch whose last file had no match omits the attribution although others were tagged (and vice versa). | Attribution in job summary if any file used online data. | low |
| CLI-10 | `cli.py:416-420` | Copy: exception while reading source tags returns `res` with status `success`. | Corrupt source tags → reported as success, nothing written. | Status `ReadFailed` with reason. | medium |
| CLI-11 | `cli.py:146-152` | Multi-format write stops at the first failure after earlier formats were written. | `--tags-write cr,cbi` with failing cbi → archive has new CR, old CBI, status write_failure. | Write all formats in one atomic archive update (KI-REQ-02) or report per-format status. | medium |
| CLI-12 | `cli.py:637` | `with_suffix(".cbz")` replaces the "extension" of folder archives / dotted names. | Folder `"Batman v1.5"` → `"Batman v1.cbz"`; file `"X.v2"` (no ext) → `"X.cbz"`. | For directories append `.cbz`; only replace known archive extensions. Confidence: high for folders. | low |
| CLI-13 | `cli.py:183-186` | `input()` without EOF handling. | `-i` with stdin closed (cron, pipe) → `EOFError` crash. | No console prompts in the web app (review queue). | low |
| CLI-14 | `main.py:212-214` | Text `--list-plugins` does not guard archiver construction (JSON variant does). | Archiver plugin whose constructor raises → traceback instead of list. | Per-plugin try/catch on the status page. | low |
| CLI-15 | `main.py:296-302` | `save_file` result ignored; "Settings saved" printed even on failure. | Read-only config dir → user told the key was saved. | Return/propagate save errors to the UI. | low |
| CLI-16 | `ctsettings/__init__.py:112-118` | Settings written in place (`write_text`), not atomically. | Crash/disk full during save → empty/corrupt `settings.json` → next start "Failed to load settings". | Temp file + atomic replace; keep `.bak`. | medium |
| CLI-17 | `ctsettings/file.py:79-84` | `exact_series_matches_first` is only read by the settings dialog (no consumer in matching code found). Confidence: moderate. | Toggling the option has no effect. | Implement in series ranking (spec 06/09) or drop. | low |
| CLI-18 | `ctsettings/plugin.py:88-94` | On talker settings failure `del comictaggerlib.ctsettings.talkers[talker.id]` targets a module dict that is never filled → `KeyError` inside `except`; the talker also stays in `App.talkers`. | A talker whose `parse_settings` raises (e.g. malformed custom parameters) crashes start-up instead of being disabled. | Catch per talker, mark it unavailable with the reason, continue. | medium |
| CLI-19 | `ctsettings/types.py:124-169` | `-m` parser: `@file` read with locale encoding; empty file → `IndexError`; YAML/attribute errors re-raised as plain `Exception` (crash instead of usage error); `hasattr` accepts method names. | `-m @meta.yaml` with UTF-8 umlauts on Windows → mojibake; `-m "overlay: 1"` → crash. | Typed override editor; YAML import UTF-8 with field whitelist and validation messages. | low |
| CLI-20 | `ctsettings/__init__.py:49-67`, `ctsettings/file.py:388-391` | Invalid typed values in `settings.json` (enum string, non-int, malformed replacements) raise uncaught `ValueError`/`IndexError`. | Hand-edited `"tag_merge": "Overlay"` or `"issue_number_padding": "3a"` → ComicTagger cannot start. | Per-setting validation, fallback to default + warning (KI-REQ-13). | medium |
| CLI-21 | `ctsettings/commandline.py:277-284,305-318` | `--no-cr` disables the tag after `-t/--tags-write/-c` were validated; `-c` sources are not filtered for disabled tags. | `-c cr --tags-write cbi --no-cr` still reads CR; `-t cr --no-cr -s` exits "Please specify the tags to save". | Validate tag selections against the final enabled set with a clear message. | low |
| CLI-22 | `ctsettings/file.py:345-346` | Publisher filter removal uses `strip("-")` (also leading dashes) and makes names ending in `-` impossible. | Publisher `"-X-"` cannot be added/removed as intended. | Store add/remove as explicit operations in the UI. | low |
| SRC-03 | `cli.py:503-515` | Assume issue 1 has no effect in the CLI. | see `10-known-github-issues.md` | Apply to the search terms. | medium |
| SRC-04 | `cli.py:97-107,640,672-676,691` | Wrong statuses / action / printf output (export failure = success, non-comic = `rename`, `-p` without files always 0). | see `10-known-github-issues.md` | Honest status/exit codes. | medium |
| SRC-07 | `cli.py:609-617`, `comicapi/utils.py:548-555` | Case-only rename on case-insensitive FS yields `"name (1).cbz"`. | see `10-known-github-issues.md` | Same-file detection + two-step rename. | medium |
