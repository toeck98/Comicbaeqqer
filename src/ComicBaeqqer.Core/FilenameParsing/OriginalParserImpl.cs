using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>Implementation of the original regex/heuristic parser (spec 04 section 2). Stateless (FN-18).</summary>
internal static class OriginalParserImpl
{
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string VolumeRegex = @"v(?:|ol|olume)\.?\s?";
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250); // R3: a single timeout aborts the whole parse; keep each call well below 1 s (KI-REQ-08)

    private static readonly Regex DoubleDash = new("--.*", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex DoubleUnderscore = new("__.*", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex BracketedPageRange = new(@"\[__\d+__\]", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Parens = new(@"\(.*?\)", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex SquareBrackets = new(@"\[.*?\]", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex OfNumber = new(@"of \d+", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex VolumeNumber = new(VolumeRegex + @"(\d+)", Ci, Timeout);
    private static readonly Regex Words = new(@"\S+", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex HashIssue = new(@"^#-?((\d*\.\d+|\d+)(\w*))", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex PlainIssue = new(@"^-?((\d*\.\d+|\d+)(\w*))", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex HashAnything = new(@"^#\S*[\p{L}\p{N}]", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex SeriesVolume = new(@"(.+)" + VolumeRegex + @"(\d+)", Ci, Timeout);
    private static readonly Regex LastWordYear = new(@"(\()(\d{4})(-(\d{4}|)|)(\))", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex TrailingVolumeWord = new(@"\s+v(|ol|olume)$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex YearRegex = new(@"(\(\d{4}\))|(--\d{4}--)", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex NonDigit = new(@"\D", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex IssueCount = new(@"\s\(?of\s(\d+)[ )]", Ci, Timeout);

    private static readonly string[] OneShotWords = ["tpb", "os", "one-shot", "ogn", "gn"];

    public static FilenameInfo Parse(string fileName)
    {
        try
        {
            return ParseCore(fileName ?? "");
        }
        catch (RegexMatchTimeoutException)
        {
            return new FilenameInfo();
        }
    }

    public static string FixSpaces(string text, bool removeDashes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c == '_' || (removeDashes && c == '-') ? ' ' : c);
        }

        return sb.ToString();
    }

    private static FilenameInfo ParseCore(string input)
    {
        var filename = Path.GetFileName(input);
        filename = PySplitExt(filename).Root;
        filename = Unquote(filename);
        if (CountOf(filename, "_28") > 1 && CountOf(filename, "_29") > 1)
        {
            filename = filename.Replace("_28", "(", StringComparison.Ordinal).Replace("_29", ")", StringComparison.Ordinal);
        }

        var (issue, issueStart, issueEnd, parsedVolume) = GetIssueNumber(filename);
        var (series, volume) = GetSeriesName(filename, issueStart, parsedVolume);
        if (issue == "")
        {
            issue = volume;
        }

        if (issueEnd == 0)
        {
            issueEnd = series.Length;
        }

        var year = GetYear(filename, issueEnd);
        var count = GetIssueCount(filename, issueEnd);
        var remainder = GetRemainder(filename, year, count, volume, issueEnd);
        if (volume != "")
        {
            volume = new IssueString(volume).AsString();
        }

        if (issue != "")
        {
            issue = new IssueString(issue).AsString();
        }

        return new FilenameInfo
        {
            Series = series,
            Issue = issue,
            IssueCount = count,
            Volume = volume,
            Year = year,
            Remainder = remainder,
        };
    }

    private static string Blank(Regex regex, string text) => regex.Replace(text, m => new string(' ', m.Length));

    private static string Tail(string s, int index) => index >= s.Length ? "" : s[Math.Max(index, 0)..];

    private static int CountOf(string s, string sub)
    {
        var n = 0;
        var i = 0;
        while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0)
        {
            n++;
            i += sub.Length;
        }

        return n;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        if (oldValue.Length == 0)
        {
            return text;
        }

        var i = text.IndexOf(oldValue, StringComparison.Ordinal);
        return i < 0 ? text : string.Concat(text.AsSpan(0, i), newValue, text.AsSpan(i + oldValue.Length));
    }

    /// <summary>Python <c>os.path.splitext</c> for a base name (spec 04 2.10).</summary>
    internal static (string Root, string Ext) PySplitExt(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            return (name, "");
        }

        for (var i = 0; i < dot; i++)
        {
            if (name[i] != '.')
            {
                return (name[..dot], name[dot..]);
            }
        }

        return (name, "");
    }

    /// <summary>Python <c>urllib.parse.unquote</c> (UTF-8, errors replace, '+' untouched).</summary>
    internal static string Unquote(string s)
    {
        if (!s.Contains('%', StringComparison.Ordinal))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        var bytes = new List<byte>();
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == '%' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
            {
                bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16));
                i += 3;
                continue;
            }

            FlushBytes(sb, bytes);
            sb.Append(s[i]);
            i++;
        }

        FlushBytes(sb, bytes);
        return sb.ToString();
    }

    private static void FlushBytes(StringBuilder sb, List<byte> bytes)
    {
        if (bytes.Count == 0)
        {
            return;
        }

        sb.Append(new UTF8Encoding(false, false).GetString([.. bytes]));
        bytes.Clear();
    }

    private static (string Issue, int Start, int End, string Volume) GetIssueNumber(string filename)
    {
        var volume = "";
        if (filename.Contains("--", StringComparison.Ordinal))
        {
            filename = Blank(DoubleDash, filename);
        }
        else if (filename.Contains("__", StringComparison.Ordinal) && !BracketedPageRange.IsMatch(filename))
        {
            filename = Blank(DoubleUnderscore, filename);
        }

        filename = filename.Replace('+', ' ');
        filename = Blank(Parens, filename);
        filename = Blank(SquareBrackets, filename);
        filename = FixSpaces(filename, true);
        filename = Blank(OfNumber, filename);
        var vm = VolumeNumber.Match(filename);
        if (vm.Success)
        {
            volume = vm.Groups[1].Value;
        }

        var wordList = Words.Matches(filename).Select(m => (Text: m.Value, Start: m.Index, End: m.Index + m.Length)).ToList();
        if (wordList.Count == 0)
        {
            // FN-03: nothing left after blanking.
            return ("", 0, 0, volume);
        }

        if (wordList.Count == 1)
        {
            var only = wordList[0];
            var one = "";
            if (only.Text.EnumerateRunes().Any(r => Rune.IsNumber(r)))
            {
                one = only.Text.StartsWith('#') ? only.Text[1..] : only.Text;
            }

            return (one, only.Start, only.End, volume);
        }

        wordList.RemoveAt(0);
        (string Text, int Start, int End) w = ("", 0, 0);
        var found = false;
        for (var i = wordList.Count - 1; i >= 0; i--)
        {
            if (HashIssue.IsMatch(wordList[i].Text))
            {
                w = wordList[i];
                found = true;
                break;
            }
        }

        if (!found)
        {
            w = wordList[^1];
            found = PlainIssue.IsMatch(w.Text);
        }

        if (!found)
        {
            for (var i = wordList.Count - 1; i >= 0; i--)
            {
                // FN-04: a rule-3 word must contain a letter or digit.
                if (HashAnything.IsMatch(wordList[i].Text))
                {
                    w = wordList[i];
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            return ("", 0, 0, volume);
        }

        var issue = w.Text;
        if (issue[0] == '#')
        {
            issue = issue[1..];
        }

        return (issue, w.Start, w.End, volume);
    }

    private static (string Series, string Volume) GetSeriesName(string filename, int issueStart, string parsedVolume)
    {
        filename = issueStart != 0 ? filename[..Math.Min(issueStart, filename.Length)] : filename.TrimStart('#');
        if (filename.Contains("--", StringComparison.Ordinal))
        {
            filename = Blank(DoubleDash, filename);
        }
        else if (filename.Contains("__", StringComparison.Ordinal))
        {
            filename = Blank(DoubleUnderscore, filename);
        }

        filename = filename.Replace('+', ' ');
        var series = FixSpaces(filename, false);
        var volume = "";
        var split = series.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lastWord = split.Length > 0 ? split[^1] : "";
        series = Parens.Replace(series, "");
        var m = SeriesVolume.Match(series);
        if (m.Success)
        {
            series = m.Groups[1].Value;
            volume = m.Groups[2].Value;
        }

        if (parsedVolume != "")
        {
            volume = parsedVolume;
        }

        if (volume == "")
        {
            var ym = LastWordYear.Match(lastWord);
            if (ym.Success)
            {
                volume = ym.Groups[2].Value;
            }
        }

        series = series.Trim();
        if (issueStart == 0)
        {
            split = series.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (split.Length > 0 && OneShotWords.Contains(split[^1].ToLowerInvariant()))
            {
                var idx = series.LastIndexOf(' ');
                series = idx < 0 ? "" : series[..idx];
            }
        }

        if (volume != "")
        {
            series = TrailingVolumeWord.Replace(series, "");
        }

        return (series.Trim().Trim('-', '_', '.').Trim(), volume.Trim());
    }

    private static string GetYear(string filename, int issueEnd)
    {
        var m = YearRegex.Match(Tail(filename, issueEnd));
        return m.Success ? NonDigit.Replace(m.Value, "") : "";
    }

    private static string GetIssueCount(string filename, int issueEnd)
    {
        var tmp = FixSpaces(Tail(filename, issueEnd), true);
        var m = IssueCount.Match(tmp);
        return m.Success ? m.Groups[1].Value.TrimStart('0') : "";
    }

    private static string GetRemainder(string filename, string year, string count, string volume, int issueEnd)
    {
        string remainder;
        int idx;
        if ((idx = filename.IndexOf("--", StringComparison.Ordinal)) >= 0)
        {
            remainder = filename[(idx + 2)..];
        }
        else if ((idx = filename.IndexOf("__", StringComparison.Ordinal)) >= 0)
        {
            remainder = filename[(idx + 2)..];
        }
        else if (issueEnd != 0)
        {
            remainder = Tail(filename, issueEnd);
        }
        else
        {
            remainder = "";
        }

        remainder = FixSpaces(remainder, false);
        if (volume != "")
        {
            var re = new Regex(@"(.+)(v(?:|ol|olume)\.?\s?)" + Regex.Escape(volume), Ci, Timeout);
            remainder = re.Replace(remainder, "", 1);
        }

        if (year != "")
        {
            remainder = ReplaceFirst(remainder, year, "");
        }

        if (count != "")
        {
            remainder = ReplaceFirst(remainder, "of " + count, "");
        }

        remainder = remainder.Replace("()", "", StringComparison.Ordinal);
        remainder = remainder.Replace("  ", " ", StringComparison.Ordinal);
        return remainder.Trim();
    }
}
