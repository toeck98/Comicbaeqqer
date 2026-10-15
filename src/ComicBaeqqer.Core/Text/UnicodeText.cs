using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Unicode normalisation helpers (module core-metadata). All functions are pure, culture-invariant and thread-safe.
/// </summary>
public static class UnicodeText
{
    private static readonly Lazy<FrozenDictionary<int, string>> FoldMap = new(BuildFoldMap);

    // Latin letters without a canonical decomposition that search should treat as their ASCII look-alikes (#318).
    private static readonly FrozenDictionary<int, string> SearchTransliteration = new Dictionary<int, string>
    {
        ['æ'] = "ae", ['œ'] = "oe", ['ø'] = "o", ['ł'] = "l", ['đ'] = "d", ['ð'] = "d",
        ['þ'] = "th", ['ħ'] = "h", ['ı'] = "i", ['ŧ'] = "t", ['ŋ'] = "n", ['ĸ'] = "k",
        ['ẞ'] = "ss", ['ß'] = "ss", ['ƀ'] = "b", ['ƶ'] = "z", ['ƒ'] = "f",
    }.ToFrozenDictionary();

    private static FrozenDictionary<int, string> BuildFoldMap()
    {
        var map = new Dictionary<int, string>(1600);
        foreach (var entry in CaseFoldData.Table.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = entry.IndexOf('=');
            var cp = int.Parse(entry.AsSpan(0, eq), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            foreach (var part in entry[(eq + 1)..].Split(','))
            {
                sb.Append(char.ConvertFromUtf32(int.Parse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }

            map[cp] = sb.ToString();
        }

        return map.ToFrozenDictionary();
    }

    /// <summary>
    /// Full Unicode case folding (CaseFolding.txt status C + F) per code point - Python <c>str.casefold()</c>.
    /// NOT <c>ToLowerInvariant</c>: sharp s folds to "ss", final sigma folds to sigma, the "fi" ligature stays (needs NFKD first), Cherokee small letters fold to capitals.
    /// Table generated from the reference implementation (<see cref="CaseFoldData"/>). Lone surrogates pass through unchanged. Vectors: utils-casefold.json.
    /// </summary>
    public static string CaseFold(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? "";
        }

        var map = FoldMap.Value;
        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var len = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
            var code = len == 2 ? char.ConvertToUtf32(c, value[i + 1]) : c;
            if (map.TryGetValue(code, out var folded))
            {
                sb ??= new StringBuilder(value.Length + 8).Append(value, 0, i);
                sb.Append(folded);
            }
            else
            {
                sb?.Append(value, i, len);
            }

            i += len - 1;
        }

        return sb?.ToString() ?? value;
    }

    /// <summary>
    /// <c>CaseFold(value.Normalize(FormKD))</c> - Python <c>norm_fold</c>. De-dup key of credits and list merges
    /// ("Straße"=="STRASSE", "ﬁre"=="fire", composed/decomposed "Café" equal, "Søren"!="Soren").
    /// </summary>
    public static string NormFold(string value) =>
        string.IsNullOrEmpty(value) ? value ?? "" : CaseFold(SafeNormalize(value, NormalizationForm.FormKD));

    /// <summary>
    /// One normalisation for search queries and comparisons (KI-REQ-09, #318): NFKD, case fold, remove Mn marks,
    /// transliterate Latin special letters/ligatures without decomposition (æ->ae, ø->o, ł->l, đ->d, œ->oe, ß->ss),
    /// apostrophes are dropped ("don't" -> "dont"), every other run of non-letters/non-digits becomes one space, trimmed.
    /// Non-Latin scripts (CJK, Cyrillic, Greek) are kept (letters stay letters).
    /// </summary>
    public static string NormalizeForSearch(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var s = CaseFold(SafeNormalize(value, NormalizationForm.FormKD));
        s = SafeNormalize(s, NormalizationForm.FormKD);
        var sb = new StringBuilder(s.Length);
        var pendingSpace = false;
        foreach (var rune in s.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            if (cat == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (rune.Value is '\'' or 0x2019 or 0x2018 or 0x02BC or 0x0060 or 0x00B4)
            {
                continue;
            }

            if (SearchTransliteration.TryGetValue(rune.Value, out var tr))
            {
                Flush();
                sb.Append(tr);
            }
            else if (Rune.IsLetterOrDigit(rune)
                     || cat is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.SpacingCombiningMark)
            {
                Flush();
                sb.Append(rune.ToString());
            }
            else
            {
                pendingSpace = true;
            }
        }

        return sb.ToString();

        void Flush()
        {
            if (pendingSpace && sb.Length > 0)
            {
                sb.Append(' ');
            }

            pendingSpace = false;
        }
    }

    /// <summary>
    /// Removes characters that are not allowed in XML 1.0 (control chars except TAB/LF/CR, lone surrogates, U+FFFE/U+FFFF)
    /// - used before writing ComicInfo (B-26). Valid surrogate pairs are kept.
    /// </summary>
    public static string RemoveInvalidXmlChars(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? "";
        }

        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var keep = true;
            var len = 1;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    len = 2;
                }
                else
                {
                    keep = false;
                }
            }
            else if (char.IsLowSurrogate(c) || (c < 0x20 && c is not ('\t' or '\n' or '\r')) || c is '￾' or '￿')
            {
                keep = false;
            }

            if (keep)
            {
                sb?.Append(value, i, len);
            }
            else
            {
                sb ??= new StringBuilder(value.Length).Append(value, 0, i);
            }

            i += len - 1;
        }

        return sb?.ToString() ?? value;
    }

    /// <summary>
    /// Python <c>str.title()</c> (first cased letter of every run of cased letters in title case, the rest lower case, incl. final sigma)
    /// with the port fix that a letter following an apostrophe which itself follows a letter is lower-cased
    /// ("inker's" -> "Inker's", "co-writer" -> "Co-Writer", "3d artist" -> "3D Artist"). Spec 05 §7.14, T24.
    /// Vectors: talker-cv-role-titlecase.json (<c>expected_roles_port</c>).
    /// </summary>
    public static string PyTitle(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? "";
        }

        var runes = value.EnumerateRunes().ToArray();
        var sb = new StringBuilder(value.Length);
        var prevCased = false;
        var afterLetterApostrophe = false;
        for (var i = 0; i < runes.Length; i++)
        {
            var r = runes[i];
            if (IsCased(r))
            {
                if (prevCased || afterLetterApostrophe)
                {
                    if (r.Value == 0x03A3)
                    {
                        // Final sigma: preceded by a cased letter, not followed by one.
                        var nextCased = i + 1 < runes.Length && IsCased(runes[i + 1]);
                        sb.Append(prevCased && !nextCased ? 'ς' : 'σ');
                    }
                    else
                    {
                        sb.Append(Rune.ToLowerInvariant(r).ToString());
                    }
                }
                else
                {
                    sb.Append(r.Value == 0x00DF ? "Ss" : ToTitle(r));
                }

                prevCased = true;
                afterLetterApostrophe = false;
            }
            else
            {
                afterLetterApostrophe = prevCased && r.Value is '\'' or 0x2019;
                prevCased = false;
                sb.Append(r.ToString());
            }
        }

        return sb.ToString();
    }

    private static bool IsCased(Rune r) =>
        Rune.GetUnicodeCategory(r) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;

    private static string ToTitle(Rune r) => r.Value switch
    {
        // Digraph letters have dedicated title case forms.
        0x01C4 or 0x01C5 or 0x01C6 => "ǅ",
        0x01C7 or 0x01C8 or 0x01C9 => "ǈ",
        0x01CA or 0x01CB or 0x01CC => "ǋ",
        0x01F1 or 0x01F2 or 0x01F3 => "ǲ",
        _ => Rune.ToUpperInvariant(r).ToString(),
    };

    /// <summary>Normalizes; lone surrogates (which make <c>string.Normalize</c> throw) are replaced by U+FFFD first.</summary>
    private static string SafeNormalize(string value, NormalizationForm form)
    {
        try
        {
            return value.Normalize(form);
        }
        catch (ArgumentException)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var r in value.EnumerateRunes())
            {
                sb.Append(r.ToString());
            }

            return sb.ToString().Normalize(form);
        }
    }
}
