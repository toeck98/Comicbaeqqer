# 06 – Identification (auto-identify, image hashing, quick-tag, tag pipeline)

Area key: `identify`
Reference sources (relative to `reference/comictagger`):

| Python file | Purpose | .NET target (suggested) |
|---|---|---|
| `comictaggerlib/imagehasher.py` | ahash / dhash / phash of cover images, Hamming distance | `ComicTagger.Core.Identification.ImageHasher` (+ `PillowCompat` resampler) |
| `comictaggerlib/issueidentifier.py` | classic auto-identification (search series → fetch issues → compare cover hashes) | `ComicTagger.Core.Identification.IssueIdentifier` |
| `comictaggerlib/quick_tag.py` | hash-server ("ImageHash server") based identification | `ComicTagger.Core.Identification.QuickTag` |
| `comictaggerlib/tag.py` | glue: run quick-tag and/or identifier for one archive, return `(MatchStatus, results)` | `ComicTagger.Core.Identification.Tagger` |
| `comictaggerlib/md.py` | `prepare_metadata` (merge online result into local tags, notes text) | `ComicTagger.Core.Identification.MetadataPreparer` |
| `comictaggerlib/resulttypes.py` (support) | `Score`, `IssueResult`, `MatchStatus`, `Status`, `Result` | records/enums in `ComicTagger.Core.Identification` |

Test data extracted for xUnit: `docs/spec/testdata/identify-*.json` (see §8).

> Status of this document: complete (sections 1-9). QT-10 and QT-11 are not used.

---

## 1. ImageHasher (`comictaggerlib/imagehasher.py`)

### 1.1 Purpose
Compute 64-bit perceptual fingerprints of images (comic covers) and the Hamming distance between two fingerprints.
Three algorithms:

| Name | Method | Kind string (used by talkers / hash server) | Used by |
|---|---|---|---|
| average hash | `average_hash()` | `"ahash"` | IssueIdentifier (default), quick_tag |
| difference hash | `difference_hash()` | `"dhash"` | quick_tag only |
| perceptual hash | `perception_hash()` | `"phash"` | IssueIdentifier (when talker supplies phash), quick_tag |

All hashes are **unsigned 64-bit integers** (Python `int`, unbounded, but always `< 2**64` for the default 8×8 size). In .NET use `ulong`. When serialised as decimal strings (e.g. JSON from the hash server, `Score.remote_hash`) they can exceed `long.MaxValue` → parse as `ulong` (e.g. `"11278294082955047009"`). If the hash server returns them as JSON numbers, deserialize to `ulong` (System.Text.Json handles `ulong` numbers > 2^63 correctly; do **not** go through `double`).

### 1.2 Constructor
```
ImageHasher(path: str|None = None, image: PIL.Image|None = None, data: bytes = b"", width: int = 8, height: int = 8)
```
1. Store `width`, `height` (only ever called with defaults 8×8 in the code base).
2. If `path is None and not data and not image` → `raise OSError` (bare). Note Python truthiness: `not image` on a PIL image is `False` for any image object (PIL images do not define `__bool__`/`__len__`), so passing an image is sufficient.
3. If `image is not None` → use it as-is (no copy, no load) and return.
4. Else try `Image.open(path)` or `Image.open(BytesIO(data))`. On **any** exception: log "Image data seems corrupted!" and substitute a **1×1 black mode-"L" image** (`Image.new("L", (1,1))`, pixel value 0).
   - Consequence: undecodable data never throws from the constructor; every hash of the bogus image is **0** (ahash: all 64 pixels equal 0, none `> avg`; dhash: no `<`; phash: constant image → all DCT coefficients except DC are 0 → median 0 → only DC (>0? no: DC = 0 for black) → 0). See bug ID-B1 (hash 0 is a valid-looking hash that matches other failures with distance 0).
   - `Image.open` is lazy: it only parses the header. Decoding errors of a truncated file surface later inside `resize`/`convert`, which are wrapped in `try` in each hash method (→ return `0`).

.NET: `ImageHasher` should take either a decoded pixel buffer or bytes. Recommended: return `ulong?` / a result type and treat decode failure as "no hash" instead of 0 (see bugs). For fidelity mode (tests) provide the original behaviour.

### 1.3 `average_hash()` – ahash (bit-exact spec)
```
image = self.image.resize((W, H), Image.Resampling.LANCZOS).convert("L")   # W=H=8
pixels = image.get_flattened_data()          # row-major tuple of ints 0..255, length W*H
avg = statistics.mean(pixels)                # exact rational mean
h = 0
for i, p in enumerate(pixels):
    if p > avg:
        h |= 1 << (len(pixels) - 1 - i)      # first pixel = most significant bit
return h
```
Exception in resize/convert → log, return `0`.

Important ordering: **resize first (in the source colour mode, e.g. RGB), then convert to grayscale.**

Exact comparison in .NET (avoid floating point): with `sum = Σp`, `n = W*H`: bit set ⇔ `p * n > sum`.

Bit layout: pixel (x, y) → index `i = y*W + x`; bit position `63 - i`. Pixel (0,0) is bit 63 (MSB), pixel (7,7) is bit 0.

### 1.4 `difference_hash()` – dhash
```
image = self.image.resize((W + 1, H), LANCZOS).convert("L")     # 9 wide × 8 high
pixels = flattened row-major, row stride W+1
h = 0; z = W*H - 1
for y in 0..H-1:
    for x in 0..W-1:
        idx = x + (W+1)*y
        if pixels[idx] < pixels[idx+1]:  h |= 1 << z      # strictly brighter to the right → 1
        z -= 1
```
Exception → `0`. Again resize first, then grayscale. Bit 63 = comparison of (0,0) vs (1,0).

### 1.5 `perception_hash()` – phash
Pure-Python port of `imagehash.phash` (hash_size 8, highfreq_factor 4):
1. `image = self.image.convert("L").resize((32, 32), LANCZOS)` — **grayscale first, then resize** (opposite order of ahash/dhash!). Exception → `0`.
2. `pixels` = 32 rows of 32 values (row-major split of the flattened data; `convert_to_2d_array` hard-codes 32).
3. Row DCT then column DCT (unnormalised DCT-II):
   `dct1(x)[k] = Σ_{n=0}^{N-1} x[n] * cos(π * k * (2n+1) / (2N))`, N = 32, accumulated in `double` starting at `0.0`, n ascending.
   The argument is evaluated as `((Math.PI * k) * (2*n+1)) / (2*N)` (left-to-right, `2*N` is an integer). Reproduce this exact expression order in C# to keep the same rounding.
   `generate_dct2(block, axis=0)` = DCT of every row; `axis=1` = DCT of every column of the result. Final `dct = DCTcols(DCTrows(pixels))`.
4. `dctlowfreq` = `dct[r][c]` for r in 0..7, c in 0..7, row-major (64 values, **includes the DC term** `dct[0][0]`).
5. `med = statistics.median(dctlowfreq)` → sort ascending, 64 values → `(s[31] + s[32]) / 2` (double).
6. `h |= 1 << (63 - i)` for every `dctlowfreq[i] > med` (strict).

No scaling factor matters (scipy's `dct` would be 2× this; comparison against the median is scale-invariant).
Floating-point note: `Math.Cos` in .NET and CPython's `math.cos` both use the platform libm; results can differ by 1 ulp between platforms, which can only flip a bit when a coefficient equals the median to ~1e-12. Accept.

### 1.6 `hamming_distance(h1, h2)` (static)
- Each argument: `int` → used directly; `str` → `int(s, 16)` (hex! even if it looks decimal).
  Python `int(s, 16)` accepts optional surrounding whitespace, optional sign, optional `0x`/`0X` prefix and `_` digit separators. Port: trim, strip optional `0x`, parse as hex `ulong` (`ulong.Parse(s, NumberStyles.AllowHexSpecifier)`), reject signs/underscores (no caller passes them).
- Returns `popcount(n1 XOR n2)` (`BitOperations.PopCount(ulong)`).
- Edge: Python ints are unbounded; a negative hash (only `-1` from the dead `image_hasher == 2` branch) XOR a positive gives a negative number whose `bit_count()` counts bits of the absolute value. Not reachable in practice; .NET `ulong` cannot represent it — ignore.

Test vectors: `testdata/identify-hamming.json`.

### 1.7 How Pillow resizes & converts (needed for bit-exact .NET hashes)

The hashes stored by the community hash server and compared by IssueIdentifier were produced with Pillow. To be bit-exact the .NET port must (a) decode to the *same pixel values* and (b) resample/convert with Pillow's exact integer arithmetic. ImageSharp's `Resize(KnownResamplers.Lanczos3)` uses a different kernel window/normalisation and float arithmetic → results differ by ±1–2 grey levels, which flips several hash bits near the threshold. **Do not use ImageSharp's resize for hashing.** Implement the algorithm below on raw byte buffers (≈150 lines of C#).

#### 1.7.1 `Image.resize(size, LANCZOS)` Python-level dispatch (Pillow ≥ 9)
1. If `self.size == size` (and default box) → returns a copy, **no resampling at all** (an 8×8 source is hashed unmodified).
2. If mode is `"1"` (bilevel) or `"P"` (palette: GIF, 1/2/4/8-bit indexed PNG, palette BMP/TIFF) → **resample is forced to NEAREST** (Lanczos is ignored!). Consequence: ahash/dhash of palette images use nearest-neighbour sampling of palette indices, then palette→L conversion; phash converts to L *first*, so it gets real Lanczos.
3. If mode is `"LA"` or `"RGBA"` → convert to premultiplied `"La"`/`"RGBa"`, resize, convert back to `"LA"`/`"RGBA"`.
4. Otherwise C `ImagingResample` (8-bit modes `L`, `RGB`, `CMYK`, `YCbCr`, `LA`/`RGBA` premultiplied …), or 32-bit path for `I`/`F` (double arithmetic, `ROUND_UP` for `I`), or 16-bit path for `I;16*`.

#### 1.7.2 Lanczos kernel & coefficient precomputation (`Resample.c`)
```
sinc(x)    = x == 0 ? 1 : sin(πx)/(πx)
lanczos(x) = (-3 <= x && x < 3) ? sinc(x) * sinc(x/3) : 0          // support = 3.0

precompute_coeffs(inSize, in0 = 0, in1 = inSize, outSize):
    scale = filterscale = (double)(in1 - in0) / outSize
    if filterscale < 1.0: filterscale = 1.0
    support = 3.0 * filterscale
    ksize   = (int)ceil(support) * 2 + 1
    for xx in 0..outSize-1:
        center = in0 + (xx + 0.5) * scale
        ss     = 1.0 / filterscale
        xmin   = (int)(center - support + 0.5); if xmin < 0: xmin = 0          // C truncation
        xmax   = (int)(center + support + 0.5); if xmax > inSize: xmax = inSize
        xmax  -= xmin                                                            // = tap count
        ww = 0
        for x in 0..xmax-1:
            w = lanczos((x + xmin - center + 0.5) * ss); k[x] = w; ww += w
        for x in 0..xmax-1: if ww != 0: k[x] /= ww
        bounds[xx] = (xmin, xmax)
```
(`in0/in1` are `float` in C; with the default box they are exact integers.)

#### 1.7.3 Fixed-point normalisation (8 bits per channel)
```
PRECISION_BITS = 32 - 8 - 2 = 22
kInt[x] = k[x] < 0 ? (int)(-0.5 + k[x] * (1 << 22))
                   : (int)( 0.5 + k[x] * (1 << 22))      // C (int) = truncation toward zero
```

#### 1.7.4 Two passes, **horizontal first**, 8-bit rounding+clamping between passes
```
horizontal (for every needed source row y, every output column xx, every channel c):
    ss = 1 << 21                                   // rounding term 2^(PRECISION_BITS-1)
    for x in 0..xmax-1: ss += src[y][xmin + x][c] * kInt[xx][x]   // int32 arithmetic
    tmp[y][xx][c] = clip8(ss)
vertical (for every output row yy, every column xx, channel c):
    ss = 1 << 21
    for y in 0..ymax-1: ss += tmp[ymin + y][xx][c] * kIntV[yy][y]
    out[yy][xx][c] = clip8(ss)
clip8(ss) = clamp(ss >> 22, 0, 255)                // arithmetic shift (floor) then clamp
```
- The horizontal pass is skipped when the width is unchanged; the vertical pass is skipped when the height is unchanged (for 9×8 dhash with an 8-pixel-high source, only horizontal runs, etc.).
- Pillow only computes the horizontal pass for rows `bounds_vert[0] .. bounds_vert[last].xmin+xmax-1`; numerically identical to computing all rows.
- Channels are processed independently with identical coefficients. RGB images are stored as 4 bytes/pixel internally; the padding byte is irrelevant.

#### 1.7.5 Grayscale conversion `convert("L")`
| Source mode | Formula (Pillow ≥ 9, `Convert.c`) |
|---|---|
| `RGB`, `RGBA`, `RGBX` | `L = (R*19595 + G*38470 + B*7471 + 0x8000) >> 16` (ITU-R 601-2 luma, rounded; alpha ignored) |
| `L` | unchanged |
| `LA` | L channel (alpha dropped) |
| `P` | the palette entry's RGB through the same `L24` formula (transparency dropped) |
| `1` | 0 → 0, 1 → 255 |
| `CMYK` | Pillow goes CMYK→RGB (`R = clip8(nk - MULDIV255(C, nk))`, `nk = 255-K`, `MULDIV255(a,b) = (t=a*b+128, ((t>>8)+t)>>8)`) then RGB→L. Adobe-inverted CMYK JPEGs are un-inverted by the decoder. |
| `I;16`, `I` | clipped to 0..255 (`v<=0→0, v>=255→255`), i.e. 16-bit grayscale PNGs become mostly white — rare, accept |
| `YCbCr` | (JPEG decoder outputs RGB, not reachable) |

Since `19595+38470+7471 = 65536`, a grey pixel `R=G=B=v` converts to exactly `v`. Therefore decoding an `L` (grayscale) JPEG/PNG into RGB with `R=G=B` and running the RGB pipeline gives **identical** results to Pillow's native `L` pipeline (per-channel resample is identical). This lets the .NET port always work on `Rgb24`/`Rgba32` buffers except for the special cases below.

#### 1.7.6 Premultiplied alpha path (`RGBA`, `LA` sources – PNG/WebP with alpha)
1. RGBA→RGBa: each colour channel `c' = MULDIV255(c, a)` (rounded `c*a/255`).
2. Resize all 4 channels (alpha included) with §1.7.2–1.7.4.
3. RGBa→RGBA: if `a == 0 || a == 255` keep `c'`; else `c = clip8((255 * c') / a)` (integer division, truncating).
4. Then RGBA→L (alpha ignored).
This applies to ahash/dhash only (they resize before converting). phash converts RGBA→L first (alpha ignored, transparent pixels use their stored colour) and resizes the L image.

#### 1.7.7 Nearest path (`P`, `1` sources) – ahash/dhash only
Pillow uses `ImagingScaleAffine` with `a = [srcW/dstW, 0, 0, 0, srcH/dstH, 0]`:
```
xo = a0 * 0.5 ; for x in 0..dstW-1: xin[x] = (xo < 0 ? -1 : (int)xo); xo += a0     // incremental float accumulation
yo = a4 * 0.5 ; for y in 0..dstH-1: yin[y] = (int)yo; yo += a4
out[y][x] = src[yin[y]][xin[x]]                (palette index), then palette → L via L24
```
Use the same incremental `double` accumulation to reproduce edge rounding.

#### 1.7.8 Decoding (the main residual source of differences)
- Pillow decodes JPEG with **libjpeg-turbo**, default settings: `JDCT_ISLOW` integer IDCT, fancy (triangle) chroma upsampling, libjpeg's own YCbCr→RGB tables, **no** EXIF auto-rotation, **no** ICC colour management, no DCT scaling (`draft()` is never called).
- ImageSharp's JPEG decoder is a different implementation (float IDCT/colour conversion); pixel values may differ by ±1–2 → typically 0–3 hash bits different (well inside thresholds, but not bit-exact). The fixture `identify-fixture-hashes.json` documents the Pillow values.
- For bit-exact parity use a libjpeg-turbo based decoder: **SkiaSharp** (`SKBitmap.Decode`/`SKCodec`, which wraps libjpeg-turbo with ISLOW + fancy upsampling) decoding into `Rgba8888` *unpremultiplied*, **without** colour-space conversion (`SKColorSpace` null / `info.ColorSpace = null`). Alternatively `NetVips`/libvips (also libjpeg-turbo) – heavier. Recommended design: `IImageDecoder` abstraction, SkiaSharp implementation by default, ImageSharp fallback for formats Skia lacks (TIFF; WebP/AVIF are fine in Skia). JXL/AVIF/HEIF (pillow plugins) are optional.
- PNG/GIF/BMP decoding is lossless → any decoder gives identical pixels (watch out for gamma/ICC: Pillow ignores `gAMA`/`iCCP`; ImageSharp also does not apply them by default; Skia may if a colour space is requested – don't request one).
- Multi-frame GIF/WebP/TIFF: Pillow uses frame 0. Do the same.
- 16-bit PNG RGB(A): Pillow opens `RGB;16` PNGs as 8-bit `RGB` (takes the high byte… it uses `rawmode "RGB;16B"` → 8-bit by taking the MSB). ImageSharp's `Rgb24` conversion rounds (`v16 * 255 / 65535`). Accept the deviation or reproduce by `v16 >> 8`.

#### 1.7.9 Acceptable deviations
State in the .NET docs: hashes are bit-exact with Pillow for PNG/GIF/BMP inputs and (with SkiaSharp) for baseline/progressive JPEG; with the ImageSharp decoder JPEG hashes may differ by a few bits. The IssueIdentifier thresholds (8/12/16) and quick-tag max distance (default 8) tolerate ≤3 bits.

### 1.8 .NET implementation sketch
```csharp
public sealed record HashKinds(ulong AHash, ulong DHash, ulong PHash);
public interface IPillowImage { int Width {get;} int Height {get;} PixelMode Mode {get;} /* L, RGB, RGBA, LA, P, One, CMYK */ }
public static class PillowResample { public static byte[] ResizeLanczos(byte[] src, int w, int h, int channels, int dstW, int dstH); }
public static class PillowConvert   { public static byte[] ToL(...); }
public static class ImageHasher {
    public static ulong AverageHash(PillowImage img, int w = 8, int h = 8);
    public static ulong DifferenceHash(PillowImage img, int w = 8, int h = 8);
    public static ulong PerceptionHash(PillowImage img);
    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
    public static int HammingDistanceHex(string a, string b);
}
```
Unit tests: `identify-ahash-pixels.json`, `identify-dhash-pixels.json`, `identify-phash-pixels.json` give already-resized grayscale pixel arrays (8×8, 9×8, 32×32 – no resampling happens because the size already matches) with the expected hash → tests the bit layout and DCT/median logic independent of the resampler. `identify-fixture-hashes.json` gives the end-to-end Pillow values for the fixture cover.

---

## 2. Result & support types (`comictaggerlib/resulttypes.py`, `comicapi/genericmetadata.py`)

```text
Score(NamedTuple):        score:int, url:str, remote_hash:int, local_hash_name:str, local_hash:int
IssueResult(NamedTuple):  score:Score, series:ComicSeries, md:GenericMetadata
    distance (property) = 100 if score.score is None else score.score
ImageHash(NamedTuple):    Hash:int, Kind:str, URL:str          # Kind in {"", "ahash", "phash"} (talkers); "" = no hash, use URL
ComicSeries(dataclass):   id:str, name:str, aliases:set[str], count_of_issues:int|None, count_of_volumes:int|None,
                          description:str, image_url:str, publisher:str, start_year:int|None, format:str|None, web_links:list[Url]
GenericMetadata: ... _cover_image: ImageHash|None, _alternate_images: list[ImageHash]  (set by talkers, never written to tags)
```
- `GenericMetadata.is_empty` is a **computed property**: `True` iff every attribute in `__dict__` other than `is_empty` is falsy. Its setter is a no-op, and `replace(is_empty=False)` stores a dead `__dict__` entry that the property ignores. (Relevant to bug ID-B12.)
- `get_cover_page_index_list()`: `[0]` if `pages` is empty; otherwise the `archive_index` of every page whose `type == FrontCover` (in page-list order); if none, `[get_archive_page_index(0)]`.
- `get_archive_page_index(n)`: if `n < len(pages)` → `int(sorted(pages, key=display_index)[n].archive_index)`, else **0**.

Enums (`StrEnum` values = lower-case member name):
- `IssueIdentifier.Result` (plain `Enum` with `auto()`): `single_good_match`, `no_matches`, `single_bad_cover_score`, `multiple_bad_cover_scores`, `multiple_good_matches`.
- `MatchStatus`: `good_match`, `no_match`, `multiple_match`, `low_confidence_match`.
- `Status`: `success`, `match_failure`, `write_failure`, `fetch_data_failure`, `existing_tags`, `read_failure`, `write_permission_failure`, `rename_failure`.
- `Action`: `gui`, `print`, `delete`, `copy`, `save`, `rename`, `export`, `save_config`, `list_plugins`.
- `Result` (dataclass): `action, status, original_path, renamed_path=None, online_results=[], match_status=None, md=None, tags_read=[], tags_deleted=[], tags_written=[]`.
  `__str__`: `"{short path}: {matches}"` where matches = `None` (no results) / `str(online_results[0])` / `"\n" + "".join(f" -  {x}" for x in online_results)`.
- `OnlineMatchResults` (dataclass of lists): `good_matches, no_matches, multiple_matches, low_confidence_matches, write_failures, fetch_data_failures`.

.NET: `record Score(int Value, string Url, ulong RemoteHash, string LocalHashName, ulong LocalHash)`, `record IssueResult(Score Score, ComicSeries Series, GenericMetadata Md) { int Distance => Score.Value; }`, `record ImageHash(ulong Hash, string Kind, string Url)`.

---

## 3. IssueIdentifier (`comictaggerlib/issueidentifier.py`)

### 3.1 Configuration – `IssueIdentifierOptions` (dataclass) and defaults (from `ctsettings/file.py`)

| Field | Setting | Default | Meaning |
|---|---|---|---|
| `series_match_search_thresh` | `Issue_Identifier.series_match_search_thresh` | **90** | passed to `talker.search_for_series(series_match_thresh=…)` |
| `series_match_identify_thresh` | `Issue_Identifier.series_match_identify_thresh` | **91** | threshold for `titles_match` in `_filter_series` |
| `use_publisher_filter` | `Auto_Tag.use_publisher_filter` | `False` | |
| `publisher_filter` | `Auto_Tag.publisher_filter` | `["Panini Comics", "Abril", "Planeta DeAgostini", "Editorial Televisa", "Dino Comics"]` | entries are `strip()`ed and `casefold()`ed in the constructor |
| `quiet` | `Runtime_Options.quiet` | `False` | suppress `output_function` (logger still gets everything) |
| `cache_dir` | `Runtime_Options.config.user_cache_dir` | | for `ImageFetcher` (image cache DB) |
| `border_crop_percent` | `Issue_Identifier.border_crop_percent` | **10** | `_crop_border` ratio |
| `talker` | current talker | | |
| `tpb_detection` | `Issue_Identifier.tpb_detection` | `False` | enables `_filter_tpb` |

Constructor arguments: `(config, on_rate_limit: RLCallBack|None, output: Callable[[str], Any] = print, on_progress: Callable[[int, int, bytes], Any]|None = None)`.

Instance constants (hard-coded, not configurable):

| Name | Value | Meaning |
|---|---|---|
| `min_score_thresh` | **16** | best distance `>= 16` ⇒ "bad cover score" |
| `min_alternate_score_thresh` | **12** | round-2 results kept only if distance `< 12` |
| `min_score_distance` | **4** | results with distance `> best + 4` are pared |
| `strong_score_thresh` | **8** | a distance `<= 8` stops further comparisons for that issue |
| `image_hasher` | **1** initially | 1 = ahash, 2 = dead code (returns -1), 3 = phash |

Unused fields (do not port): `only_use_additional_meta_data`, `additional_metadata`, `search_result`.
`cancel: bool = False` (set from another thread to request cancellation), `current_progress = (0, 0)`.

### 3.2 Logging helpers
- `log_msg(msg)`: `str(msg)`, flush all root-logger handlers, then `output(msg)`.
- `output(*args, file=None, **kwargs)`: build a log line (`args[0].strip("\n")` if it is a string, all args joined by a space), `logger.info(line)`; if `config.quiet` return; else `output_function(*args, **kwargs)`.
.NET: `ILogger` + a per-job log sink (`IProgress<string>`); `quiet` only silences the sink.

### 3.3 `calculate_hash(image_data=b"", image=None) -> int`
`image_hasher == 3` → `ImageHasher(data, image).perception_hash()`; `== 2` → `-1`; else `average_hash()`.
**Trap:** `ImageHasher(data=b"", image=None)` raises `OSError` (empty data and no image) – see ID-B2.

### 3.4 `identify(ca, md) -> (Result, list[IssueResult])` – top-level algorithm
```
1. if not _check_requirements(ca): return (no_matches, [])
      - PIL missing → log "Python Imaging Library (PIL) is not available and is needed for issue identification."
      - not ca.seems_to_be_a_comic_archive() → log f"Sorry, but {ca.path} is not a comic archive!"
        (seems_to_be_a_comic_archive = known archiver AND page count > 0 AND archiver.is_valid(path))
2. terms, images, extra_images = _get_search_keys(md), _get_images(ca, md), _get_extra_images(ca, md)
   (all images are opened/cropped BEFORE checking that a search is possible)
3. if not (terms.series and terms.issue_number): log "Not enough info for a search!"; return (no_matches, [])
4. _print_terms(terms, images)            # log lines, see 3.13
5. issues = _search_for_issues(terms)     # list[(ComicSeries, GenericMetadata)]
6. log f"Found {len(issues)} series that have an issue #{terms['issue_number']}"
7. final, full = _cover_matching(terms, images, extra_images, issues)
8. final = _filter_tpb(md, final)
9. best = final[0].distance if final else 0
10. if best >= 16:
        len(final) == 1 → log "No matching pages in the issue." + separator + match line → single_bad_cover_score
        else            → log "Multiple bad cover matches!  Need to use other info..." → multiple_bad_cover_scores
    else:
        len(final) == 1 → match line → single_good_match
        len(final) == 0 → "No matches found :(" → no_matches
        else            → "More than one likely candidate." → multiple_good_matches; final = full; print each
11. return (result, final)
```
Separator line = 74 `-` characters. Match line (`_print_match`): `"-----> {series.name} #{md.issue} {md.title} ({md.month}/{md.year}) -- score: {score.score}"` (Python `str(None)` = `"None"` for missing values).

Decision vectors: `testdata/identify-decision.json` (round-1/round-2 distance lists → result + returned ids, in talker order before the stable sort; TPB filter off).

### 3.5 Search keys – `_get_search_keys(md) -> SearchKeys`
```
series           = md.series or ""
issue_number     = IssueString(md.issue).as_string()             # "" for None; "001" → "1"; "1.0" → "1"; "02.50" → "2.5"
alternate_number = IssueString(md.alternate_number).as_string()  # "" for None (never None despite the type hint)
month, year, issue_count, alternate_count, publisher, imprint = md.<same>   (None stays None)
page_count       = len(md.pages)
```
`IssueString` is specified in the comicapi spec; it **raises IndexError for the inputs "-" and "+"** (crash → port must return the text unchanged). Vectors: `testdata/identify-search-keys.json` (includes the crash cases with `expectedPort`).
Only `series`, `issue_number`, `year` are used for the search; `month`, `issue_count` are only logged; the rest is unused.

### 3.6 Collecting local images
`_get_images(ca, md)`: for each `cover_index` in `md.get_cover_page_index_list()`: `data = ca.get_page(cover_index)` → `_process_cover(str(cover_index), data)`. Names are the **archive index** as text ("0").

`_get_extra_images(ca, md)`: for `i in range(1, min(3, ca.get_number_of_pages()))` (logical pages 1 and 2 if they exist): `data = ca.get_page(md.get_archive_page_index(i))` → `_process_cover(str(i), data)`.
- If `md.pages` is empty, `get_archive_page_index(i)` returns **0** → the "extra" pages are the cover again (ID-B11).
- `ca.get_page` returns `b""` if the index has no file name, and the **ComicTagger logo image** (`ComicArchive.logo_data`) if reading the file throws.

`_process_cover(name, data) -> list[(name, Image)]`:
1. `Image.open(BytesIO(data))` (lazy). Any exception → `logger.error("Failed to read image: %s", e)` → `[]`.
2. `images = [(name, img)]`.
3. `aspect = float(h) / float(w)`; if `aspect < 1.0` (landscape) → `_crop_double_page(img)` → append `("double page", right_half)` if not None.
4. `cropped = _crop_border(img, border_crop_percent)` (always on the **original** image, never on the half) → append `("black border cropped", cropped)` if not None. `_crop_border` decodes the image (`convert("RGB")`) **outside** any try → a truncated/corrupt image throws out of `identify` (ID-B5).

`_crop_double_page(im)`: `im.crop((int(w/2), 0, w, h))` – the right half (front cover of a back+front spread); `int(w/2)` = floor for positive w. Exception → log, `None`.
Test: the right half of a (2w × h) spread built from (last page, cover) must give the same ahash as the cover (after JPEG round trip) – `identify-fixture-hashes.json` entry 2.

`_crop_border(im, ratio)` (adapted from StackOverflow 10616717):
```
tmp  = im.convert("RGB")
diff = ImageChops.difference(tmp, black)          # = tmp itself
diff = ImageChops.add(diff, diff, 2.0, -100)       # per channel: clip(int((v+v)/2.0 - 100), 0, 255) = max(v-100, 0)
bbox = diff.getbbox()                              # smallest box containing any pixel with ANY channel > 100
                                                   # (left, top, right_exclusive, bottom_exclusive) or None if none
width_percent = height_percent = 0
if bbox:
    width_percent  = int(100 - ((bboxW / im.width)  * 100))     # double arithmetic, truncation toward 0
    height_percent = int(100 - ((bboxH / im.height) * 100))
if width_percent > ratio or height_percent > ratio: return im.crop(bbox)    # crop of the ORIGINAL (mode preserved)
return None
```
- A pixel is "content" iff `max(R, G, B) > 100` after RGB conversion (alpha simply dropped).
- Exactly `ratio` percent is **not** cropped (strict `>`). Help text says "If the difference in height is less than 10% the cover will not be cropped" – the code checks width **or** height.
- .NET: compute on the decoded RGB buffer: scan for `max(r,g,b) > 100`; reproduce the percent expression exactly: `(int)(100 - ((double)bw / width * 100))`.
Vectors: `testdata/identify-crop-border.json` (`expectedBBox`, `widthPercent`, `heightPercent`, `expectedCrop` = null when not cropped).

### 3.7 `_search_for_issues(terms) -> list[(ComicSeries, GenericMetadata)]`
```
try: search_results = talker.search_for_series(terms.series,
            callback=lambda cur,total: _user_canceled(partial(progress_callback, cur, total, b"")),
            series_match_thresh=config.series_match_search_thresh, on_rate_limit=on_rate_limit)
except TalkerError as e: log f"Error searching for series.\n{e}"; return []          # ID-B4
if not search_results: return []
filtered = _filter_series(terms, search_results); if not filtered: return []
log f"Searching in {len(filtered)} series"
_user_canceled(partial(progress_callback, 0, len(filtered), b""))
series_by_id = {s.id: s for s in filtered}                  # insertion-ordered; duplicate ids collapse (last wins, first position)
try: talker_result = talker.fetch_issues_by_series_issue_num_and_year(list(series_by_id), terms.issue_number, terms.year, on_rate_limit=on_rate_limit)
except TalkerError as e: log f"Issue with while searching for series details. Aborting...\n{e}"; return []   # ID-B4
if not talker_result: return []
_user_canceled(partial(progress_callback, 0, 0, b""))
for issue in talker_result:                                  # keep talker order
    if issue.series_id in series_by_id: append((series_by_id[issue.series_id], issue))
    else: logger.warning("Talker '%s' is returning arbitrary series when searching by id", talker.id)
```
The order of `issues` = order returned by the talker. It matters because the later sort is stable (ties keep talker order).

### 3.8 `_filter_series(terms, search_results) -> list[ComicSeries]`
For each series (order preserved):
- `date_approved = not (terms.year is not None and item.start_year is not None and item.start_year > terms.year + 1)`
- `length_approved = any(utils.titles_match(terms.series, name, series_match_identify_thresh) for name in [item.name, *item.aliases])`.
- `publisher_approved = not (use_publisher_filter and item.publisher and item.publisher.casefold() in publisher_filter)` (exact casefolded equality; no strip of the series' publisher; no imprint logic).
- keep iff all three; otherwise `logger.debug("Filtered out series: …")`.

`utils.titles_match(a, b, threshold)` (spec'd with comicapi utils): `thresh = threshold/100`; both sides `sanitize_title()` (NFKD + casefold, remove `'` and `"`, keep only Unicode categories L/Z/N/P, replace P with `-`, remove articles); `difflib.SequenceMatcher(None, a, b)`; return False if `real_quick_ratio() < thresh`, or `quick_ratio() < thresh`, or `ratio() < thresh`; else True. The .NET port needs an exact `SequenceMatcher.ratio()` clone (see `gui-dialogs-sequencematcher-ratio.json`; autojunk applies only for sequences ≥ 200 chars).
Vectors: `testdata/identify-filter-series.json` (with the per-name ratios).

### 3.9 Hash-kind selection & cover matching – `_cover_matching(terms, images, extra_images, issues) -> (final, full)`
```
# 1. choose local hash algorithm from the FIRST issue that carries a typed hash
for series, issue in issues:
    if isinstance(issue._cover_image, ImageHash):
        if issue._cover_image.Kind == "phash": image_hasher = 3; break
        elif issue._cover_image.Kind == "ahash": image_hasher = 1; break
        # "" or any other kind ("dhash") → keep scanning
# (image_hasher is never reset; it persists for later identify() calls on the same instance – ID-B6)

# 2. round 1: covers only, primary online cover only
m1 = _match_covers(terms, images, issues, use_alternates=False)
if not m1: log ":-( no matches!"; return (m1, m1)
m1.sort(key=distance)                       # STABLE sort
log f"Compared to covers in {len(m1)} issue(s): {distances}"     # Python list repr, e.g. "[0, 12, 30]"

# 3. round 2 only if the best round-1 distance >= 16
final = m1; m2 = []
if m1[0].distance >= 16:
    log "Very weak scores for the cover. Analyzing alternate pages and covers..."
    temp = _match_covers(terms, images + extra_images, issues, use_alternates=True)
    m2 = [r for r in temp if r.distance < 12]          # strict
    if m2:
        log "Success in secondary/alternate cover matching!"
        final = m2; final.sort(key=distance)             # stable
        log "[Second round cover matching: best score = {best_score}]"   # literal braces: missing f-prefix (cosmetic)

# 4. pare
best = final[0].distance
full = shallow copy of final
remove from final every item with distance > best + 4          # list is sorted → keeps the prefix with distance <= best+4
if len(final) > 5: full = final                                 # (the pared list)
return (final, full)
```
Semantics of `full`: if the pared list has ≤ 5 entries, `full` is the **unpared** list (all candidates, possibly dozens with terrible distances); otherwise it is the pared list. `identify()` returns `full` only for `multiple_good_matches` (ID-B9).
Round 2 compares against `images + extra_images` (covers, their crops, pages 1–2 and their crops) and against primary + alternate online covers; when round 2 yields nothing below 12, the round-1 list is used.

### 3.10 `_match_covers(terms, images, issues, use_alternates) -> list[IssueResult]`
```
hashes = [(name, calculate_hash(image=img)) for name, img in images]     # recomputed every round
counter = 0; alternate = " Alternate" if use_alternates else ""
for series, issue in issues:
    current_progress = (counter, len(issues))
    _user_canceled(partial(progress_callback, counter, len(issues), b"")); counter += 1
    log f"Examining{alternate} covers for Series ID: {series.id} {series.name} ({series.start_year}):"
    try:
        alt = issue._alternate_images if use_alternates else []
        score = _get_issue_cover_match_score(issue._cover_image, alt, hashes)
    except Exception:
        logger.exception("Scoring series%s covers failed", alternate)
        return []                                   # ← discards ALL results, swallows cancel/network errors (ID-B2/ID-B3)
    match = IssueResult(score, series, issue); append
    log f"best score {match.distance:03}"; log ""
```

### 3.11 `_get_issue_cover_match_score(primary, alt_urls, local_hashes) -> Score`
```
NO_MATCH = Score(score=100, url="", remote_hash=0, local_hash=0, local_hash_name="0")
if primary is None or (not primary.Kind and not primary.URL): return NO_MATCH      # alternates are then ignored too
remote = []                                   # list of (url, hash)
if primary.Kind:   remote.append((primary.URL, primary.Hash)); log f"Using provided hash for cover matching. Hash: {primary.Hash}, Kind: {primary.Kind}"
elif primary.URL:  remote = _get_remote_hashes([primary.URL]); log f"Downloading image for cover matching: {primary.URL}"
only_urls = []
for alt in alt_urls:
    if alt.Kind:   remote.append((alt.URL, alt.Hash))          # typed hashes first, in order
    elif alt.URL:  only_urls.append(alt.URL)
if only_urls:      remote.extend(_get_remote_hashes(only_urls)) # downloaded ones after all typed ones
if alt_urls:       log f"[{len(alt_urls) - 1} alt. covers]"     # off by one (cosmetic)

scores = []
for (lname, lhash) in local_hashes:              # outer: local images in order (cover(s), double page, border cropped, extra pages…)
    for (url, rhash) in remote:                  # inner: remote order as built above
        d = hamming_distance(lhash, rhash)
        scores.append(Score(d, url, rhash, lname, lhash)); log f" -  {d:03}"
        if d <= 8: goto done                     # strong match: stop ALL comparisons for this issue
done:
if not scores: return NO_MATCH
return min(scores, key=score)                    # FIRST minimal element wins on ties
```
- `primary.Kind` truthy with `Hash == 0` is used as a real hash 0 (see ID-B1).
- A typed primary hash has its `URL` copied into the Score (may be "").
- Vectors: `testdata/identify-cover-match-score.json` (`downloadedUrlHashes` = what `_get_remote_hashes` returns per URL; values are decimal strings of `ulong`).

`_get_remote_hashes(urls) -> list[(url, hash)]`:
```
for url in urls:
    try: data = ImageFetcher(config.cache_dir).fetch(url, blocking=True)
    except ImageFetcherException: log f"Network issue while fetching alt. cover image from {talker.name}. Aborting..."; raise IssueIdentifierNetworkError
    _user_canceled(partial(progress_callback, current_progress[0], current_progress[1], data))   # GUI shows the downloaded cover
    append((url, calculate_hash(data)))           # data == b"" (404 / non-image) → OSError (ID-B2)
    if cancel: raise IssueIdentifierCancelled
```
`ImageFetcher.fetch(blocking=True)` (spec'd elsewhere): SQLite cache lookup → else `requests.get(url, headers={"user-agent": "comictagger image fetcher/<version>"})` (no timeout, no HTTP status check) → `PIL.Image.open(...).verify()`; unidentified image → returns `b""`; `requests.RequestException` → `ImageFetcherException("Network Error!")`.

### 3.12 TPB filter – `_filter_tpb(md, results)` and `_comic_is_tpb(md)`
```
_filter_tpb(md, results):
    if not tpb_detection: return results
    if xlate_int(md.issue_count) is None and len(md.pages) < 1:
        log f"Unable to filter TPBs: comic must have a page count > 0: {md.pages}"; return results
    if len(results) == 1: log "Unable to filter TPBs: Only a single result"; return results
    issue_count = xlate_int(md.issue_count) or 0
    new = []
    for m in results:
        if issue_count > 1 and m.series.count_of_issues == 1:
            log f"Removing series {m.series.name} [{m.series.id}] from consideration local comic reports issue count for series at {issue_count} issues. Match issue count is {m.series.count_of_issues}"
            continue
        if _comic_is_tpb(m.md) == _comic_is_tpb(md): new.append(m)
        else: log f"Removing series {m.series.name} [{m.series.id}] from consideration match is tpb: {…}, comic is tpb: {…}"
    return new if new else results            # (assignment happens inside the loop in Python; same effect)
```
`xlate_int(x)`: strings are stripped; `None`/`""` → None; non-numeric chars are deleted (`"12abc"` → 12, `"1.5"` → 1); unparsable → None.

`_comic_is_tpb(md) -> bool`:
1. `title = sanitize_title(md.title or "", basic=True).split()` – basic sanitize = NFKD + casefold + remove `'` and `"`; split on whitespace. True if `title` non-empty and (`"tpb" in title` (whole token) or `title == ["trade","paper"]` or `== ["trade","paperback"]` or `== ["trade"]`).
2. `fmt = sanitize_title(xlate(md.format) or "", basic=True)` (`xlate` = str + strip, None for blank). True if `fmt` ∈
   `"annual", "anthology", "box set", "box-set", "directors cut", "giant", "giant size", "giant-size", "hardcover", "hard-cover", "king", "king size", "king-size", "one shot", "one-shot", "point 1", "special", "tpb", "trade paper back", "year 1", "year one"` (exact string membership).
3. True if `len(md.pages) > 100`.
4. else False.
Online candidates from Comic Vine normally have no `format` and no `pages`, so only the title rule applies to them.
Vectors: `testdata/identify-tpb.json` (`expectedOriginal`). See ID-B7 for the recommended corrected list.

### 3.13 `_print_terms` (log text, keep for the job log)
```
Using {talker.name} to search for:
\tSeries: {series}
\tIssue:  {issue_number}
\tMonth:  {month}        (only if not None)
\tYear:   {year}         (only if not None)
\tCount:  {issue_count}  (only if not None)
Cover: {name}            (one per entry in images)
Searching for {series} #{issue_number} ...
```

### 3.14 Cancellation & progress
- `progress_callback(current:int, total:int, image:bytes)`: called before each candidate issue (image `b""`), after each downloaded remote cover (with the image bytes), and from the talker's series-search callback.
- `cancel` is polled by `_user_canceled()` which raises `IssueIdentifierCancelled` before invoking the callback. Because `_match_covers` wraps scoring in `except Exception`, a cancel during an image download becomes "no matches" (ID-B3).
- GUI callers catch `IssueIdentifierCancelled` and report `fetch_data_failure`.
.NET: use `CancellationToken` (throw `OperationCanceledException`, never swallow it) and `IProgress<IdentifyProgress>` with `(int Current, int Total, byte[]? CoverImage)`.

### 3.15 Exceptions
`IssueIdentifierNetworkError(Exception)`, `IssueIdentifierCancelled(Exception)` – plain subclasses of `Exception` (hence caught by the broad handler).

### 3.16 Python → .NET pitfalls for this file
- `list.sort(key=…)` is stable → use LINQ `OrderBy` (stable), **not** `List<T>.Sort` (unstable).
- `min(score_list, key=…)` returns the first minimum → `MinBy` returns the first too – OK.
- `int(x)` on positive doubles = truncation = `(int)x`.
- `aspect_ratio < 1.0`: square images are not split.
- `{:03}` → `d.ToString("000")`; `str(None)` in log lines prints `None`.
- Python dict insertion order (`series_by_id`) → use an ordered structure (`List` + `Dictionary`) in .NET; `Dictionary<,>` enumeration order is not guaranteed.

---

## 4. Tag pipeline glue (`comictaggerlib/tag.py`)

### 4.1 `identify_comic(ca, md, tags_read, match_results, config, talker, output, on_rate_limit, on_progress=None) -> (Result, OnlineMatchResults)`
Runs the classic IssueIdentifier for one archive and converts the outcome into a `Result` + bucket in `OnlineMatchResults`. Callers: CLI `online_tag()` (after optional quick-tag), GUI auto-tag thread.

```
1. if md is None or md.is_empty:
       logger.error("No metadata given to search online with!")
       res = Result(save, status=match_failure, original_path=ca.path, match_status=no_match, tags_read=tags_read)
       match_results.no_matches.append(res); return
2. iio = IssueIdentifierOptions(<from config, see 3.1>); ii = IssueIdentifier(iio, output=output, on_rate_limit=…, on_progress=…)
3. if not config.Auto_Tag.use_year_when_identifying: md.year = None                       # MUTATES caller's md (ID-B13)
4. if config.Auto_Tag.ignore_leading_numbers_in_filename and md.series is not None:
       md.series = re.sub(r"^([\d.]+)", "", md.series)                                    # MUTATES; applies to ANY series source
5. result, matches = ii.identify(ca, md)
6. res = Result(save, status=match_failure, original_path=ca.path, online_results=matches, tags_read=tags_read)
7. multiple_bad_cover_scores                          → match_status=low_confidence_match, append to low_confidence_matches, return
   single_bad_cover_score and not save_on_low_confidence → low_confidence_match, low_confidence_matches, return
   multiple_good_matches                              → multiple_match, multiple_matches, return
   no_matches                                         → no_match, no_matches, return
8. (single_good_match, or single_bad_cover_score with save_on_low_confidence=True)
   try: ct_md = talker.fetch_comic_data(issue_id=matches[0].md.issue_id, on_rate_limit=on_rate_limit)
   except TalkerError: logger.exception("Error retrieving issue details. Save aborted. %s", e); ct_md = GenericMetadata()
9. ct_md = prepare_metadata(md, ct_md, config)
10. if ct_md.is_empty: status=fetch_data_failure, match_status=good_match, fetch_data_failures.append, return   # DEAD CODE (ID-B12)
11. res.status = success; res.md = ct_md; if result == single_good_match: res.match_status = good_match
    (match_status stays None for a saved low-confidence match – ID-B15; the caller appends to good_matches after writing)
12. return (res, match_results)
```
Regex note (`^([\d.]+)`): Python 3 `\d` = any Unicode `Nd` digit; .NET `\d` is the same without `RegexOptions.ECMAScript`. The replacement leaves following whitespace: `"100 Bullets"` → `" Bullets"`, `"52"` → `""` (search then impossible). The GUI auto-tag thread applies a different regex first (`(^[\d.]*)(.*)` → `\2`) only to filename-derived metadata. Vectors: `testdata/gui-dialogs-leading-numbers.json` (columns `afterIdentifyComic`, `recommended`).

Settings used (defaults): `Auto_Tag.use_year_when_identifying = True`, `Auto_Tag.ignore_leading_numbers_in_filename = False`, `Auto_Tag.save_on_low_confidence = False`, `Auto_Tag.assume_issue_one = False` (used by callers, see ID-B14).

### 4.2 MatchStatus/Status mapping table (port as a pure function)

| IssueIdentifier result | save_on_low_confidence | status | match_status | bucket |
|---|---|---|---|---|
| (md empty) | – | match_failure | no_match | no_matches |
| multiple_bad_cover_scores | any | match_failure | low_confidence_match | low_confidence_matches |
| single_bad_cover_score | False | match_failure | low_confidence_match | low_confidence_matches |
| single_bad_cover_score | True | success | **None** (fix: low_confidence_match) | (caller: good_matches) |
| multiple_good_matches | any | match_failure | multiple_match | multiple_matches |
| no_matches | any | match_failure | no_match | no_matches |
| single_good_match | any | success | good_match | (caller) |
| fetch failed (after fix) | any | fetch_data_failure | good_match | fetch_data_failures |

### 4.3 How the CLI chains quick-tag and identify (`cli.py` `online_tag`, for context)
1. If `--id` given: `fetch_comic_data(issue_id)`; TalkerError → fetch_data_failure; empty → no_match; else good_match + `prepare_metadata`.
2. `query_md = md.copy()`. If `Runtime_Options.enable_quick_tag`: `try_quick_tag(ca, query_md)`; on success (`qt_md` not empty) → good_match, `prepare_metadata(md, qt_md, config)`, return.
3. If `query_md.issue` is None/"" and `assume_issue_one` → `query_md.issue = "1"` … but then `identify_comic(ca, **md**, …)` is called with the original `md` (ID-B14).
GUI auto-tag: if `md.issue` empty and md not empty → `"1"` if `assume_issue_one` else `xlate(md.volume)`; `use_year_when_identifying` is applied by both the GUI thread and `identify_comic`.

---

## 5. Metadata preparation (`comictaggerlib/md.py`)

### 5.1 `prepare_metadata(md, new_md, config) -> GenericMetadata`
Merges online data (`new_md`) into the local metadata (`md`) and stamps the notes.
```
1. if config.Metadata_Options.apply_transform_on_import (default False): new_md = CBLTransformer(new_md, config).apply()
2. final = md.copy()                                     # deep copy
3. if config.Auto_Tag.clear_tags (default False): final = GenericMetadata()
4. final.overlay(new_md, config.Metadata_Options.metadata_merge (default OVERLAY), config.Metadata_Options.metadata_merge_lists (default True))
5. issue_id = f" [Issue ID {final.issue_id}]" if final.issue_id else ""
6. origin   = f" using info from {final.data_origin.name}" if final.data_origin is not None else ""
7. notes    = f"Tagged with ComicTagger {ctversion.version}{origin} on {datetime.now():%Y-%m-%d %H:%M:%S}.{issue_id}"
8. if config.Auto_Tag.auto_imprint (default False): final.fix_publisher()
9. return final.replace(is_empty=False,                                   # no effect (computed property)
                        notes=utils.combine_notes(final.notes, notes, "Tagged with ComicTagger"),
                        description=cleanup_html(final.description, config.Metadata_Options.remove_html_tables (default False)) or None)
```
- `datetime.now()` = **local time, no timezone** – format `yyyy-MM-dd HH:mm:ss` (24 h). In .NET use an injectable `TimeProvider` (`timeProvider.GetLocalNow()`), format with `CultureInfo.InvariantCulture`.
- `issue_id`/`origin` come from the **merged** result (online values win under OVERLAY).
- `description` passes through `cleanup_html` (talker utils spec) every time, even when it already is plain text; `""` becomes `None`.
- Even with an empty `new_md` the result always has notes → never `is_empty` (ID-B12).

`utils.combine_notes(existing, new, split)` (comicapi utils):
```
split_notes, split_str, untouched = (existing or "").rpartition(split)     # LAST occurrence
if split_notes or split_str: return (split_notes + (new or "")).strip()     # everything AFTER the last marker is dropped (ID-B16)
else:                         return (untouched + "\n" + (new or "")).strip()
```
`str.strip()` strips Unicode whitespace (in .NET `string.Trim()` – equivalent for practical purposes).
Vectors: `testdata/identify-combine-notes.json` (`expectedOriginal`, `expectedFixed`), `testdata/identify-prepare-metadata.json` (version "1.3.2a5", now 2022-04-16 15:52:26).

Fixed `combine_notes` algorithm (matches `expectedFixed`): find the last occurrence of `split`; if found, replace the text from that index up to (not including) the next `'\n'` (or end of string) with `new`; keep everything before and after; `Trim()`. If not found: `(existing + "\n" + new).Trim()`.

### 5.2 `read_selected_tags(tag_ids, ca, mode=OVERLAY, merge_lists=False) -> (md, tags_used, error)`
```
md = GenericMetadata(); error = None; tags_used = []
try:
    for tag_id in tag_ids:                       # order = priority (later overlays earlier)
        metadata = ca.read_tags(tag_id)
        if not metadata.is_empty: md.overlay(metadata, mode=mode, merge_lists=merge_lists); tags_used.append(tag_id)
except Exception as e: error = e                 # stops at the first failing tag; earlier tags stay merged
return md, tags_used, error
```
Used by the GUI (tagger window, auto-tag match window). Port: return a result object with per-tag errors instead of stopping at the first exception (a broken CIX should not prevent reading a valid CR block) – behaviour change, document it.

---

## 6. Quick-tag via hash server (`comictaggerlib/quick_tag.py`)

Quick-tag identifies a comic by sending the cover's ahash/dhash/phash to an external "comic-hasher" server, which returns issue IDs whose stored cover hashes are within a Hamming distance. Only the CLI uses it (`cli.py` `try_quick_tag`, see 4.3); there is no GUI caller in the reference. For the Blazor port it should be an optional first stage of auto-tag (off by default, like `Runtime_Options.enable_quick_tag`).

### 6.1 Settings (group "Quick Tag", registered only when quick-tag is enabled)

| CLI flag | config key | default | type / notes |
|---|---|---|---|
| `--url`, `-u` | `Quick_Tag.url` | `"https://comic-hasher.narnian.us"` | `utils.parse_url` (urllib3 `Url`) |
| `--max` | `Quick_Tag.max` | `8` | int, max Hamming distance sent to the server ("Lower score means more accurate") |
| `--aggressive-filtering` / `--no-aggressive-filtering` | `Quick_Tag.aggressive_filtering` | `False` | bool |
| `--hash` | `Quick_Tag.hash` | `list(HashType)` = `[phash, dhash, ahash]` | `nargs="+"`, values `ahash`/`dhash`/`phash` |
| `--exact-only` / `--no-exact-only` | `Quick_Tag.exact_only` | `True` | bool, "Skip non-exact matches if exact matches are found" (evaluated by the server) |

Also used: `Runtime_Options.interactive` (CLI prompt), `Runtime_Options.config.user_cache_dir` (bad-ID DB), `Runtime_Options.enable_quick_tag`. `__version__ = "0.1"` (passed to `IDCache`, unused).

### 6.2 Types

```
HashType (StrEnum, auto() → lower-case member name; declaration order matters for sorting):
    PHASH = "phash", DHASH = "dhash", AHASH = "ahash"        # sort index 0,1,2
Hash     = {"Hash": int, "Kind": HashType}                   # TypedDict (JSON object)
ID_dict  = {"Domain": str, "ID": str}
ID       = NamedTuple(Domain: str, ID: str)                  # value equality + ordering (Domain, then ID; code-point string compare)
Result   = {"Hash": Hash, "ID": ID_dict, "Distance": int, "EquivalentIDs": list[ID_dict]}   # one server hit
Distance = NamedTuple(hash: HashType, distance: int); repr "phash=3"
NameMatches = NamedTuple(confident_match: tuple[(Hashes, md)], probable_match: tuple[(Hashes, md)])
```
.NET: `enum HashKind { Phash, Dhash, Ahash }` (JSON names lower-case), `record struct HashId(string Domain, string Id) : IComparable` using `string.CompareOrdinal`, `record HashHit(...)`.

### 6.3 Hash-server HTTP API (`SearchHashes`, lines 391-414)

```
GET urljoin(url, "/match_cover_hash")?max=<max>&ahash=<hex>&dhash=<hex>&phash=<hex>&exactOnly=<True|False>
```
- Query parameters in exactly this order: `max` (`str(int)`), `ahash`, `dhash`, `phash`, `exactOnly` (`str(bool)` → **`"True"`/`"False"`**, capitalised). A kind not selected in `--hash` is still sent with an empty value (`ahash=`).
- Hash encoding: `hex(h)[2:]` → lower-case hex, **no zero padding**, no `0x` (hash 0 → `"0"`). .NET: `((ulong)h).ToString("x", CultureInfo.InvariantCulture)`.
- `urljoin` with the absolute path `/match_cover_hash` replaces any path of the configured URL (QT-9).
- No headers, no auth, **no timeout** (QT-9).
- Response handling:
  - `status != 200`: `text = resp.json()["msg"]` (fallback `resp.text` on any exception). If `text == "No hashes found"` → return `[]` (= no results, not an error). Otherwise `logger.error("message from server: %s", text)` and `raise Exception(f"Failed to retrieve results from the server: {text}")`.
  - `status == 200`: return `resp.json()["results"]` – a JSON array of `Result` objects, e.g.
    ```json
    {"results":[{"Hash":{"Hash":12345678901234,"Kind":"phash"},"ID":{"Domain":"comicvine.gamespot.com","ID":"140529"},"Distance":2,"EquivalentIDs":[{"Domain":"metron.cloud","ID":"77"}]}]}
    ```
    `Hash.Hash` is a JSON integer up to 2^64-1 (deserialize as `ulong`). A missing `results` key or a non-JSON body raises (caught by the caller, 6.11).
- Server semantics (server not in this repo, inferred from the client): one `Result` per (stored hash, ID) within `max`; with `exactOnly=True` the server returns only exact hits when there are any.

### 6.4 `Hashes` – per-ID aggregate (lines 81-178)

Constructor `Hashes(*, hashes: Iterable[Result], domain: str | None, id: ID | None = None)`:
1. De-dupe: dict keyed by `(Hash.Hash, Hash.Kind, ID.Domain, ID.ID)`; last value wins, position of first occurrence kept (Python dict semantics).
2. `self.hashes` = de-duped results stable-sorted by kind index (PHASH, DHASH, AHASH). Two different stored hashes of the same kind for one ID both survive (→ count 4+, QT-2).
3. `count = len(hashes)`.
4. `id = ID(**hashes[0]["ID"])` if `id` is None else `id`.
5. If `domain` and `id.Domain != domain`: for every hash, for every `EquivalentIDs` entry with `Domain == domain`: `id = ID(**e_id)` – the **last** match wins (QT-13). If none matches, the foreign id stays (it is later dropped by `get_mds`).

Members:
- `hash(kind=None)`: with kind → first result of that kind or None; without → `hashes[0]` (best kind available).
- `distance` = `int(statistics.mean(Distance of all hashes))` → floor of the mean (values are non-negative). .NET: `sum / count` integer division.
- `modifier_scoring = {3: 64/64, 2: 60/64, 1: 58/64}`.
- `score`:
  ```
  vals = [(64 - d) / 64 for d in distances][:3]
  vals += [(64 - 9) // 64] * (3 - len(vals))        # == 0 (integer division!) – intended 55/64 (QT-1)
  vals.append(modifier_scoring[len(self.hashes)])  # KeyError when count > 3 (QT-2)
  score = int(mean(int(x * 100) for x in vals))
  ```
  Exact integer form for .NET (all values are dyadic, no float error): per hash `((64 - d) * 100) / 64` (int division); filler original `0`, fixed `85` (= `int(55/64*100)`); modifier 3→`100`, 2→`93`, 1→`90`; `score = sum / 4` (int division). Vectors: `testdata/identify-quicktag-hashes.json` (`scoreOriginal`/`exactOriginal` vs `scoreFixed`/`exactFixed`, `key`, `kindsInOrder`, `distance`, resolved `id`).
- `kinds` = set of kinds; `distances` = tuple of `Distance(kind, d)` in hash order (printed e.g. `(phash=0, dhash=1)`; a 1-tuple prints `(phash=0,)`).
- `exact` = `score >= 95 and len(hashes) > 1`. With the original score only 3-hash groups can be exact (2 hashes at distance 0 score 73).
- `key` = `(-count, tuple(distances in hash order))` – lexicographic: more hashes first, then distances compared positionally (positions may be different kinds, e.g. `(phash, ahash)` vs `(phash, dhash)`), shorter tuple first on a common prefix. .NET: custom `IComparer<Hashes>`.
- `should_break(previous)` (aggressive filtering):
  ```
  group_limit = 3; if previous.count - self.count == 1: 2; if == 2: 0
  if self.distance - previous.distance > group_limit: True
  if count == 1 and hashes[0].Kind == AHASH and previous.count > 1: True
  else False
  ```
  Vectors: `testdata/identify-quicktag-should-break.json`.
- `__repr__`: `Hashes(id=ID(Domain='…', ID='…'), count=3, distance=0, score=100, 'exact'=True)` (log/output only).

### 6.5 `limit(results, limit) -> list[list[Hashes]]` (lines 299-308)
```
for each run of consecutive items with equal .count (itertools.groupby – NOT a global grouping):
    group = list(run)
    out.append(sorted(group[:limit], key=key))     # truncate THEN sort
    limit -= len(group)                            # full group length, not the truncated length
    if limit <= 0: break
```
With key-sorted input this yields groups by count (3, 2, 1) with at most the original `limit` items; once the budget is used up, the remaining count groups are dropped entirely. Vectors: `testdata/identify-quicktag-limit.json`.

### 6.6 Bad-ID cache `IDCache` (lines 186-249) and `KNOWN_BAD_IDS` (287-296)
- File `<user_cache_dir>/bad_ids.db` (SQLite):
  ```sql
  CREATE TABLE IF NOT EXISTS bad_ids(
      domain      TEXT NOT NULL,
      id          TEXT NOT NULL,
      PRIMARY KEY (id, domain))
  ```
- `add_ids(set[ID])`: `INSERT into bad_ids (domain, ID) VALUES (?, ?) ON CONFLICT DO NOTHING` per id; committed by `with con`.
- `get_ids()`: `SELECT * FROM bad_ids` → `dict[domain, set[ID]]` (default empty set).
- `clear_cache()`: close + delete file, no re-create (not called anywhere).
- Connection per thread (re-opened when the calling thread changes, the old one is never closed); a new `IDCache` per `QuickTag` instance, i.e. per file (QT-12).
- Static `KNOWN_BAD_IDS = {"comicvine.gamespot.com": {ID(…,"737049"), ID(…,"753078"), ID(…,"390219")}}`.
- `QuickTag.__init__`: `known_bad_ids = bad_ids.get_ids()`, then unions `KNOWN_BAD_IDS` into it. **All filtering uses the static `KNOWN_BAD_IDS`, never `self.known_bad_ids`** → persisted bad IDs are written but never applied (QT-5).
- .NET: table in the app cache DB (Microsoft.Data.Sqlite, short-lived connections, SRC-25/KI-REQ-05), loaded once per job; entries get a timestamp/TTL because "not returned" may be transient.

### 6.7 `QuickTag(url, domain, talker, config, output)` and `id_comic` (lines 311-389)
`domain` = `str(utils.parse_url(talker.website).host)`, e.g. `"comicvine.gamespot.com"`.

`id_comic(ca, tags, hashes: set[HashType], exact_only, interactive, aggressive_filtering, max_hamming_distance) -> GenericMetadata | None`:
```
1. if not ca.seems_to_be_a_comic_archive(): raise Exception(f"{ca.path} is not an archive")
2. cover_index = tags.get_cover_page_index_list()[0]     # tags = query md; no pages → 0; FrontCover pages, else archive index of page 0
   cover_image = Image.open(BytesIO(ca.get_page(cover_index))); cover_image.load()   # decode errors raise (caught by caller)
3. self.limit = 15 if aggressive_filtering else 30
4. output(f"Tagging: {ca.path}"); output("hashing cover")
5. ahash/dhash/phash = hex(hasher.<kind>())[2:] for each selected kind, else ""   (ImageHasher(image=cover_image), §1)
6. output("Searching hashes"); logger.info("Searching with ahash=%s, dhash=%s, phash=%s", …)
7. results = SearchHashes(max, ahash, dhash, phash, exact_only)
   if not results: output("No results found for QuickTag"); return None
8. IDs = [Hashes(hashes=group, id=key, domain=self.domain)
          for key, group in groupby(sorted(((ID(**r["ID"]), r) for r in results), key=(ID, Kind)), key=ID)]
   IDs = sorted(IDs, key=Hashes.key)
   output(f"Total number of IDs found: {len(IDs)}")
9. aggressive, display = match_results(IDs, aggressive_filtering)
10. chosen = display_results(aggressive, display, ca, tags, interactive, aggressive_filtering)
11. if chosen: return talker.fetch_comic_data(issue_id=chosen.ID, on_rate_limit=None)   # TalkerError propagates
    return None
```
Grouping is by the **server's primary** `ID`; domain re-mapping happens inside `Hashes`. Two server IDs that map to the same talker ID become two `Hashes` with equal `id` (collapsed later by dict keys in `check_matches`, last wins).

### 6.8 `match_results(results, aggressive_filtering) -> (aggressive, normal)` (lines 494-510)
```
exact = [r for r in results if r.exact]                 # from ALL results, not the limited ones
limited = limit(results, self.limit)
logger.debug("Only looking at the top %d out of %d hash scores", min(len(results), self.limit), len(results))
for i, grp in enumerate(limited): limited[i] = _filter_hash_results(grp)     # no-op (QT-3)
aggressive, normal = _filter_hashes(chain(*limited), aggressive_filtering)
if exact: output(f"{len(exact)} exact result found. Ignoring any others: {exact}"); aggressive = exact
return aggressive, normal
```
`_filter_hash_results(results)` (441-463): iterates by key, tracks the previous distance per kind, marks a group "skipped" when every one of its hashes is > 3 worse than the previous distance of the same kind (and every later group once one is skipped) – but **appends every group to the output anyway**; only logs `"Filtering bottom %d of %s results as they seem to all be substantially worse"` (QT-3).

`_filter_hashes(hashes, aggressive_filtering)` (465-492):
```
if empty: return [], []
hashes = sorted(hashes, key)                     # re-sorts across the count groups
groups = [h0]; aggressive_groups = [h0]; previous = h0; skipped = []; aggressive_skip = False
for g in hashes[1:]:
    if g.distance - previous.distance > 3 or skipped: skipped.append(g)
    elif aggressive_filtering and g.should_break(previous): aggressive_skip = True     # sticky
    if not aggressive_skip: aggressive_groups.append(g)
    groups.append(g)                             # skipped groups are still appended (QT-4)
    previous = g
logger.debug("skipping (%d|%d)/%d results", …) if anything was skipped
return aggressive_groups, groups
```
Effective original behaviour: `normal` = all limited groups; `aggressive` = all groups up to the first `should_break` (only evaluated while no distance gap has occurred), replaced by `exact` if any exact result exists.
Fixed behaviour (port): groups in `skipped` are removed from **both** lists; `_filter_hash_results` really drops its skipped groups. Vectors: `testdata/identify-quicktag-match-results.json` (`sortedIds`, `limitedIds`, `expectedOriginal`, `expectedFixed`).

### 6.9 Name matching: `get_mds`, `match_names`, `check_matches` (lines 416-552)

`get_mds(ids) -> list[GenericMetadata]`:
```
ids = set(ids); relevant = {i for i in ids if i.Domain == self.domain}; all_ids = {i.ID for i in relevant}
logger.debug("Removed %d ids that are not for %s", …)
output(f"Retrieving basic {talker.name} data for {len(relevant)} results")
if hasattr(talker, "fetch_comics") and len(all_ids) > 1: mds = talker.fetch_comics(issue_ids=list(all_ids), on_rate_limit=None)   # spec 05 §7.12 (T4/SRC-22)
else: mds = [talker.fetch_comic_data(issue_id=i, on_rate_limit=None) for i in all_ids]
bad = relevant - {ID(domain, md.issue_id) for md in mds}
if bad: known_bad_ids[domain] |= bad; IDCache.add_ids(bad)            # permanent, no TTL (QT-5)
return mds
```
Set iteration order is arbitrary; it only affects output order (only `len == 1` of the match lists is used).

`match_names(tags, results: list[(Hashes, md)]) -> NameMatches`:
```
for result, md in results:
    assert md.issue_id; assert md.series; assert md.issue        # AssertionError aborts quick-tag (QT-8)
    titles_match = tags.series and utils.titles_match(tags.series, md.series, threshold=70)   # spec 02 §1.22
    issues_match = tags.issue and IssueString(tags.issue).as_string() == IssueString(md.issue).as_string()
    if titles_match and issues_match: confident.append
    elif (titles_match or issues_match) and result.distance < 6: probable.append
```
Vectors: `testdata/identify-quicktag-match-names.json` (title semantics: `testdata/utils-titles-match.json`).

`check_matches(results, tags) -> Hashes | None`:
```
if not (tags.series or tags.issue): return None
limited = limit((r for r in results if r.id not in KNOWN_BAD_IDS[domain]), self.limit)    # static set only (QT-5)
ids = {r.id: r for r in chain(*limited)}                       # last Hashes per id wins
mds = [(ids[ID(domain, md.issue_id)], md) for md in get_mds(ids)]   # KeyError if the talker returns an id that was not requested (QT-14)
m = match_names(tags, mds)
if len(m.confident_match) == 1: output(f"Found confident {result.distances} match with series name {md.series!r}"); return result
elif len(m.probable_match) == 1: output(f"Found probable {result.distances} match with series name {md.series!r}"); return result
return None
```
`{md.series!r}` = Python repr (`'Batman'`, double quotes if the name contains `'`). The `results` here are not necessarily sorted by count, so `groupby` may yield several runs with the same count (budget logic then differs from 6.5 with sorted input – keep identical in the port by using the same run-based algorithm).

### 6.10 `display_results(results, display_results, ca, tags, interactive, aggressive_filtering) -> ID | None` (lines 554-634)
```
1. if not results: return None
2. if not (tags.series or tags.issue) and not interactive and aggressive_filtering
      and len(results) == 1 and (results[0].distance < 4 or results[0].score >= 95):
       output("Found a single match < 4. Assuming it's correct"); return results[0].id
3. ids = {r.id for r in chain(*limit((r for r in results if r.id not in KNOWN_BAD_IDS[domain]), self.limit))}
4. matched = None
   if len(results) == 1: matched = check_matches(results, tags)
   if matched is None:
       matched = check_matches(display_results, tags)
       if matched is not None: return matched.id
   # a match found in the len==1 branch is NOT returned (QT-6)
5. if not interactive: return None
6. interactive list: limit(display_results minus KNOWN_BAD_IDS, self.limit) → ids_interactive {id: Hashes}
   mds_interactive = [(ids_interactive[ID(domain, md.issue_id)], md) for md in get_mds(ids_interactive)]   # another talker fetch
   interactive_only = set(ids_interactive) - ids
   items = sorted(mds_interactive, key=lambda r: r[0].key)
   output(f"\nSelect result for {ca.path.name}, page count: {ca.get_number_of_pages()} :\n", force_output=True)
   for n, (h, md) in enumerate(items, 1):
       output("{}{:2}. {:6} {!s} distance: {}({}) - {} #{} [{}] ({}/{}) - {}".format(
           " " if h.id in interactive_only else "*", n, h.id.ID, h.distances, h.distance, h.score,
           md.series or "", md.issue or "", md.publisher or "", md.month or "", md.year or "", md.title or ""), force_output=True)
   loop: i = input(f'Please select a result to tag the comic with or "q" to quit: [1-{len(results)}] ').casefold()
         if i.isdigit() and int(i) in range(1, len(results) + 1): break      # bound uses len(results), not len(items) (QT-7)
         if i.startswith("q"): output("User quit without saving metadata"); return None
   output(""); return items[int(i) - 1][0].id
```
`*` marks candidates that survived the aggressive filter. `{:2}` right-aligns the counter, `{:6}` left-aligns the ID string to width 6. `str.isdigit()` accepts characters like `"²"` for which `int()` raises `ValueError` (low).

Port (Blazor): no console prompt. Return a `QuickTagOutcome` with `Status` (`Matched`, `NeedsSelection`, `NoMatch`, `Failed` + message) and the ranked candidate list (`Hashes` + basic metadata + "survived aggressive filter" flag). In interactive mode the UI shows the candidates in the auto-tag match review dialog (spec 09 §9); the chosen ID is fetched with `fetch_comic_data`.

### 6.11 Caller contract (`cli.py` `try_quick_tag`, lines 433-459) and result handling
```
output("starting quick tag")
try:
    qt = QuickTag(config.Quick_Tag.url, str(parse_url(talker.website).host), talker, config, output)
    ct_md = qt.id_comic(ca, query_md, set(Quick_Tag.hash), Quick_Tag.exact_only,
                        Runtime_Options.interactive, Quick_Tag.aggressive_filtering, Quick_Tag.max)
    if ct_md is None or ct_md.is_empty: output("Failed to find match via quick tag"); return GenericMetadata(), False
    return ct_md, True
except Exception as e: logger.exception("Quick Tagging failed: %s", e); return GenericMetadata(), False
```
- Every failure (not an archive, corrupt cover, server down, HTTP/JSON error, `TalkerError`, `AssertionError`, `KeyError`) silently falls back to the classic identifier (§4.3). Unlike the identifier path (PR #855 / ID-B5) a corrupt cover does not abort the run here, but the reason is only logged.
- On success `online_tag` sets `match_status = good_match` and `res.md = prepare_metadata(md, qt_md, config)` (§5.1). A "probable" name match or an interactive pick is saved with the same status as an exact match – there is no low-confidence bucket for quick-tag.
- Port: map to KI-REQ-04 statuses: a quick-tag failure is recorded as a stage message (`QuickTagFailed: <reason>`) on the file result while the classic identifier continues; a failed `fetch_comic_data` for the chosen ID → `FetchFailed` (never write, cf. SRC-02). Quick-tag works on a **copy** of the search terms (KI-REQ-01, SRC-01).
- .NET: one `QuickTagService` per job (shared `HttpClient` via `IHttpClientFactory`, explicit timeout, `CancellationToken`), bad-ID set loaded once; per-file errors isolated (KI-REQ-03).

---

## 7. Cross-references to the issue tracker (`10-known-github-issues.md`)

| Ref | Relation to this spec |
|---|---|
| SRC-01 | = ID-B13 (`tag.py:61-64` mutates the caller's `md`: year cleared, leading digits stripped from the series; explains #780). Port: identification and quick-tag use a copy of the search terms (KI-REQ-01). |
| SRC-02 | = ID-B12 (failed detail fetch still writes local data + notes; `is_empty` check is dead). Port: `FetchFailed`, nothing written (KI-REQ-04). Also applies to the quick-tag pick (6.11). |
| SRC-27 | = ID-B2/ID-B3/ID-B4 (`issueidentifier.py:284-288,535-543,566-601`: one failing candidate discards all; network errors and cancel become "no match"). Port: per-candidate isolation, distinct statuses. |
| PR #855 | = ID-B5 (`_crop_border` decodes the image outside any try → `OSError` aborts the CLI run). Port: fully decode inside the guarded block, skip the page with a warning (KI-REQ-03). Quick-tag path: caught by `try_quick_tag` (6.11). |
| SRC-22 / spec 05 T4 | `fetch_comics` crash used by `get_mds` (6.9). |
| SRC-25 | per-thread SQLite connections never closed – also `IDCache` (QT-12). |
| KI-REQ-01, -03, -04, -05 | merge order / copy of search terms; per-file isolation; explicit statuses; cache TTL (bad IDs). |

---

## 8. Test data index (`docs/spec/testdata/`)

| File | Covers |
|---|---|
| `identify-ahash-pixels.json`, `identify-dhash-pixels.json`, `identify-phash-pixels.json` | §1.3–1.5 bit-exact hashes from 8-bit pixel arrays |
| `identify-fixture-hashes.json` | §1.7 hashes of real fixture images (Pillow decode + resize) |
| `identify-hamming.json` | §1.6 |
| `identify-crop-border.json` | §3.6 `_crop_border` |
| `identify-search-keys.json` | §3.5 |
| `identify-filter-series.json` | §3.8 |
| `identify-cover-match-score.json` | §3.11 |
| `identify-decision.json` | §3.4/§3.9 result decision |
| `identify-tpb.json` | §3.12 (`expectedOriginal`) |
| `identify-combine-notes.json`, `identify-prepare-metadata.json` | §5.1 |
| `identify-quicktag-hashes.json` | §6.4 (`scoreOriginal`/`scoreFixed`, `exact*`, `key`, resolved id, count>3 case) |
| `identify-quicktag-should-break.json` | §6.4 `should_break` |
| `identify-quicktag-limit.json` | §6.5 |
| `identify-quicktag-match-results.json` | §6.8 (`expectedOriginal`/`expectedFixed`) |
| `identify-quicktag-match-names.json` | §6.9 |
| `gui-dialogs-leading-numbers.json` | §4.1 leading-number regex |

---

## 9. Known bugs & fixes

Severity: high = wrong data written / whole run aborted; medium = wrong or missed match; low = cosmetic, resource or edge case. Line numbers refer to `reference/comictagger`. ID-B8 and ID-B10 are not used.

| ID | Location (file:line) | Defect | Failing scenario | Fix for the port | Severity |
|---|---|---|---|---|---|
| ID-B1 | `comictaggerlib/imagehasher.py:55-64` (+ hash methods' `except` → 0) | Undecodable data yields a 1×1 black bogus image; every hash is 0, a valid-looking value. | Two corrupt covers (or a corrupt cover vs. a server hash 0) match with distance 0. | Throw/return "no hash" for undecodable images; treat hash 0 from a failed decode as missing. | medium |
| ID-B2 | `issueidentifier.py:137-143, 281-300` (SRC-27) | `ImageHasher(data=b"")` raises `OSError`; a 404/non-image alternate cover (`data == b""`) aborts scoring. | One issue with a broken alternate-cover URL → caught in `_match_covers` → all candidates discarded. | Skip the single URL with a warning; score the rest. | high |
| ID-B3 | `issueidentifier.py:535-543` (SRC-27) | `except Exception: return []` around scoring swallows cancel and network errors. | User cancels during a download, or network drops → "no match" instead of `Cancelled`/error status. | Let cancellation propagate (`OperationCanceledException`); per-candidate error isolation; distinct statuses (KI-REQ-04). | high |
| ID-B4 | `issueidentifier.py:566-606` (SRC-27) | `TalkerError` during series search / issue fetch → `[]`. | Rate limit or API outage reported as "no match"; file goes to the no-match bucket. | Map to `RateLimited`/`FetchFailed`. | medium |
| ID-B5 | `issueidentifier.py:244-248` (PR #855) | `_crop_border` calls `im.convert("RGB")` outside any try; lazy `Image.open` defers decoding to here. | Truncated cover JPEG → `OSError` escapes `identify` and aborts the whole CLI batch. | Decode fully inside the guarded block; skip the image with a warning (KI-REQ-03). | high |
| ID-B6 | `issueidentifier.py:701-716` | `self.image_hasher` is chosen from the first issue with a typed hash and never reset. | Same `IssueIdentifier` reused for a second file whose candidates carry no typed hash → local hashes computed with the wrong algorithm (phash vs. ahash URL hashes) → bad distances. | Select the hash kind per comparison (per candidate hash kind), no instance state. | medium |
| ID-B7 | `issueidentifier.py:627-668` | `_comic_is_tpb` format list treats single-issue formats (`annual`, `one shot`, `giant size`, `king size`, `special`, `point 1`, `year one`, `directors cut`, `anthology`) as TPB (confidence: medium – intent of the list unclear). | Local file with format "Annual" vs. regular CV candidates → all removed → fallback to the unfiltered list; if a candidate titled "TPB" exists it alone is kept → wrong match. | Recommended corrected list: `tpb`, `trade paper back`, `trade paperback`, `hardcover`, `hard-cover`, `box set`, `box-set`; keep the title and >100-pages rules. Keep `expectedOriginal` vectors for regression; add fixed vectors when adopted. | low |
| ID-B9 | `issueidentifier.py:224, 757-766` | When the pared list has ≤ 5 entries, `full` is the **unpared** list; `identify` returns it for `multiple_good_matches`. | Multiple-match dialog shows dozens of candidates with terrible distances. | Return the pared list (optionally plus "show more"). | low |
| ID-B11 | `issueidentifier.py:412-418` | With empty `md.pages`, `get_archive_page_index(i)` returns 0 → "extra" pages are the cover again. | Archive without page metadata: pages 1-2 never compared; cover hashed 3 times. | Use archive page index `i` directly when no page list exists. | low |
| ID-B12 | `tag.py:105-119` + `md.py:36-37` (SRC-02) | `prepare_metadata` always adds notes, so `ct_md.is_empty` is never true; the fetch-failure branch is dead. | Detail fetch fails → file written with local data + "Tagged with" note; with `clear_tags` the existing tags are wiped. | Check fetch failure before `prepare_metadata`; status `FetchFailed`; write nothing. | high |
| ID-B13 | `tag.py:61-64` (SRC-01, #780) | Mutates the caller's `md` (`year = None`, leading digits stripped from `series`). | `use_year_when_identifying=False` → saved file loses its year; "100 Bullets" saved as " Bullets". | Work on a copy of the search terms (KI-REQ-01). | high |
| ID-B14 | `cli.py:502-512` | `assume_issue_one` sets `query_md.issue = "1"` but `identify_comic` is called with the original `md`. | File without issue number, `assume_issue_one=True` → setting has no effect in the CLI. | Pass the prepared search terms. | medium |
| ID-B15 | `tag.py:122-124` | Saved low-confidence match (`save_on_low_confidence=True`) keeps `match_status = None`. | Summary/UI cannot tell a saved low-confidence match from a good one. | Set `low_confidence_match` (status `LowConfidence` saved). | low |
| ID-B16 | `comicapi/utils.py:294` (`combine_notes`) | Everything after the last "Tagged with ComicTagger" marker is dropped. | User note after the tagging note is lost on every re-tag. | Replace only the marker line (algorithm in §5.1, `expectedFixed`). | medium |
| QT-1 | `quick_tag.py:139` | Filler for missing hash kinds is `(64 - 9) // 64` = 0 instead of 55/64. | Any 1- or 2-hash group scores ≤ 73; a 2-hash exact match can never be `exact`. | Use 55/64 (int score 85); vectors `scoreFixed`/`exactFixed`. | medium |
| QT-2 | `quick_tag.py:98-104, 141` | De-dupe key includes the hash value; several stored covers of one kind give count > 3 → `modifier_scoring[4]` `KeyError`. | Server returns two phash hits for one ID → quick-tag aborts (caught, falls back). | Keep the best (min distance) hit per kind before scoring. | medium |
| QT-3 | `quick_tag.py:441-463` | `_filter_hash_results` computes skipped groups but returns all groups. | Far worse hits are never filtered; only a log line. | Drop skipped groups (`expectedFixed`). | low |
| QT-4 | `quick_tag.py:477-489` | `_filter_hashes` appends skipped groups to `groups` and (unless `aggressive_skip`) to `aggressive_groups`; once a gap occurs `should_break` is never evaluated. | Distance gap > 3 → worse candidates still offered/name-matched (may produce a wrong single "probable" match). | Exclude skipped groups from both lists (`expectedFixed`). | medium |
| QT-5 | `quick_tag.py:320-324, 433-438, 535, 576, 592` | Persisted bad IDs (`self.known_bad_ids`) are never used for filtering (static `KNOWN_BAD_IDS` only); IDs are stored permanently even when absence was transient. | Deleted CV issue re-fetched on every run; a transient partial response blacklists valid IDs forever (only matters once the first bug is fixed). | Filter with the merged set; store with timestamp and TTL; allow clearing. | low |
| QT-6 | `quick_tag.py:582-589` | Match found by `check_matches(results)` for a single aggressive result is not returned. | One aggressive result whose name matches but no single confident/probable match among `display_results` → non-interactive returns None (falls back to classic identifier); interactive prompts needlessly. | `if matched is not None: return matched.id` after the first check too. | medium |
| QT-7 | `quick_tag.py:625-634` | Prompt range uses `len(results)` (aggressive list) but indexes `items` (display list). | 1 aggressive result, 10 displayed → only item 1 selectable; more aggressive than displayed (exact list) → `IndexError`. | Range over `items`; in the port selection comes from the UI list. | low |
| QT-8 | `quick_tag.py:516-518` | `assert md.series/issue/issue_id` per candidate. | One CV candidate without issue number → `AssertionError` aborts quick-tag for the file. Under `python -O` asserts vanish and `IssueString(None)` is used. | Skip incomplete candidates with a debug log. | medium |
| QT-9 | `quick_tag.py:395-404` | No HTTP timeout; `urljoin(url, "/match_cover_hash")` drops any base path of the configured URL. | Hanging hash server blocks the batch forever; server hosted under `https://host/hasher/` is unreachable. | `HttpClient` timeout + cancellation; join as relative `match_cover_hash` against a base URL ending in `/` (document the change). | medium |
| QT-12 | `quick_tag.py:206-214, 320` | New `IDCache` + SQLite connection per file/thread, never closed (SRC-25 family). | Large batch leaks file handles/connections. | One service per job, short-lived connections. | low |
| QT-13 | `quick_tag.py:111-115` | Last matching equivalent ID wins. | Server lists two equivalent IDs in the talker domain → arbitrary choice. | Prefer the first (or the one with most hashes) deterministically; log ambiguity. | low (confidence: low that this occurs) |
| QT-14 | `quick_tag.py:539, 596` | `ids[ID(domain, md.issue_id)]` assumes the talker returns exactly the requested IDs in identical string form. | Talker returns a redirected/normalized issue id → `KeyError` → quick-tag aborted (confidence: low). | Look up with `TryGetValue`, skip unknown. | low |

