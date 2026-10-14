# 04 – Filename lexer & parser (comicapi/filenamelexer.py, comicapi/filenameparser.py)

Status: complete (sections 1-4 and "Known bugs & fixes").

Reference sources (Python):

- `comicapi/filenamelexer.py` (424 lines) – hand-written lexer (port of Go `text/template/parse` lexer style).
- `comicapi/filenameparser.py` (1311 lines) – (a) the legacy regex/heuristic `FileNameParser` class ("original parser") and
  (b) the token based state-machine `Parser` + `Parse()` function ("complicated parser").
- Callers: `comicapi/utils.py: parse_filename()` (selects one of three parsers incl. the third-party `comicfn2dict`),
  `comictaggerlib/main.py` (adds publishers to the lexer keyword table at startup), `comictaggerlib/taggerwindow.py`
  (GUI uses `FileNameParser` for a few helpers).
- Tests: `tests/filenameparser_test.py`, vectors in `testing/filenames.py`.
- Test vectors extracted to `docs/spec/testdata/filename-*.json` (see the test data section).

---

## 1. Lexer (`comicapi/filenamelexer.py`)

### 1.1 Overview

The lexer turns the *basename* of a path into a flat list of `Item` tokens. It is a state machine where each state is a
function `(Lexer) -> nextState | null`. `Lexer.run()` starts with `lex_filename` and loops until a state returns `null`.
All tokens are appended to `Lexer.items` (no channel/iterator – the full list is produced eagerly).

Entry point:

```python
def Lex(filename: str, allow_issue_start_with_letter: bool = False) -> Lexer:
    lex = Lexer(os.path.basename(filename), allow_issue_start_with_letter)
    lex.run()
    return lex
```

- `os.path.basename` is platform dependent: on Windows it splits on both `/` and `\` (and strips a drive like `C:`), on
  POSIX only on `/`. **Port:** the web app should pass the real file name (`Path.GetFileName(fullPath)` of the server
  path). If a raw path string may arrive, take the last segment after `/` (and after `\` only when running on Windows),
  i.e. `Path.GetFileName`. On Linux a `\` remaining in the name is lexed as an `Operator` token (see `is_operator`).
- The extension is **not** removed by the lexer; `.cbz` becomes `Dot` + `ArchiveType`.

### 1.2 Code points vs. UTF-16

Python strings are sequences of Unicode **code points**; all positions (`Item.pos`, `Lexer.pos`, `Lexer.start`) are
code-point indices and all character classification is per code point. A .NET `string` is UTF-16; characters outside the
BMP (emoji, some CJK extension chars, mathematical alphanumerics) are surrogate pairs.
**Port:** convert the input once to an array of code points (`Rune[]` via `str.EnumerateRunes().ToArray()`) and run the
lexer over that array; build token values from rune slices; classify with `Rune.GetUnicodeCategory`, `Rune.IsLetter`,
etc. Then `pos` values match the Python test vectors exactly (the vectors in `testdata/filename-lexer-tokens.json`
store Python code-point positions). Lone surrogates cannot occur in valid file names on Windows/Linux after .NET decoding
(they become U+FFFD), so `EnumerateRunes` is safe.

### 1.3 `ItemType` enum (values are `auto()` 1..25; order only matters for debugging)

| # | Name | Meaning |
|---|------|---------|
| 1 | `Error` | Error occurred; `val` is the error message text. Lexing stops (no EOF token follows!) |
| 2 | `EOF` | End of input; `val` is `""` |
| 3 | `Text` | Generic word (also numbers with letter suffix like `80th`, currency-prefixed numbers like `$5`) |
| 4 | `LeftParen` | `(` |
| 5 | `Number` | Simple number (may contain `.` and `,`, may start with `'` or `.` – see `lex_number`) |
| 6 | `IssueNumber` | Number preceded by `#` – value includes the `#` (e.g. `#08`, `#1.5`, `#12b`, `#A1` with letter option) |
| 7 | `RightParen` | `)` |
| 8 | `Space` | Run of space characters (`' '`, `'_'`, `'\t'`) |
| 9 | `Dot` | `.` |
| 10 | `LeftBrace` | `{` |
| 11 | `RightBrace` | `}` |
| 12 | `LeftSBrace` | `[` |
| 13 | `RightSBrace` | `]` |
| 14 | `Symbol` | Punctuation / symbol (Unicode category P* or S*, except `.`) |
| 15 | `Skip` | `__` or `--` – "no title, issue or series information beyond" |
| 16 | `Operator` | `-`, `|`, `:`, `;`, `/`, `\` (runs of `-|:;`) |
| 17 | `Calendar` | English month / weekday name or abbreviation |
| 18 | `InfoSpecifier` | `volume`, `vol`, `vol.`, `v`, `of`, `covers` (+ an optional trailing `.` consumed) |
| 19 | `ArchiveType` | `cbr`, `cbz`, `cbt`, `cb7`, `rar`, `zip`, `tar`, `7z` |
| 20 | `Honorific` | `mr`, `ms`, `mrs`, `dr` (+ optional trailing `.`) |
| 21 | `Publisher` | `dc`, `marvel` + every single-word publisher/imprint name added at runtime (see 1.4) |
| 22 | `Keywords` | declared but never produced |
| 23 | `FCBD` | `fcbd`, `freecomicbookday` |
| 24 | `ComicType` | `annual` |
| 25 | `C2C` | `c2c` |

`braces` = `[LeftBrace, LeftParen, LeftSBrace, RightBrace, RightParen, RightSBrace]` (module-level list, used by the
parser).

`eof = chr(0)` – the sentinel returned by `get()`/`peek()` past the end. **Port:** use a sentinel (e.g. `Rune` value 0 or
`-1` as int) and make every classifier return `false` for it. In Python `unicodedata.category("\x00") == "Cc"`,
`"\x00".isnumeric()` etc. are all False and `"\x00" in "-+."` is False, so the sentinel never matches any class.
(If the input itself contains a NUL the Python lexer treats it as end of input – irrelevant, NUL cannot appear in file
names.)

### 1.4 Keyword table `key` (module-level, **mutable global**)

Exact content (keys are matched against `word.casefold()`):

```
"fcbd": FCBD, "freecomicbookday": FCBD,
"cbr": ArchiveType, "cbz": ArchiveType, "cbt": ArchiveType, "cb7": ArchiveType,
"rar": ArchiveType, "zip": ArchiveType, "tar": ArchiveType, "7z": ArchiveType,
"annual": ComicType,
"volume": InfoSpecifier, "vol.": InfoSpecifier, "vol": InfoSpecifier, "v": InfoSpecifier, "of": InfoSpecifier,
"dc": Publisher, "marvel": Publisher,
"covers": InfoSpecifier,
"c2c": C2C,
"mr": Honorific, "ms": Honorific, "mrs": Honorific, "dr": Honorific,
```

Notes:
- `"vol."` and `"7z"` can never be produced as a *lookup* hit by the lexer: words never contain `.`, and `7z` starts
  with a digit so it is lexed by `lex_number` as `Text "7z"`. The `.` is instead appended by `accept(".")` for
  InfoSpecifier/Honorific words (token value `vol.`). Keep the entries for fidelity.
- **Runtime mutation:** `comictaggerlib/main.py` (startup, ~line 283) and `tests/conftest.py` iterate over publisher
  and imprint names and do
  `if " " not in publisher and publisher not in key: key[publisher] = ItemType.Publisher`
  (see section 6 for the exact source of the names). Only single-word publisher names are added. This is why the test
  vector `[Fawcett]` produces a `Publisher` token.
  **Port:** do not use a mutable static dictionary. Build an immutable `LexerKeywords` object once at startup
  (`FrozenDictionary<string, ItemType>` with the static entries + single-word publisher names, static entries win on
  conflict, i.e. "not in key") and inject it into the lexer. This also avoids races in the multi-user Blazor server.

### 1.5 `Item`

```
Item(typ: ItemType, pos: int, val: str)  # pos = code-point index of first char (lexer.start at emit time)
item.no_space = False                    # mutable flag, set/used by the parser (see parser section)
repr: f"{val}: index: {pos}: {typ}"
```

### 1.6 `Lexer` fields

| field | init | meaning |
|-------|------|---------|
| `input` | basename | string being scanned |
| `state` | None | next state function |
| `pos` | **-1** | index of the last *consumed* code point (starts before the string) |
| `start` | 0 | start index of the pending token |
| `lastPos` | 0 | unused |
| `paren_depth`, `brace_depth`, `sbrace_depth` | 0 | nesting counters for `()`, `{}`, `[]` |
| `items` | [] | output list |
| `allow_issue_start_with_letter` | False | if True `#A1`-style issue numbers are allowed |

### 1.7 Primitive operations (exact semantics)

```
get():   if pos >= len(input)-1: pos += 1; return EOF     # NOTE pos can move past the end (len, len+1, ...)
         pos += 1; return input[pos]
peek():  if pos >= len(input)-1: return EOF
         return input[pos+1]
backup(): pos -= 1
emit(t): items.append(Item(t, start, input[start : pos+1])); start = pos + 1
         # Python slicing clamps: if pos+1 > len the slice just ends at len. PORT: clamp the end index
         # (Math.Min(pos+1, len)) and treat start >= end as empty string. EOF is emitted with pos == len so
         # val == "" and Item.pos == start (== len for a normal end).
ignore(): start = pos      # unused (and would be off by one); do not port
accept(valid): c = get(); if (valid is string and c in valid) or (valid is predicate and valid(c)): return True
               backup(); return False
accept_run(valid): initial = pos; while get() matches valid: continue
                   backup(); return initial != pos       # True if at least one char consumed
scan_number():
    digits = "0123456789.,"
    if not accept_run(lambda x: x.isnumeric() or x in digits): return False
    if input[pos] == ".": backup()       # drop exactly ONE trailing dot ("12." -> "12", "1.." -> "1.")
    accept_run(str.isalpha)              # letter suffix: "12b", "80th", "1st"
    return True
run(): state = lex_filename; while state: state = state(self)
errorf(lex, message): items.append(Item(Error, lex.start, message)); return None   # terminates the run
```

Caution for `accept_run`/`accept` with a string: Python `ch in "abc"` is substring membership; with a single code point
it is plain set membership. The EOF sentinel never matches.

### 1.8 Character classes (exact)

```
is_space(c)        = c in "_ \t"                       # underscore counts as space!
is_alpha_numeric(c)= c.isalpha() or c.isnumeric()
is_operator(c)     = c in "-|:;/\\"                    # '-', '|', ':', ';', '/', '\'
is_symbol(c)       = unicodedata.category(c)[0] in "PS" and c != "."   # any Punctuation or Symbol category
currency(c)        = unicodedata.category(c) == "Sc"
```

Python → .NET mapping (per code point, use `Rune`):

| Python | Definition | .NET |
|--------|-----------|------|
| `str.isalpha()` | category in Lu, Ll, Lt, Lm, Lo | `Rune.IsLetter(r)` (identical set) |
| `str.isnumeric()` | Unicode property Numeric_Type in {Decimal, Digit, Numeric}: Nd, Nl, No **and** CJK ideographs with a numeric value (一 二 三 四 五 六 七 八 九 十 百 千 万 億 兆 零 〇 廿 卅 and the financial numerals 壹 貳 參 肆 伍 陸 柒 捌 玖 拾 佰 仟 萬 …, all category Lo) | `Rune.IsNumber(r)` covers Nd/Nl/No only. For fidelity add a static table of the code points where Python `isnumeric()` is True but `Rune.IsNumber` is False (a few hundred, generate once with a Python script: `[c for c in range(0x110000) if chr(c).isnumeric() and unicodedata.category(chr(c))[0] != 'N']`). Pragmatic option: accept the difference (only changes tokenisation of CJK numerals; such ideographs are then letters → Text). Document the choice. |
| `str.isdigit()` | Numeric_Type in {Decimal, Digit}: Nd + superscripts / circled digits (², ①) | `Rune.IsDigit` is Nd only. Used only once (`'` + digit). Use `IsDigit` or a table. |
| `unicodedata.category(c)` | 2-letter category | `Rune.GetUnicodeCategory(r)` → map enum to the 2-letter code. .NET's Unicode version may differ slightly from the Python build's `unicodedata.unidata_version`. |
| `str.casefold()` | full Unicode case folding (`ß`→`ss`, `ſ`→`s`, Kelvin `K`→`k`) | `ToLowerInvariant()` is close; differences only matter for exotic characters (e.g. `mſ` casefolds to `ms` → Honorific in Python). Acceptable; optionally special-case `ß`, `ſ`. |
| `str.title()` | see `cal()` | see below |

### 1.9 State functions

All states return the next state or `None` (stop). After an `emit`, `start == pos+1`.

#### `lex_filename` (main dispatcher)

```
r = get()
1. r == EOF:
     if paren_depth != 0: errorf("unclosed left paren"); return None
     if brace_depth != 0: errorf("unclosed left paren"); return None      # sic: same message for braces
     # NOTE: sbrace_depth is NOT checked – an unclosed '[' is accepted
     emit(EOF); return None
2. is_space(r):
     if r == "_" and peek() == "_": get(); emit(Skip)        # "__" (only when the run STARTS with "__")
     else: return lex_space
3. r == ".":
     n = peek()
     if n.isnumeric() and pos > 0 and is_space(input[pos-1]): return lex_number   # " .5" → Number ".5"
     emit(Dot); return lex_filename
4. r == "'":
     n = peek()
     if n.isdigit(): return lex_number                         # "'99" → Number "'99"
     if is_symbol(n): accept_run(is_symbol); emit(Symbol)     # value "'" + following symbols
                                                              #  (note: '(' ')' '[' are Ps/Pe → swallowed too!
                                                              #   e.g. "'(" → Symbol "'(" and paren_depth NOT incremented)
     else: return lex_text                                    # "'s" → Text "'s"; "'" at end → Text "'"
5. r.isnumeric(): backup(); return lex_number
6. r == "#":
     if allow_issue_start_with_letter and is_alpha_numeric(peek()): return lex_issue_number
     elif peek().isnumeric() or peek() in "-+.": return lex_issue_number
     emit(Symbol)                                             # lone "#"
7. is_operator(r):
     if r == "-" and peek() == "-": get(); emit(Skip)         # "--"
     else: return lex_operator
8. is_alpha_numeric(r): backup(); return lex_text            # (numeric already handled → letters only)
9. r == "(": emit(LeftParen); paren_depth += 1
10. r == ")": emit(RightParen); paren_depth -= 1
      if paren_depth < 0: errorf("unexpected right paren " + r); return None    # RightParen token IS emitted first
11. r == "{": emit(LeftBrace); brace_depth += 1
12. r == "}": emit(RightBrace); brace_depth -= 1
      if brace_depth < 0: errorf("unexpected right brace " + r); return None
13. r == "[": emit(LeftSBrace); sbrace_depth += 1
14. r == "]": emit(RightSBrace); sbrace_depth -= 1
      if sbrace_depth < 0: errorf("unexpected right brace " + r); return None
15. is_symbol(r):
      if category(r) == "Sc": return lex_currency
      accept_run(is_symbol); emit(Symbol)                    # run of symbols, e.g. "!!", "+", "&", "@#", "),"?? no:
                                                              # NOTE the run includes ANY P*/S* char (except '.'),
                                                              # so "!(" → ONE Symbol "!(" and the '(' is NOT a
                                                              # LeftParen and paren_depth is not incremented!
16. else: errorf("unrecognized character in action: " + repr(r)); return None
         # repr(r) is Python's repr, e.g. "'\\xa0'" – exact text irrelevant for the port
return lex_filename
```

Important ordering consequences:
- Branch 15's `accept_run(is_symbol)` swallows following brackets, quotes, `#`, `'`, `-` (Pd!), `:`/`;` (Po) etc.:
  `"!-"` → Symbol `!-`; `",("` → Symbol `,(`. Only the *first* char is dispatched by the earlier branches.
- Branch 15 includes `,` `!` `&` `+` `=` `~` `@` `"` `` ` `` `^` `<` `>` `©` `%`, emoji (So), and typographic quotes:
  `’` (U+2019, Pf) → a typographic apostrophe splits `Batman’s` into `Text Batman`, `Symbol ’`, `Text s` while ASCII
  `'` keeps it as one word. En/em dashes `–` `—` (Pd) are Symbols, not Operators.
- Branch 16 is reached by: Unicode separators other than space/tab (`U+00A0` NBSP, `U+2002–U+200A`, `U+3000`
  ideographic space – category Zs), line/paragraph separators (Zl/Zp), control chars (Cc, e.g. `\r`, `\n` – possible
  on Linux file names), format chars (Cf, e.g. `U+200B` zero width space, `U+200D` ZWJ in emoji sequences, `U+00AD`
  soft hyphen, `U+FEFF` BOM, `U+200E` LRM), **combining marks (Mn/Mc/Me)** – e.g. NFD-normalised accents as produced by
  macOS file systems / some SMB shares (`e` + `U+0301`), private use (Co), unassigned (Cn). In all these cases lexing
  stops with an `Error` token and **no EOF token** (see Known bugs FN-01).
- `-` is always an operator; a hyphen inside a word (`Spider-Man`) splits into `Text`, `Operator`, `Text`.

#### `lex_space`
```
accept_run(is_space); emit(Space); return lex_filename
```
(First space char already consumed; a run like `" __ "` is ONE Space token – Skip is only produced by `__` at the
start of a run.)

#### `lex_operator`
```
accept_run("-|:;"); emit(Operator); return lex_filename
```
The first operator char is already consumed (may be `/` or `\`); following `-|:;` chars are merged
(`":-"` → Operator `:-`). `--` at the start is handled before (Skip), but `-:-` → Operator `-:-`, `:--` → Operator `:--`.

#### `lex_text`
```
loop:
  r = get()
  if is_alpha_numeric(r) or r in "'":            # r == "'" (EOF never matches)
     if r.isnumeric():                          # digit inside a word, e.g. "v1", "vol2", "Aug23"
        word = input[start : pos]               # text BEFORE this digit
        if key.get(word.casefold()) == InfoSpecifier:
            backup(); emit(InfoSpecifier); return lex_filename        # "v1" → InfoSpecifier "v", Number "1"
        elif cal(word):
            backup(); emit(Calendar); return lex_filename             # "Aug23" → Calendar "Aug", Number "23"
        # otherwise the digit is part of the word ("x2", "c2c", "cb7")
  else:
     backup()
     word = input[start : pos+1]
     if word.casefold() in key:
        if key[word.casefold()] in (Honorific, InfoSpecifier): accept(".")   # "vol." / "Mr." / "v." / "of."
        emit(key[word.casefold()])               # token type from the table, value = original case (+ ".")
     elif cal(word): emit(Calendar)
     else: emit(Text)
     break
return lex_filename
```
- Words may contain letters, numerics and ASCII `'` (`Batman's`, `O'Neil`, `Rock'n'roll`).
- A word starting with `'` (entered from branch 4) keeps the leading apostrophe in its value.
- When the numeric-in-word check matches, the digit is pushed back and lexed by `lex_number` from `lex_filename`.
- Note: the InfoSpecifier/Calendar split happens on every numeric char, but the `word` always starts at `start`, so
  only a prefix that is exactly a keyword/month splits (`"Vol2"` splits, `"Revol2"` does not).

#### `cal(value)`
```
return value.title() in set(chain(calendar.month_abbr, calendar.month_name, calendar.day_abbr, calendar.day_name))
```
- The `calendar` names are **locale dependent** (`strftime('%b')` etc. under the current LC_TIME). ComicTagger does not
  set LC_TIME, so in practice (C locale) the English names are used.
  **Port:** hard-code the English set (do NOT use `CultureInfo.CurrentCulture`/`DateTimeFormatInfo.CurrentInfo`!):
  `""` (index 0 of month_abbr/month_name – unreachable because words are never empty),
  `Jan Feb Mar Apr May Jun Jul Aug Sep Oct Nov Dec`,
  `January February March April May June July August September October November December`,
  `Mon Tue Wed Thu Fri Sat Sun`, `Monday Tuesday Wednesday Thursday Friday Saturday Sunday`.
  (`Sept` is NOT in the set.)
- `title()` uppercases the first cased char after every non-cased char and lowercases the rest. For a word consisting
  only of letters this equals "first upper, rest lower", so `cal(w)` ⇔ `w` is all letters and equals one of the names
  ignoring case (`StringComparer.OrdinalIgnoreCase`). Words containing `'` or digits never match.
  Consequence: ordinary English words `May`, `March`, `Sun`, `Wed`, `Sat`, `Mar`, `Jan`, `Dec`, `Oct`, `Nov`,
  `Fri`, `Mon` are Calendar tokens (the parser turns them back into text when they are not part of a date).

#### `lex_number`
Entered with: (a) `pos` just before a numeric char (branch 5, `start` = digit), (b) `pos` at a `.` preceded by space
(`start` = `.`), (c) `pos` at `'` (`start` = `'`), (d) `pos` at `#` or after letters following `#` (`start` = `#`),
(e) `pos` at a currency char or after spaces following it (`start` = currency char).
```
if not scan_number(): return errorf("bad number syntax: " + input[start:pos])
if input[start] == "#": emit(IssueNumber)
elif not input[pos].isnumeric(): emit(Text)            # "80th", "1st", "7z", "1." (from "1.."), "2nd", "1,"
else:
    endNumber = pos
    accept_run(is_space)
    if category(input[start]) == "Sc":                   # number started with currency: "$5", "$ 5", "€10"
        pos = endNumber; emit(Text)
    elif category(get()) == "Sc":                        # number followed by currency ("5$", "5 $")
        endCurrency = pos
        accept_run(is_space)
        if peek().isnumeric():                           # "5 $ 6": the '$' belongs to the following number
            pos = endNumber; emit(Number)                # Number "5"
        else:
            pos = endCurrency; emit(Text)                # Text "5$" / "5 $" (includes the spaces + currency)
    else:
        pos = endNumber; emit(Number)
return lex_filename
```
- "bad number syntax" is effectively unreachable (every entry path guarantees at least one numeric/`.`/`,` char).
  Port it anyway.
- Number token values may contain `,` and multiple `.`: `"1,000"`, `"0.0.1"`, `"1.5"`, `"'1940"`, `".5"`.
  A trailing comma is kept (`"1,"` → last char `,` is not numeric → **Text** `"1,"`).
- Trailing single `.` is excluded (`"12."` → Number `12`, Dot `.`), important for `"Title 12.cbz"`.
- After `pos = endNumber`, the spaces that were scanned are NOT part of the token (they become a Space token).
- `category(get())` may read the EOF sentinel (category Cc) – fine.

#### `lex_issue_number` (only entered from branch 6, `start` at `#`)
```
original_start = pos            # pos is at '#'
accept_run(str.isalpha)         # letters after '#'
if peek().isnumeric(): return lex_number         # "#12", "#A12" → IssueNumber incl. '#'
else: pos = original_start; emit(Symbol)         # Symbol "#"; the letters are re-lexed as Text
return lex_filename
```
- Without the option, `#` followed by `-`, `+`, `.` still enters here but emits Symbol `#` (`#-1` → Symbol `#`,
  Operator `-`, Number `1`; `#.5` → Symbol `#`, Dot `.`, Number `5`). Negative / fractional issue numbers after `#`
  are therefore *not* IssueNumber tokens; the parser deals with them.
- `accept_run(str.isalpha)` runs regardless of the option; without the option `#` must be followed by a numeric/`-+.`
  to get here, so it consumes nothing. (Edge: `#½`… irrelevant.)
- `#1st` → IssueNumber `#1st` (letter suffix from `scan_number`).

#### `lex_currency` (entered from branch 15 with `pos` at an `Sc` char)
```
orig = pos
accept_run(is_space)
if peek().isnumeric(): return lex_number          # "$5", "$ 5" (start stays at '$')
else: pos = orig
emit(Symbol)                                      # just the currency char, no run
return lex_filename
```

### 1.10 Worked example

`Nickel Comics #08 [Fawcett][Aug23'1940][paper+1fiche][ibc upgraded]-c2c -RH+ML.cbz` →
`Text Nickel, Space, Text Comics, Space, IssueNumber #08, Space, LeftSBrace, Publisher Fawcett, RightSBrace, LeftSBrace,
Calendar Aug, Number 23, Number '1940, RightSBrace, LeftSBrace, Text paper, Symbol +, Text 1fiche, RightSBrace,
LeftSBrace, Text ibc, Space, Text upgraded, RightSBrace, Operator -, C2C c2c, Space, Operator -, Text RH, Symbol +,
Text ML, Dot, ArchiveType cbz, EOF ""`.

(`1fiche`: `lex_number` scans `1` + letters `fiche` → last char not numeric → Text.)
All 128 vectors: `testdata/filename-lexer-tokens.json`.


---

## 2. Original parser (`FileNameParser` class, "ORIGINAL", the **default** parser)

Selected by `utils.parse_filename(parser=Parser.ORIGINAL)` (default of the `--filename-parser` setting). Regex based,
position preserving: all "blanking" operations replace text with the same number of spaces so that indexes found in
the cleaned string are valid in the original string.

### 2.1 Module constants

```python
placeholders_no_dashes    = [re.compile(r"[-_]"), re.compile(r"  +")]
placeholders_allow_dashes = [re.compile(r"[_]"),  re.compile(r"  +")]
FileNameParser.volume_regex = r"v(?:|ol|olume)\.?\s?"
```

### 2.2 State

`series = volume = year = issue_count = remainder = issue = ""` (all `str`). A new instance must be used per file
(the GUI does `FileNameParser()` each time; `self.volume` set by `get_issue_number` would otherwise leak).

### 2.3 Helpers

- `repl(m) -> " " * len(m.group())` – replacement callback that blanks a match with spaces (length preserving).
- `fix_spaces(string, remove_dashes=True)`: applies the two placeholder regexes in order with `repl`.
  Net effect: `-` and `_` (or only `_` when `remove_dashes=False`) become a space each; the `"  +"` pass replaces a
  run of >=2 spaces with the same number of spaces, i.e. it is a **no-op** (port as a plain char replace; do NOT
  collapse spaces – positions must be preserved). Also used by `taggerwindow.py` to show a cleaned file name
  (`fix_spaces(name_without_ext, False)` → only `_` replaced).

### 2.4 `get_issue_number(filename) -> (issue, start, end)`

```
found = False; issue = ""; start = 0; end = 0
if "--" in filename:
    filename = re.sub(r"--.*", repl, filename)              # blank from first "--" to end
elif "__" in filename and not re.search(r"\[__\d+__]", filename):
    filename = re.sub(r"__.*", repl, filename)              # blank from first "__" to end
filename = filename.replace("+", " ")
filename = re.sub(r"\(.*?\)", repl, filename)               # blank (...) (non-greedy, no nesting)
filename = re.sub(r"\[.*?]", repl, filename)                # blank [...]
filename = fix_spaces(filename)                             # '-' and '_' -> ' '
filename = re.sub(r"of \d+", repl, filename)                # blank "of NN" (case-sensitive, anywhere, also "Proof 1")
m = re.search(volume_regex + r"(\d+)", filename, re.IGNORECASE)   # r"v(?:|ol|olume)\.?\s?(\d+)"
if m: self.volume = m.group(1)                              # NOTE: matches inside words too ("Dev 2" -> volume 2)
word_list = [(m.group(0), m.start(), m.end()) for m in re.finditer(r"\S+", filename)]
if len(word_list) > 1:
    word_list = word_list[1:]                               # first word is never the issue
else:
    # exactly ONE word (ZERO words → IndexError crash, see Known bugs FN-03)
    if any(ch.isnumeric() for ch in word_list[0][0]):
        issue = word_list[0][0].removeprefix("#")
    return issue, word_list[0][1], word_list[0][2]
# 1) last word (scanning right→left) matching r"#-?((\d*\.\d+|\d+)(\w*))" (re.match = anchored at start only)
for w in reversed(word_list):
    if re.match(r"#-?((\d*\.\d+|\d+)(\w*))", w[0]): found = True; break
# 2) only the LAST word, without '#'
if not found:
    w = word_list[-1]
    if re.match(r"-?((\d*\.\d+|\d+)(\w*))", w[0]): found = True
# 3) any word starting with '#' followed by >=1 non-space
if not found:
    for w in reversed(word_list):
        if re.match(r"#\S+", w[0]): found = True; break
if found:
    issue, start, end = w; if issue[0] == "#": issue = issue[1:]
return issue, start, end
```
Notes:
- `re.match` is anchored only at the start: `"12b"`, `"1.5x"`, `"#12-"`… the whole *word* is taken as issue
  (later normalised by `IssueString`). In .NET use `Regex.Match(word, "^(?:...)")` or `\G`-anchored patterns.
- The `-?` in the patterns is dead code because `fix_spaces` already turned every `-` into a space – negative issue
  numbers are not supported by this parser (`#-1` → issue `1`).
- One-word result returns `start = word start` even when no issue was found.
- Rule 3 can pick words like `#.` → issue `"."` → `IssueString(".")` raises `ValueError` (see Known bugs FN-04).

### 2.5 `get_series_name(filename, issue_start) -> (series, volume)`

```
if issue_start != 0: filename = filename[:issue_start]
else:                filename = filename.lstrip("#")
if "--" in filename:   filename = re.sub(r"--.*", repl, filename)
elif "__" in filename: filename = re.sub(r"__.*", repl, filename)
filename = filename.replace("+", " ")
series = fix_spaces(filename, remove_dashes=False)          # only '_' -> ' '
volume = ""
split = series.split(); last_word = split[-1] if split else ""      # BEFORE removing (...)
series = re.sub(r"\(.*?\)", "", series)                    # drop parenthetical phrases (NOT length preserving)
m = re.search(r"(.+)" + volume_regex + r"(\d+)", series, re.IGNORECASE)   # greedy (.+) → LAST vN
if m: series = m.group(1); volume = m.group(2)
if self.volume: volume = self.volume                       # value found by get_issue_number wins
if volume == "":
    m = re.search(r"(\()(\d{4})(-(\d{4}|)|)(\))", last_word)   # "(YEAR)", "(YEAR-)", "(YEAR-YEAR2)"
    if m: volume = m.group(2)
series = series.strip()
if issue_start == 0:                                       # no issue number: drop trailing one-shot hint
    one_shot_words = ["tpb", "os", "one-shot", "ogn", "gn"]
    split = series.split()
    if split and split[-1].casefold() in one_shot_words:
        series, _, _ = series.rpartition(" ")              # "TPB" alone → series ""
if volume:
    series = re.sub(r"\s+v(|ol|olume)$", "", series)       # case-SENSITIVE (does not strip "Vol")
return series.strip().strip("-_.").strip(), volume.strip()
```
`str.rpartition(" ")`: splits at the last single space; if there is none, returns `("", "", s)` → series becomes `""`.

### 2.6 `get_year(filename, issue_end) -> str`
```
filename = filename[issue_end:]
m = re.search(r"(\(\d{4}\))|(--\d{4}--)", filename)
return re.sub(r"\D", "", m.group()) if m else ""
```

### 2.7 `get_issue_count(filename, issue_end) -> str`
```
tmp = fix_spaces(filename[issue_end:])                     # '-'/'_' -> ' '
m = re.search(r"\s\(?of\s(\d+)[ )]", tmp, re.IGNORECASE)
count = m.group(1) if m else ""
return count.lstrip("0")                                   # "of 00" → ""
```
(Requires a char after the number: `"1 of 5"` at the very end of the name (extension already removed) is **not**
found; `"1 (of 5)"` and `"1 of 5 (2010)"` are.)

### 2.8 `get_remainder(filename, year, count, volume, issue_end) -> str`
```
if "--" in filename:   remainder = "--".join(filename.split("--", 1)[1:])   # text after first "--"
elif "__" in filename: remainder = "__".join(filename.split("__", 1)[1:])
elif issue_end != 0:   remainder = filename[issue_end:]
else: remainder = ""
remainder = fix_spaces(remainder, remove_dashes=False)
if volume != "":
    remainder = re.sub(r"(?i)(.+)(v(?:|ol|olume)\.?\s?)" + volume, "", remainder, count=1)
    # NOTE: removes EVERYTHING from the start of the remainder up to and including the LAST "v<volume>"
if year != "":  remainder = remainder.replace(year, "", 1)          # first occurrence anywhere (also inside numbers)
if count != "": remainder = remainder.replace("of " + count, "", 1)
remainder = remainder.replace("()", "")
remainder = remainder.replace("  ", " ")                           # single non-recursive pass
return remainder.strip()
```
`volume` is interpolated into the regex unescaped; it is always digits here (from `(\d+)` or `\d{4}`), so it is safe,
but the port should `Regex.Escape` it anyway.

### 2.9 `parse_filename(filename)` (public entry; sets the attributes)
```
filename = os.path.basename(filename)
filename = os.path.splitext(filename)[0]
filename = urllib.parse.unquote(filename)
if filename.count("_28") > 1 and filename.count("_29") > 1:      # broken double-encoding "(" ")"
    filename = filename.replace("_28", "(").replace("_29", ")")
self.issue, issue_start, issue_end = get_issue_number(filename)
self.series, self.volume = get_series_name(filename, issue_start)
if self.issue == "": self.issue = self.volume
if issue_end == 0: issue_end = len(self.series)                   # NOTE series length, not a filename index
self.year = get_year(filename, issue_end)
self.issue_count = get_issue_count(filename, issue_end)
self.remainder = get_remainder(filename, self.year, self.issue_count, self.volume, issue_end)
if self.volume != "": self.volume = IssueString(self.volume).as_string()
if self.issue  != "": self.issue  = IssueString(self.issue).as_string()
```

`IssueString` is specified in `02-utils-issuestring-publishers.md`. Relevant behaviour: splits an alphabetic prefix,
a numeric part (optional sign, digits, at most one `.`) and a suffix; `as_string()` prints the number without leading
zeros (`"001"` → `"1"`, `"1.50"` → `"1.5"`, `"0.0.1"` → num `0.0` + suffix `".1"` → `"0.1"`), keeps prefix/suffix
(`"12b"` → `"12b"`, `"X01"` → `"X1"`); it raises for `"."`, `"-"`, `"+"` alone (see Known bugs FN-04, SRC-17).

### 2.10 Porting notes for the original parser
- `os.path.splitext`: the extension is the part from the **last** `.` provided that not all characters before it
  are dots: `splitext(".cbz") == (".cbz", "")`, `splitext("a.b.cbz") == ("a.b", ".cbz")`,
  `splitext("Series v1.5") == ("Series v1", ".5")` (!). .NET `Path.GetFileNameWithoutExtension(".cbz")` returns `""`
  → implement a `PySplitExt` helper.
- `urllib.parse.unquote(s)` (UTF-8, errors="replace"): decodes `%XX` sequences, leaves malformed `%` sequences
  untouched, does **not** turn `+` into a space; invalid UTF-8 byte sequences become U+FFFD.
  `Uri.UnescapeDataString` is close (leaves invalid sequences untouched; leaves invalid UTF-8 escapes undecoded instead
  of U+FFFD). Do NOT use `WebUtility.UrlDecode`/`HttpUtility.UrlDecode` (they convert `+` to space).
- `str.count("_28")` counts non-overlapping occurrences.
- Python regex vs .NET: `\d` – both match any Unicode Nd digit by default (do not use `RegexOptions.ECMAScript`).
  `\w` – Python: Unicode alphanumerics incl. `isnumeric` chars (`²`, `½`) + `_`; .NET: `[\p{L}\p{Mn}\p{Nd}\p{Pc}]`.
  `\s` – Python includes `\x1c-\x1f`, .NET does not. `.` excludes only `\n` in both. `str.split()` without args
  splits on runs of Unicode whitespace and drops empties (`Split((char[])null, RemoveEmptyEntries)`). `str.strip()`
  → `Trim()`, `strip("-_.")` → `Trim('-', '_', '.')`, `lstrip("0")` → `TrimStart('0')`, `lstrip("#")` →
  `TrimStart('#')` (removes ALL leading `#`).
- `re.IGNORECASE` → `RegexOptions.IgnoreCase | RegexOptions.CultureInvariant`.
- `str.removeprefix("#")` removes exactly one leading `#`.
- Python `str.replace(a, b, 1)` replaces only the first occurrence – .NET `Replace` replaces all → write a
  `ReplaceFirst` helper.

### 2.11 Output mapping (in `utils.parse_filename`)
`FilenameInfo(alternate="", annual=False, archive="", c2c=False, fcbd=False, issue=fnp.issue,
issue_count=fnp.issue_count, publisher="", remainder=fnp.remainder, series=fnp.series, title="", volume=fnp.volume,
volume_count="", year=fnp.year, format="")` – the original parser never sets archive/title/publisher/flags.


---

## 3. Complicated parser (`Parser`, `Parse()`, "COMPLICATED")

Token-based state machine (same Go-template style as the lexer). Input: `lexer.items`. Output: `p.filename_info`
(`FilenameInfo`) plus `p.error` (the lexer Error item, if any).

### 3.1 `FilenameInfo` (TypedDict) – all keys always present

| key | type | default | meaning |
|-----|------|---------|---------|
| `alternate` | str | `""` | alternate issue number |
| `annual` | bool | False | "annual" keyword seen |
| `archive` | str | `""` | casefolded archive extension token (`cbz`, `cbr`, …) |
| `c2c` | bool | False | "c2c" seen |
| `fcbd` | bool | False | Free Comic Book Day |
| `issue` | str | `""` | issue number (normalised with `IssueString.as_string()` unless it came from alternate/volume) |
| `issue_count` | str | `""` | "of N" count |
| `publisher` | str | `""` | publisher token value (original case) |
| `remainder` | str | `""` | unparsed rest (becomes `scan_info`) |
| `series` | str | `""` | series name |
| `title` | str | `""` | story title |
| `volume` | str | `""` | volume (leading `#` and `0` stripped) |
| `volume_count` | str | `""` | "vol N of M" count |
| `year` | str | `""` | year |
| `format` | str | `""` | protofolius format text |

**Port:** a mutable class `FilenameInfo` with string properties defaulting to `""` and bools to `false`, plus value
equality for tests. Never `null` strings.

### 3.2 Constants

```python
protofolius_issue_number_scheme = {
    "B": "biography/best of",
    "C": "compact edition",
    "E": "entertainment/puzzle edition",
    "F": "familiy book edition",            # sic – typo kept (output value!)
    "J": "jubileum (anniversary) edition",
    "P": "pocket edition",
    "N": "newly brought out/restyled edition",
    "O": "old editions (or oblong format)",
    "S": "special edition",
    "X": "X-rated edition",
}
eof = Item(ItemType.EOF, -1, "")      # module-level singleton returned by Parser.get/peek past the end
t2d  = text2digits.Text2Digits(add_ordinal_ending=False)
t2do = text2digits.Text2Digits(add_ordinal_ending=True)
```
**Port:** create the EOF item per parser instance (do not share a mutable singleton between concurrent requests).
Whether to fix the `familiy` typo: it is user-visible output (written to the `format` metadata field); the test
vectors do not cover it. Recommendation: fix to `family book edition` and document it.

### 3.3 Item identity semantics (CRITICAL porting pitfall)

`Item` defines no `__eq__`, so every `x in list`, `list.remove(x)`, `list.index`, and the
`[ind for ind, x in enumerate(p.input) if x == i]` lookup use **object identity**. Items are also **mutated in place**
(`item.val` is changed in 3 places, `item.no_space` in one) and the same Item object appears simultaneously in
`p.input`, `p.series[*]`, `used_items`, `irrelevant`, `year_candidates`, … – the mutations must be visible everywhere
(e.g. get_remainder prints the mutated `val`).
**Port:** `Item` must be a mutable **class** with reference equality (do NOT use a `record`/`struct`; do not override
`Equals`). `List<Item>.Remove/Contains/IndexOf` then work by reference. Lists are also aliased: in the "book" rule the
list `current` is appended to `p.series` and *then* popped (`current.pop()`), which mutates the list already stored in
`p.series` – replicate with the same `List<Item>` instance.

### 3.4 `Parser.__init__(lexer_result, first_is_alt=False, remove_c2c=False, remove_fcbd=False, remove_publisher=False, protofolius_issue_number_scheme=False)`

Fields:
```
state = None; pos = -1
firstItem = True        # True until the first token has been processed
skip = False            # stop adding text to series/title (set by Skip token, c2c, or >=3 brackets)
alt = False             # next parse_issue_number writes 'alternate' instead of 'issue'
filename_info = FilenameInfo(defaults)
issue_number_at = None  # see note below
issue_number_marked = False   # an IssueNumber ('#NN') token exists anywhere in the input
issue_number_passed = False   # the IssueNumber token has been consumed by parse()
in_something = 0        # bracket nesting depth (any kind)
in_brace = 0; in_s_brace = 0; in_paren = 0
bracket_count = {"": 0, LeftParen: 0, LeftBrace: 0, LeftSBrace: 0}   # "" = total opened brackets
year_candidates = []    # list of (likely_year: bool, likely_issue_number: bool, item: Item)
series = []             # list of list[Item] – "parts" separated by splits
series_parts = []; title_parts = []
used_items = []; irrelevant = []; operator_rejected = []; publisher_removed = []
first_is_alt, remove_c2c, remove_fcbd, remove_publisher, protofolius_issue_number_scheme = args
remove_from_remainder = ([C2C] if remove_c2c else []) + ([FCBD] if remove_fcbd else [])
input = lexer_result          # SAME list object as lexer.items (mutated below!)
error = None
for i, item in list(enumerate(input)):          # iterate over a snapshot
    if item.typ == IssueNumber: issue_number_at = i; issue_number_marked = True    # i = TOKEN INDEX (last one wins)
    if item.typ == Error: error = item; input.remove(error)                         # removes from lexer.items too
```
Note: `issue_number_at` holds a **token index** after `__init__` but a **character position** (`item.pos`) after
`parse_issue_number`/`resolve_issue` set it. It is compared against `i.pos` in `parse_info_specifier` and tested for
`is None` elsewhere. Replicate exactly (two semantics) for vector fidelity; see Known bugs FN-02.

Since the lexer stops at the first Error, the Error is always the last item and there is **no EOF token** in that
case; the parser then relies on `get()` returning the EOF sentinel.

### 3.5 Parser primitives

```
get():  if pos >= len(input)-1: pos += 1; return eof
        pos += 1; return input[pos]
peek(length=1):      if pos + length >= len(input): return eof;  return input[pos + length]
peek_back(length=1): if pos - length < 0: return eof;           return input[pos - length]
backup(): pos -= 1
run(): state = parse; while state: state = state(self)
```
`p.input[p.pos]` is used to fetch the "current" item in `parse_issue_number`, `parse_info_specifier` and the Calendar
branch – `pos` is always a valid index there. (Python negative indexes would silently wrap – guard in C#.)

`functools.partial(parse_series, i=X)` = a state that calls `parse_series(p, X)`; in C# use a lambda
`p => ParseSeries(p, X)`.

### 3.6 `parse(p)` – main state

```
item = p.get()
if item.typ == EOF: return parse_finish

if item.typ == Number:                                                    # ---------- NUMBER
    likely_year = False; likely_issue_number = True
    if p.firstItem and p.first_is_alt:
        p.alt = True; p.firstItem = False; return parse_issue_number     # leading number = alternate
    if len(item.val.lstrip("0")) < 4:                                    # not 4+ significant chars
        if Operator not in (p.peek().typ, p.peek_back().typ):           # e.g. IG-88 / 88-IG are not issues
            if item.val[0] != "'":
                if p.issue_number_at is None:                            # no '#NN' anywhere & no issue yet
                    if p.series:                                         # series already started
                        return parse_issue_number
        else:
            p.operator_rejected.append(item)
    if p.in_something > 0:                                               # inside brackets → probably a year
        if item.val[0] == "'" and len(item.val) == 5 and item.val[1:].isnumeric():
            item.val = item.val[1:]                                      # MUTATION: "'1940" -> "1940"
        likely_year = len(item.val.lstrip("0")) == 4
        likely_issue_number = not likely_year
    if p.peek().typ == Text:                                             # "2048px", "1fiche"-like
        likely_year = False
        likely_issue_number = p.in_something == 0
    if len(item.val.lstrip("0")) == 4 or item.val[0] == "'":            # full year '2001' or short "'89"
        series = " ".join(x.val for x in (p.series[-1] if p.series else []))
        if p.series and series.casefold().endswith("free comic book day"):
            likely_issue_number = False
        if p.peek().typ in [Symbol, Operator, Dot]:                      # full date YYYY-MM-DD / YYYY.MM.DD
            op = [p.get()]
            if p.peek().typ == Number:
                month = p.get()
                if p.peek().typ in [Symbol, Operator, Dot]:
                    op.append(p.get())
                    if p.peek().typ == Number:
                        likely_issue_number = False
                        day = p.get()
                        p.used_items.extend(op)
                        p.used_items.extend([month, day, item])
                    else: p.backup(); p.backup(); p.backup()
                else: p.backup(); p.backup()
            else: p.backup()
        likely_issue_number = likely_issue_number and item.val[0] != "'"
        p.year_candidates.append((likely_year, likely_issue_number, item))
        if p.in_something == 0:
            if not p.series: p.series.append([])
            p.series[-1].append(item)                                    # may be part of the title ("Spider-Man 2099")
            return parse_series(i=None)                                  # force a split after year candidates
    else:
        if p.in_something == 0:
            return parse_series(i=item)                                  # e.g. IG-88 – keep in series/title
    # (inside brackets and not year-like: fall through to the common tail; number stays in remainder)

elif item.typ == IssueNumber:                                             # ---------- '#NN'
    if p.firstItem: p.firstItem = False
    p.issue_number_passed = True
    return parse_issue_number

elif item.typ == FCBD:  p.filename_info["fcbd"] = True                    # NOT used → stays in remainder
elif item.typ == C2C:   p.filename_info["c2c"] = True; p.skip = True      # NOT used → stays in remainder

elif item.typ == ArchiveType:
    p.filename_info["archive"] = item.val.casefold()                      # last one wins
    if p.peek_back().typ == Dot: p.used_items.append(p.peek_back())
    p.used_items.append(item)

elif item.typ == Publisher:
    p.filename_info["publisher"] = item.val
    p.used_items.append(item)
    if p.firstItem:
        p.firstItem = False
        if p.in_something == 0: return parse_series(i=item)              # leading publisher is NOT removable
    p.publisher_removed.append(item)
    if p.in_something == 0: return parse_series(i=item)

elif item.typ == ComicType:                                               # only "annual" is ever lexed as ComicType
    series_append = True
    if p.peek().typ == Space: p.get()
    if p.peek().typ == Number or (p.peek().typ == Text and t2d.convert(p.peek().val).isnumeric()):
        number = p.get()
        if item.val.casefold() in ["tpb"]:                                # DEAD CODE ("tpb" is not a keyword)
            p.filename_info["volume"] = t2do.convert(number.val)
            p.filename_info["issue"]  = t2do.convert(number.val)
            p.used_items.append(item); series_append = False
        elif item.val.casefold() in ["annual"]:
            p.filename_info["annual"] = True
            num = t2d.convert(number.val)
            if num.isnumeric() and len(num) == 4:
                p.year_candidates.append((True, False, number))          # "Annual 2018" → year candidate
            else:
                p.backup()                                                # give the number back
    elif item.val.casefold() in ["annual"]:
        p.filename_info["annual"] = True
    if series_append:
        p.used_items.append(item)
        if p.firstItem: p.firstItem = False
        return parse_series(i=item)                                       # "Annual" is part of the series name

elif item.typ in [Text, Honorific]:
    if p.firstItem: p.firstItem = False
    if p.in_something == 0 and not p.skip:
        p.backup(); return parse_series(i=None)
    # else: ignored → remainder

elif item.typ == InfoSpecifier:
    if p.firstItem: p.firstItem = False
    return parse_info_specifier

elif item.typ == Operator:
    if p.in_something == 0: p.irrelevant.append(item)

elif item.typ == Calendar:
    if p.in_something > 0:                                                # "(January 2002)", "(Aug 23 1940)"
        p.irrelevant.append(item)
        if p.peek().typ == Space: p.get()
        if p.peek().typ == Number:
            item = p.get()
            if len(item.val) < 3: p.irrelevant.append(item)              # day
            else: p.backup(); return parse                                # year – reparse as Number
    elif p.peek().typ in [Symbol, Operator]:                              # "Sep-Oct"
        p.get()
        if p.peek().typ == Calendar:
            p.irrelevant.extend([item, p.input[p.pos], p.get()])         # left-to-right evaluation order!
        else:
            p.backup()
            if p.firstItem: p.firstItem = False
            return parse_series(i=item)
    else:                                                                 # text that happens to be a month/day
        p.get()                                                           # !!! consumes the NEXT token blindly
        if p.firstItem: p.firstItem = False
        return parse_series(i=item)

elif item.typ == Skip: p.skip = True

elif item.typ == LeftParen:  p.in_paren += 1;   p.in_something += 1; bracket_count[""] += 1; bracket_count[LeftParen] += 1
elif item.typ == LeftBrace:  p.in_brace += 1;   p.in_something += 1; bracket_count[""] += 1; bracket_count[LeftBrace] += 1
elif item.typ == LeftSBrace: p.in_s_brace += 1; p.in_something += 1; bracket_count[""] += 1; bracket_count[LeftSBrace] += 1
elif item.typ == RightParen:  p.in_paren -= 1;   p.in_something -= 1
elif item.typ == RightBrace:  p.in_brace -= 1;   p.in_something -= 1
elif item.typ == RightSBrace: p.in_s_brace -= 1; p.in_something -= 1
# Space, Dot, Symbol, EOF-less end etc.: nothing

# ---- common tail (reached by every branch that did not return) ----
if p.firstItem: p.firstItem = False
if p.in_paren < 0:   p.in_something += p.in_paren * -1       # NOTE: re-applied on EVERY later token while negative
if p.in_brace < 0:   p.in_something += p.in_brace * -1
if p.in_s_brace < 0: p.in_something += p.in_s_brace * -1
if p.bracket_count[""] >= 3: p.skip = True                  # 3 or more bracket groups opened → stop series parsing
return parse
```

Notes:
- `item.val[0]` – Number values are never empty, safe.
- `len(item.val.lstrip("0"))`: `"0001"` → 1, `"0"` → 0, `"2020"` → 4, `"1,000"` → 5, `"'89"` → 3, `"1.5"` → 3.
- The negative-depth "brace management" is effectively unreachable because the lexer stops with an Error right after an
  unmatched closing bracket. It *is* reachable when the Calendar branch's blind `p.get()` swallows an opening bracket
  (`"Batman May(2020)"`) – then `in_something` grows by one on every following token. Port as is (or fix, see bugs).

### 3.7 `parse_issue_number(p)`

```
item = p.input[p.pos]
if p.filename_info["issue"]:                       # we already have an issue
    if p.filename_info["alternate"]:
        p.filename_info["alternate"] += "," + item.val
    p.filename_info["alternate"] = item.val        # BUG: overwrites the concatenation just made
    # item NOT added to used_items → also appears in remainder; '#' NOT stripped from alternate
else:
    if p.alt: p.filename_info["alternate"] = item.val
    else:     p.filename_info["issue"] = item.val; p.issue_number_at = item.pos     # char position!
    p.used_items.append(item)
    if p.peek().typ == Dot:                         # "#1.5" lexed as one number; this handles "1.MU", "5.1"…
        p.used_items.append(p.get())
        if p.peek().typ in [Text, Number]:
            item = p.get()
            if p.alt: p.filename_info["alternate"] += "." + item.val
            else:     p.filename_info["issue"]     += "." + item.val
            p.used_items.append(item)
        else:
            p.backup(); p.used_items.pop()          # dot not used
p.alt = False
return parse
```
(IssueNumber values keep their `#` here; it is stripped in `resolve_issue` via `lstrip("#")`.)

### 3.8 `parse_series(p, i)` – collects one series/title "part"

```
current = []; prev_space = False
issue_marked_or_passed = (p.issue_number_marked and p.issue_number_passed) \
                         or (p.issue_number_at is not None and not p.issue_number_marked)
if i is not None:                                   # Python `if i:` – an Item is always truthy
    if not issue_marked_or_passed:
        if p.series: current = p.series.pop()      # continue the previous part
    current.append(i)
else:                                               # a split: drop leading separators
    while p.peek().typ in [Space, Operator, Symbol]:
        p.irrelevant.append(p.get())

while not p.skip:
    item = p.get()
    if item.typ == Space: prev_space = True; continue
    if item.typ in [Text, Symbol, Publisher, Honorific]:
        current.append(item)
        if p.peek().typ == Dot:
            dot = p.get()
            if item.typ == Honorific or (p.peek().typ == Space and item.typ in (Text, Publisher)):
                current.append(dot)                 # "Mr." / "Avengers. " style – keep the dot
            else:
                p.backup()
        if item.typ == Publisher: p.filename_info["publisher"] = item.val
    elif item.typ == InfoSpecifier:
        if item.val.casefold() == "of":
            current.append(item)                    # 'of' is a normal word here
        else:                                       # v / vol / volume / covers: end the part
            while len(current) > 0 and current[-1].typ not in [Text, Symbol]:
                p.irrelevant.append(current.pop())  # 'X-Men-V1-067' → drop trailing '-'
            p.backup(); break
    elif item.typ == Operator:
        peek = p.peek()
        if not prev_space and peek.typ in [Space]:  # "Series: Title" – operator glued left, space right
            current.append(item); break             # → end part; split_series uses it as series/title separator
        else:
            if prev_space and peek.typ in [Space]:
                item.val = " " + item.val + " "     # MUTATION: "batman - superman" keeps spaces
            current.append(item)
    elif item.typ == Skip:
        p.backup(); break
    elif item.typ == Number:
        if current and current[-1].val.casefold() == "book":        # "Bloodshot Book 03"
            p.filename_info["volume"] = t2do.convert(item.val)
            p.series.append(current)                                # alias!
            current = [current.pop(), item]                         # pops "book" from the list just appended
            break
        count = get_number(p, p.pos + 1)
        if count is not None:                       # "1 of 2" / "1 (of 2)"
            p.backup(); break
        if p.peek().typ == Space:
            p.get()
            if p.peek().typ in [Number, IssueNumber]:               # two numbers: first belongs to the series
                current.append(item); break
            if issue_marked_or_passed: current.append(item)         # already have an issue: part of the name
            else: p.backup(); p.backup(); break                     # maybe the issue
        else:
            if issue_marked_or_passed: current.append(item)
            else: p.backup(); break
    else:
        if item.typ == Dot:
            if p.peek_back().typ == Honorific:
                current.append(item)
            elif p.peek().typ == Number or (p.peek_back().typ == Text and len(p.peek_back().val) == 1):
                current.append(item); item.no_space = True          # "F.1", "K.O."
            elif p.peek().typ in (Text,):
                p.used_items.append(item)                           # "avengers.hulk" – dot dropped (as space)
            # else: the dot is silently skipped (stays in remainder)
        else:
            p.backup(); break                                       # any other token ends the part
    prev_space = False
if current and current[-1].typ == Dot and p.peek().typ in (ArchiveType,):
    current.pop()                                                   # don't keep the extension dot
p.series.append(current)                                            # may append an EMPTY list
return parse
```
Note `p.peek_back()` inside the Dot branch refers to the item before the dot (pos is at the dot).
Because of `p.backup()` + `break`, the token that ended a part is re-dispatched by `parse`.

### 3.9 `parse_info_specifier(p)`

```
item = p.input[p.pos]; index = p.pos
if p.peek().typ == Space: p.get()
if p.peek().typ == Number or (p.peek().typ == Text and t2d.convert(p.peek().val).isnumeric()):
    number = p.get()
    if item.val.casefold() in ["volume", "vol", "vol.", "v"]:
        p.filename_info["volume"] = t2do.convert(number.val)
        p.used_items.append(item); p.used_items.append(number)
    elif item.val.casefold() == "of":
        i = get_number_rev(p, index)                 # the number before 'of'
        if i is not None:
            if p.in_something > 0:
                if p.issue_number_at is None:
                    p.filename_info["issue_count"] = str(int(t2do.convert(number.val)))
                    p.used_items += [item, number]
                elif p.issue_number_at == i.pos:     # count belongs to the issue
                    p.filename_info["issue_count"] = str(int(t2do.convert(number.val)))
                    p.used_items += [item, number]
                elif p.issue_number_at != i.pos:     # "vol 2 (of 4)"-like: volume + volume_count
                    p.filename_info["volume"] = i.val
                    p.filename_info["volume_count"] = str(int(t2do.convert(number.val)))
                    for part in p.series:
                        if i in part: part.remove(i); break
                    p.used_items += [i, item, number]
            else:
                # "The Wrath of Foobar-Man, Part 1 of 2": rewind to the '1' and parse it as series/title text
                p.pos = index_of_identity(p.input, i)
        if not p.in_something:
            return parse_series(i=i)                 # i may be None → split
    # "v."/"volume."/"covers" + number: the number is consumed but ignored (stays in remainder)
return parse
```
- `int(...)` raises `ValueError` for anything that is not a plain integer string (`"1,000"`, `".5"`, `"½"`, `"'89"`,
  `"1.5"`) – crash, see Known bugs FN-06. Port: `int.TryParse(..., NumberStyles.None, CultureInfo.InvariantCulture)`; on
  failure leave the field empty and do not mark the items used.
- `str(int("05"))` → `"5"` (leading zeros removed).
- The rewind + `parse_series(i=i)` path **loops forever when `p.skip` is True** (see Known bugs FN-05, CRITICAL).

### 3.10 `get_number_rev(p, index)` / `get_number(p, index)`

```
get_number_rev(p, index):   # number BEFORE position `index`
    for i in reversed(p.input[:index]):
        if i.typ in [LeftParen, LeftBrace, LeftSBrace, Space]: continue
        if i.typ in [Number, IssueNumber]: return i
        break
    return None

get_number(p, index):       # "of N" AFTER position `index`
    of_found = False
    for i in p.input[index:]:
        if i.typ in [LeftParen, LeftBrace, LeftSBrace, Space]: continue
        if i.val == "of": of_found = True; continue          # case-SENSITIVE: "Of"/"OF" do not count
        if i.typ in [Number, IssueNumber]:
            if of_found: return i
        break
    return None
```

### 3.11 `parse_finish(p)`

```
for part in p.series: p.used_items.extend(part)
p.series_parts, p.title_parts = split_series(p.series)
resolve_year(p)
resolve_issue(p)
if p.remove_publisher:
    for item in p.publisher_removed:
        if item in p.series_parts: p.series_parts.remove(item)
        if item in p.title_parts:  p.title_parts.remove(item)
p.filename_info["series"] = p.filename_info.get("issue", "")    # default: series = issue (!)
if p.series_parts: p.filename_info["series"] = join_title(p.series_parts)
if "free comic book" in p.filename_info["series"].casefold(): p.filename_info["fcbd"] = True
p.filename_info["title"] = join_title(p.title_parts)
p.irrelevant.extend([x for x in p.input if x.typ in p.remove_from_remainder])
p.filename_info["remainder"] = get_remainder(p)
return None
```

### 3.12 `split_series(items) -> (series, title)`

```
series_parts = []; title_parts = []; current = series_parts
if len(items) > 1:
    for i, s in enumerate(items):
        if i == len(items) - 1: current = title_parts         # last part is always title
        if s:                                                 # skip empty parts
            current.append(s)
            if s[-1].typ == Operator: s[-1].val += " "         # MUTATION (": " / " -  ")
            else: current = title_parts                       # no operator → everything after is title
elif items:
    series_parts.extend(items)
series = flatten(series_parts); title = flatten(title_parts)
if series and series[-1].typ == Operator: series.pop()
return series, title
```
Once switched to `title_parts` it never switches back.

### 3.13 `resolve_year(p)`

```
if p.year_candidates:
    p.year_candidates.sort(key=itemgetter(0))      # STABLE sort, False (not likely year) first
    if not p.filename_info["issue"]:
        year = p.year_candidates.pop(0)
        if year[1]:                                # likely issue number → use as issue
            p.filename_info["issue"] = year[2].val
            p.used_items.append(year[2])
            remove year[2] from series_parts and title_parts (identity, first occurrence)
            if not p.year_candidates: return
        else:
            p.year_candidates.insert(0, year)
    selected_year = p.year_candidates.pop()        # LAST candidate wins: "(2007) 2099 (2008)" → 2008
    p.filename_info["year"] = selected_year[2].val
    p.used_items.append(selected_year[2])
    if not p.filename_info["volume"] and p.year_candidates and p.year_candidates[-1][0]:
        year = p.year_candidates[-1]
        if year[2] not in p.series_parts and year[2] not in p.title_parts:
            vol = p.year_candidates.pop()[2]       # "(2008) Title (2009)": earlier year = volume
            p.filename_info["volume"] = vol.val
            p.used_items.append(vol)
            remove vol from series_parts/title_parts
    remove selected_year[2] from series_parts / title_parts
```
**Port:** `List<T>.Sort` is NOT stable → use `OrderBy(c => c.LikelyYear).ToList()` (stable) – the order of equal keys
determines which year/issue/volume is chosen.

### 3.14 `resolve_issue(p)`

```
if not issue and p.series_parts and p.series_parts[-1].typ == Number:
    issue_num = p.series_parts.pop()
    if issue_num in [x[2] for x in p.year_candidates]:            # e.g. "Spider-Man 2099" – keep in series
        p.series_parts.append(issue_num)
    elif issue_num in p.operator_rejected and p.series_parts and p.series_parts[-1].typ == Operator:
        p.series_parts.append(issue_num)                           # "IG-88"
    else:
        issue = issue_num.val; p.used_items.append(issue_num); p.issue_number_at = issue_num.pos
if issue:  issue = IssueString(issue.lstrip("#")).as_string()      # "#008" → "8", "1.MU" → "1.MU", "0.0.1" → "0.1"
if volume: volume = volume.lstrip("#").lstrip("0")                 # "03" → "3", "0" → "" (!)
if not issue:
    if alternate: issue = alternate; alternate = ""                # NOT normalised (first_is_alt: "001" stays "001")
    if volume:    issue = volume                                   # volume wins over alternate
if issue and protofolius and len(issue) > 1 and issue[0].isalpha() \
        and issue[0].upper() in protofolius_issue_number_scheme and issue[1].isnumeric():
    format = protofolius_issue_number_scheme[issue[0].upper()]
```
(`year_candidates` here contains only the *remaining* candidates – the selected year and the volume were popped.)

### 3.15 `get_remainder(p) -> str`

```
remainder = ""
inp = [x for x in p.input if x not in p.irrelevant and x not in p.used_items]     # identity
for i, item in enumerate(inp):
    if item.typ in [Space, Skip]:
        if i > 0 and inp[i-1].typ not in [Space, LeftBrace, LeftParen, LeftSBrace] \
           and i + 1 < len(inp) and inp[i+1].typ not in [RightBrace, RightParen, RightSBrace]:
            remainder += " "                    # Skip ("--"/"__") also becomes a single space
    elif item.typ in [RightBrace, RightParen, RightSBrace] and i > 0 \
         and inp[i-1].typ in [LeftBrace, LeftParen, LeftSBrace]:
        remainder = remainder.rstrip("[{(")     # drop the just-added empty opener (strips ALL trailing openers)
        continue
    else:
        remainder += item.val                  # (mutated vals are used; EOF adds "")
remainder = re.sub(r"[\[{(]+[]})]+", "", remainder)      # remove empty bracket pairs
return remainder.strip().rstrip("[{(")
```
.NET regex: write the class as `[\]})]` (escape `]`): `[\[{(]+[\]})]+`. Mismatched pairs like `(]` are also removed.

### 3.16 `join_title(lst) -> str`

```
title = ""
for i, item in enumerate(lst):
    if i + 1 == len(lst) and item.val == ",": continue       # drop trailing comma
    title += item.val
    if item.typ == Operator: continue                         # operator vals carry their own spaces
    if i == len(lst) - 1: continue                            # no trailing space
    if item.typ in (Honorific, Text) and lst[i+1].typ == Dot: continue
    if item.no_space: continue
    if lst[i+1].typ in [Operator, Symbol]:
        if lst[i+1].val != "&": continue                      # no space before symbols except '&'
    title += " "
return title
```
Consequences: `"Drystan & Esyllt"` keeps spaces around `&`; `"Bonjour l'angoisse!"` (Symbol `!` glued);
a Symbol is followed by a space unless the next token is an operator/symbol (`"$1 $2 3"`); the result is not stripped
(an operator value `" - "` at the end of a title would leave a trailing space).

### 3.17 Public entry `Parse(lexer_result, first_is_alt=False, remove_c2c=False, remove_fcbd=False, remove_publisher=False, protofolius_issue_number_scheme=False) -> Parser`
Constructs the `Parser`, calls `run()`, returns it. Callers read `p.filename_info` and `p.error`.

### 3.18 `text2digits` usage and replacement

Third-party package `text2digits` (`Text2Digits(similarity_threshold=1.0, convert_ordinals=True, add_ordinal_ending=…)`).
Used only on single lexer tokens (Number values or single Text words – they never contain spaces or `-`):
- `t2d.convert(word).isnumeric()` – "is this word a number word?" (`"three"` → `"3"` → True; `"third"` → `"3"`
  → True (ordinals converted by default); `"Batman"` → unchanged → False).
- `t2do.convert(val)` – value for volume (`"three"` → `"3"`, `"third"` → `"3rd"`, digits unchanged).
- `str(int(t2do.convert(val)))` – counts.
- The library is not installed in the reference environment; the extracted vectors never contain number words, so the
  exact library behaviour is not pinned by tests. **Port:** implement a small `NumberWords` helper for single words
  (case-insensitive): cardinals `zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen
  fifteen sixteen seventeen eighteen nineteen twenty thirty forty fifty sixty seventy eighty ninety hundred thousand
  million billion trillion` → digits; ordinals `first second third fourth fifth sixth seventh eighth ninth tenth
  eleventh twelfth thirteenth … nineteenth twentieth thirtieth … ninetieth hundredth thousandth millionth` → digits
  (+ `st`/`nd`/`rd`/`th` when `addOrdinalEnding`); any other input returned unchanged (digit strings, `"1,000"`,
  `"'89"`, `"80th"`). `IsNumeric` must be Python `str.isnumeric()` semantics (non-empty and every char numeric).
  No NuGet package needed.

---

## 4. Test vectors and vector compatibility while fixing bugs

Files (128 entries each, generated from upstream `testing/filenames.py` with the reference Python build):

| file | content | how the port must use it |
|------|---------|--------------------------|
| `testdata/filename-lexer-tokens.json` | `filename`, `allow_issue_start_with_letter`, `tokens[] {type, pos, val}` | exact token list equality (type, code-point `pos`, `val`) |
| `testdata/filename-complicated-parser.json` | `filename`, `options` (the 6 `Parse()`/`Lex()` flags), `expected` (all 15 `FilenameInfo` keys), `xfail`, `python_actual` (only on xfail rows) | rows with `xfail == null`: all 15 keys equal `expected`; the 3 xfail rows: all keys equal `python_actual` (fidelity) |
| `testdata/filename-original-parser.json` | `compared_keys` (series, issue, issue_count, volume, year), `expected`, `xfail` (48 rows `"original_parser"`), `python_actual`, `python_actual_remainder` | non-xfail rows: compared keys equal `expected`; xfail rows: compared keys equal `python_actual` and remainder equals `python_actual_remainder` |

`dynamic_current_year` is `false` in every row (no date-dependent vectors). Every vector file name is NFC and contains
no character of category M*, C* or Z* other than `' '`/`'\t'` (verified), so no vector reaches lexer branch 16.

Rules for fixing bugs without breaking fidelity:

1. **The vector suite is the regression gate.** Every fix in "Known bugs & fixes" must keep all three files green.
   A fix that would change a vector result is not applied silently: it is either opt-in behind a documented
   compatibility switch (vector unchanged) or dropped.
2. **Vectors that change with the recommended fixes: none.** Reasoning per fix:
   - FN-01 (lexer stops / no EOF): the only Error vectors are `batman #3 title (DC.cbz` and `batman 3 title (DC.cbz`
     (last token `Error "unclosed left paren"`, no EOF). The port keeps that bracket-error path byte-identical; the
     recovery fix only affects branch-16 characters, which no vector contains. Do NOT append an EOF after the Error
     token (would change those two lexer vectors); the parser treats end-of-list as EOF anyway.
   - FN-03 / FN-04 / FN-06 (crashes): crashing inputs are not in the vectors (all vector counts are plain integers:
     `2`, `07`, `06`).
   - FN-05 (infinite loop): the only vectors using the `of` rewind path outside brackets are
     `Foobar-Man Annual [#]121 - The Wrath of Foobar-Man, Part 1 of 2.cbz` with `p.skip == False`; the fix changes
     behaviour only when `p.skip` is True.
   - FN-07 (`alternate` overwrite): only `52 Monster_Island_v1_[#]2__repaired__c2c.cbz` have an alternate (one each);
     the concatenation path is never taken.
   - FN-08 (Calendar blind `get`): every text-like Calendar token outside brackets in the vectors (`Karl May`,
     `january jones`) is followed by a Space, so "consume only a Space" gives identical results.
   - FN-09/FN-10: all Symbol tokens in the vectors are single characters (`!`, `&`, `+`, `,`); negative depth is
     unreachable in the vectors.
   - FN-02: only the representation changes (two fields), not the comparisons.
3. **xfail rows stay reproductions of upstream behaviour.** The 3 complicated-parser xfails (`Michel Vaillant 19 5 …`,
   `Michel Vaillant 42 300 …` – "hash removed"; `batman B01 title (DC).cbz` – Protofolius without `#`) and the 48
   original-parser xfails document heuristic weaknesses, not crashes. The port reproduces `python_actual`; an
   improvement is a separate, explicitly versioned change that moves a row from `python_actual` to `expected`.
4. **New regression vectors** go to a separate file `testdata/filename-port-regressions.json` (never edit the
   extracted files): one row per FN bug with the fixed behaviour, plus a fuzz test (random Unicode names incl. `½`,
   NBSP, NFD accents, emoji ZWJ sequences, lone brackets, `--`/`c2c` + `N of M`) with a 1 s timeout per call and the
   invariant "returns a `FilenameInfo`, never throws, never loops" (GH #639 row in `10-known-github-issues.md`).

---

## Known bugs & fixes

Line numbers: `L:` = `reference/comictagger/comicapi/filenamelexer.py`, `P:` = `.../comicapi/filenameparser.py`.
The FN-xx IDs are what "see Known bugs" refers to in the sections above. Cross-cutting: GH #639 (parser must be total)
and SRC-17 (`IssueString` crashes) in `10-known-github-issues.md`; KI-REQ-03 (per-file error isolation) and
KI-REQ-12 (no shared mutable state) apply to the whole component.

| ID | location (file:line) | defect | failing scenario | fix for the port | severity |
|----|---------------------|--------|------------------|------------------|----------|
| FN-01 | L:183-186 (`errorf`), L:274-276 (branch 16) | Any unrecognised character ends lexing with an `Error` item; everything after it is lost and **no EOF token** is emitted. Unrecognised = Zs other than space/tab (NBSP, U+2002-200A, U+3000), Zl/Zp, Cc, Cf (ZWSP, ZWJ, soft hyphen, BOM, LRM), combining marks M*, Co, Cn. | NFD name from macOS/SMB `Amélie 01.cbz` → `Text "Ame"`, `Error`; parser yields series `Ame`, no issue, no archive. `Batman 1.cbz` → series `Batman` only. | (a) Normalise the basename to NFC before lexing (identity for all vectors). (b) Branch 16 recovers instead of aborting: Zs/Zl/Zp/Cc → treated as space (part of a `Space` run); Cf → skipped (consumed, no token); M* → appended to the current word (`lex_text` accepts M* after a letter/number); anything else → single-char `Symbol`. (c) Keep the bracket Error paths (`unclosed left paren`, `unexpected right …`) byte-identical and without trailing EOF (vectors). Log the Error at Debug. | High |
| FN-02 | P:391/429 (index), P:761, P:1009 (char pos); used P:491, P:787, P:1172-1186 | `issue_number_at` holds a token **index** after `__init__` but a character **position** after `parse_issue_number`/`resolve_issue`; `parse_info_specifier` compares it with `i.pos`. | Comparison of an index with a char position before `#NN` was consumed; a numeric coincidence could pick the wrong branch (issue_count vs. volume_count). Confidence: medium that a realistic name hits it; no vector does. | Two fields `IssueNumberTokenIndex` / `IssueNumberCharPos` + a computed `IssueNumberAt` returning what Python would hold, used only at the listed places. Do not change the comparison semantics (vector risk). | Low |
| FN-03 | P:132-138 (`word_list[0]` in `get_issue_number`) | Zero words after blanking → `IndexError` in the **default** parser. | `(2010).cbz`, `[Scan].cbz`, `--.cbz`, `__Batman.cbz`, `+.cbz` → crash. | Empty `word_list` → return `("", 0, 0)`. Wrap the public parse so no exception escapes (KI-REQ-03). | High |
| FN-04 | P:155-163 (rule 3 `#\S+`) → P:310-312 (`IssueString(...)`) | Rule 3 accepts words like `#.` → issue `"."`; `IssueString(".")` raises `ValueError` (spec 02, SRC-17 for `-`/`+`). | `Batman #. (2010).cbz` → crash. | Total `IssueString` port (SRC-17); additionally require a letter or digit in a rule-3 word (`^#\S*[\p{L}\p{N}]`) – no vector has a rule-3 hit without one. | Medium |
| FN-05 | P:1199-1207 (`parse_info_specifier` rewind + `return parse_series(i=i)`) with P:805 (`while not p.skip`) | **Infinite loop with unbounded memory growth.** With `p.skip == True` (after `--`/`__`, a `c2c` token, or ≥3 opened bracket groups) and `N of M` outside brackets, `pos` is rewound to `N`; `parse_series` consumes nothing (but appends a part to `p.series`), `parse` re-reads Space + `of` → rewind … forever. Same class as GH #639. | `Batman #3 -- Part 1 of 2.cbz`, `X-Men 5 c2c 1 of 2.cbz`, `A (x) (y) (z) 1 of 2.cbz` → hang until out of memory; in Blazor Server this takes down the process for all users. | (1) In the rewind branch: `if (p.Skip) return Parse;` (no rewind; `N`, `of`, `M` stay in the remainder). (2) Global step guard in `Run()`: abort after `16 * (tokenCount + 1)` state transitions with `FilenameParseException`; caller logs and returns an empty `FilenameInfo` (KI-REQ-03). (3) Fuzz test with timeout. | Critical |
| FN-06 | P:1174, P:1180, P:1188 (`str(int(t2do.convert(number.val)))`) | `int()` raises `ValueError` for Number values that are not plain integers. | `Batman #1 (1 of 1.5).cbz` (volume branch, `int("1.5")`), `(1 of 1,000)`, `(1 of '89)`, `(1 of .5)` → crash. | `int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n)` (map Unicode Nd digits to ASCII first, as Python `int()` accepts them); on failure leave the fields unchanged and do not mark `item`/`number`/`i` as used (they stay in the remainder). | High |
| FN-07 | P:753-755 (`parse_issue_number`) | `alternate += "," + val` is immediately overwritten by `alternate = val`; the item is not added to `used_items` and keeps its `#`. | `Batman #1 #2 #3.cbz` → alternate `#3`; `#2 #3` also in the remainder. | Default: reproduce (no vector, upstream behaviour). Optional switch: `alternate = alternate == "" ? v : alternate + "," + v`, `v = val.TrimStart('#')`, mark item used. Document the choice. | Low |
| FN-08 | P:693-697 (Calendar `else` branch, blind `p.get()`) | Consumes the next token unconditionally; if it is not a Space it is silently dropped. A swallowed opening bracket is not counted, so the matching closer drives `in_paren` negative (→ FN-09). | `Batman May(2020) 3.cbz` → `(` lost, `in_something` drifts upward, `3` is treated as "inside brackets" and `2020` becomes the issue (traced by hand, confidence medium). `Karl May#1.cbz` → `#1` swallowed → no issue (likely). | `if (p.Peek().Typ == ItemType.Space) p.Get();` (vector neutral). | Medium |
| FN-09 | P:733-739 (negative depth handling) | While a depth counter is negative, its absolute value is added to `in_something` again on **every** subsequent token (cumulative). Only reachable via FN-08/FN-10. | see FN-08. | Clamp once: `if (p.InParen < 0) { p.InSomething += -p.InParen; p.InParen = 0; }`, same for brace/sbrace. | Low |
| FN-10 | L:215-219 (branch 4 `'` + symbol run), L:270-273 (branch 15 `accept_run(is_symbol)`) | Symbol runs swallow bracket characters (Ps/Pe are P*), so an opening bracket is not counted and its closer raises `unexpected right paren` → FN-01 truncation. | `Wow!(2020).cbz` → `Symbol "!("`, Number, `RightParen`, `Error`; archive type and everything after are lost. `Batman '(2020).cbz` likewise. | Stop both runs before `( ) [ ] { }` (`is_symbol(c) && "()[]{}".IndexOf(c) < 0`); vector neutral. | Medium |
| FN-11 | L:191-200 | Unclosed `{` reports `"unclosed left paren"` (copy-paste); unclosed `[` is not checked at all (inconsistent). | `Batman [3.cbz` → no Error, but the parser keeps `in_something == 1`, so `3` is never the issue. | Keep messages and behaviour (messages are only logged; adding the `[` check would change parser results). Document. | Low |
| FN-12 | P:1015 (`volume.lstrip("#").lstrip("0")`) | Volume `"0"`/`"00"` becomes `""` and is lost (also as issue fallback). | `Batman v0 1.cbz` → volume empty. | Reproduce by default; optional fix: empty result from a digit string → `"0"`. | Low |
| FN-13 | P:1249 (`get_number`: `i.val == "of"`) vs P:1168 (`casefold() == "of"`) | Case-sensitive `of` in `get_number`, case-insensitive in `parse_info_specifier`. | `Title Part 1 Of 2.cbz` and `… 1 of 2.cbz` are parsed differently (unintended, confidence high). | Reproduce (vectors use lower case only); optional `OrdinalIgnoreCase` behind the switch. | Low |
| FN-14 | P:337 (`"familiy book edition"`) | Typo in a user-visible value written to `Format`. | Protofolius option, `Batman #F01.cbz` → `familiy book edition`. | Output `family book edition` (not covered by vectors; documented deviation). | Low |
| FN-15 | P:351 (`eof` module singleton); L:56-79 (`key` module dict mutated at startup, section 1.4) | Shared mutable module state (EOF item, keyword table extended with publishers at runtime). | Concurrent parses in a multi-user server; tests leaking keyword mutations into each other. | Per-parser EOF item; immutable injected `LexerKeywords` (1.4, KI-REQ-12). | Medium (architecture) |
| FN-16 | P:301-302 (`issue_end = len(self.series)`) | Without an issue, the length of the cleaned series is used as an index into the raw name for year/count/remainder; the series was stripped/modified, so the index can land mid-word. | `__Batman (2010).cbz`-style names: wrong remainder/year start (confidence medium, heuristic code). | Reproduce (pinned by original-parser `python_actual_remainder`). | Low |
| FN-17 | P:117-122 (`of \d+` blank, volume regex), P:269 (`replace(year, "", 1)`) | `of \d+` is case-sensitive and matches inside words; the volume regex matches inside words (`Dev 2` → volume 2); year removal hits the first occurrence anywhere. | `Proof 1.cbz` → issue lost (`of 1` blanked); `Batman 2010 Special (2010).cbz` → wrong `2010` removed from remainder. | Reproduce (heuristics pinned by the 48 xfail rows); document. | Low |
| FN-18 | P:278-312 (`FileNameParser` instance fields) | `self.volume` set in `get_issue_number` survives between calls when an instance is reused. | One instance for several files leaks the previous file's volume. | Stateless static function returning a result record; fresh state per call. | Low |

