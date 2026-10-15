using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using T = ComicBaeqqer.Core.FilenameParsing.LexItemType;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>
/// Port of the token state machine of <c>comicapi/filenameparser.py</c> (spec 04 §3). One instance per parse, no shared
/// state (FN-15). Items are compared by reference (spec 04 §3.3). Fixes: FN-02 (two fields), FN-05 (skip + "N of M",
/// global step guard), FN-06 (safe integer conversion), FN-08 (Calendar consumes only a Space), FN-09 (clamp negative
/// depth once), FN-14 (typo). FN-07, FN-12, FN-13 are reproduced as in the reference (documented in the unit tests).
/// </summary>
internal sealed class ComplicatedParserImpl
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private static readonly Regex EmptyBrackets = new(@"[\[{(]+[\]})]+", RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Dictionary<char, string> Protofolius = new()
    {
        ['B'] = "biography/best of",
        ['C'] = "compact edition",
        ['E'] = "entertainment/puzzle edition",
        ['F'] = "family book edition", // FN-14: the reference spells it "familiy"
        ['J'] = "jubileum (anniversary) edition",
        ['P'] = "pocket edition",
        ['N'] = "newly brought out/restyled edition",
        ['O'] = "old editions (or oblong format)",
        ['S'] = "special edition",
        ['X'] = "X-rated edition",
    };

    private readonly IList<LexItem> _input;
    private readonly LexItem _eof = new(T.EOF, -1, "");
    private readonly bool _firstIsAlt;
    private readonly bool _removePublisher;
    private readonly bool _protofolius;
    private readonly List<T> _removeFromRemainder = [];
    private readonly long _stepLimit;

    private int _pos = -1;
    private bool _firstItem = true;
    private bool _skip;
    private bool _alt;
    private int? _issueNumberTokenIndex;
    private int? _issueNumberCharPos;
    private bool _issueNumberAtIsChar;
    private bool _issueNumberMarked;
    private bool _issueNumberPassed;
    private int _inSomething;
    private int _inBrace;
    private int _inSBrace;
    private int _inParen;
    private int _bracketCountTotal;
    private readonly List<(bool LikelyYear, bool LikelyIssue, LexItem Item)> _yearCandidates = [];
    private readonly List<List<LexItem>> _series = [];
    private List<LexItem> _seriesParts = [];
    private List<LexItem> _titleParts = [];
    private readonly List<LexItem> _usedItems = [];
    private readonly List<LexItem> _irrelevant = [];
    private readonly List<LexItem> _operatorRejected = [];
    private readonly List<LexItem> _publisherRemoved = [];

    private ComplicatedParserImpl(IList<LexItem> input, FilenameParserOptions options, bool firstIsAlt)
    {
        _input = input;
        _firstIsAlt = firstIsAlt;
        _removePublisher = options.RemovePublisher;
        _protofolius = options.ProtofoliusIssueNumberScheme;
        if (options.RemoveC2C)
        {
            _removeFromRemainder.Add(T.C2C);
        }

        if (options.RemoveFcbd)
        {
            _removeFromRemainder.Add(T.FCBD);
        }

        LexItem? error = null;
        for (var i = 0; i < input.Count; i++)
        {
            var item = input[i];
            if (item.Type == T.IssueNumber)
            {
                _issueNumberTokenIndex = i;
                _issueNumberAtIsChar = false;
                _issueNumberMarked = true;
            }

            if (item.Type == T.Error)
            {
                error = item;
            }
        }

        if (error is not null)
        {
            input.Remove(error);
            Error = error.Value;
        }

        _stepLimit = 16L * (input.Count + 1);
    }

    private delegate StateFn? StateFn();

    private LexItem? CurrentItem => _pos >= 0 && _pos < _input.Count ? _input[_pos] : null;

    private string? Error { get; }

    private FilenameInfo Info { get; } = new();

    /// <summary>What the Python <c>issue_number_at</c> would hold (FN-02): a token index first, a character position later.</summary>
    private int? IssueNumberAt => _issueNumberAtIsChar ? _issueNumberCharPos : _issueNumberTokenIndex;

    /// <summary>Runs the parser (mutates <paramref name="tokens"/> like Python). Throws FilenameParseException on the step guard.</summary>
    public static FilenameParseResult Run(IList<LexItem> tokens, FilenameParserOptions options, bool firstIsAlt)
    {
        var p = new ComplicatedParserImpl(tokens, options, firstIsAlt);
        p.RunStates();
        return new FilenameParseResult(p.Info, p.Error);
    }

    private static string LStrip0(string s) => s.TrimStart('0');

    private static string Fold(string s) => UnicodeText.CaseFold(s);

    private static bool IsBracketSpace(T t) => t is T.Space or T.LeftBrace or T.LeftParen or T.LeftSBrace;

    private static string JoinTitle(List<LexItem> lst)
    {
        var title = new StringBuilder();
        for (var i = 0; i < lst.Count; i++)
        {
            var item = lst[i];
            if (i + 1 == lst.Count && item.Value == ",")
            {
                continue;
            }

            title.Append(item.Value);
            if (item.Type == T.Operator || i == lst.Count - 1)
            {
                continue;
            }

            if (item.Type is T.Honorific or T.Text && lst[i + 1].Type == T.Dot)
            {
                continue;
            }

            if (item.NoSpace)
            {
                continue;
            }

            if (lst[i + 1].Type is T.Operator or T.Symbol && lst[i + 1].Value != "&")
            {
                continue;
            }

            title.Append(' ');
        }

        return title.ToString();
    }

    private static (List<LexItem> Series, List<LexItem> Title) SplitSeries(List<List<LexItem>> items)
    {
        var seriesParts = new List<List<LexItem>>();
        var titleParts = new List<List<LexItem>>();
        var current = seriesParts;
        if (items.Count > 1)
        {
            for (var i = 0; i < items.Count; i++)
            {
                var s = items[i];
                if (i == items.Count - 1)
                {
                    current = titleParts;
                }

                if (s.Count > 0)
                {
                    current.Add(s);
                    if (s[^1].Type == T.Operator)
                    {
                        s[^1].Value += " ";
                    }
                    else
                    {
                        current = titleParts;
                    }
                }
            }
        }
        else if (items.Count == 1)
        {
            seriesParts.AddRange(items);
        }

        var series = seriesParts.SelectMany(x => x).ToList();
        var title = titleParts.SelectMany(x => x).ToList();
        if (series.Count > 0 && series[^1].Type == T.Operator)
        {
            series.RemoveAt(series.Count - 1);
        }

        return (series, title);
    }

    private static void RemoveByReference(List<LexItem> list, LexItem item)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item))
            {
                list.RemoveAt(i);
                return;
            }
        }
    }

    private static bool ContainsReference(List<LexItem> list, LexItem item)
    {
        foreach (var x in list)
        {
            if (ReferenceEquals(x, item))
            {
                return true;
            }
        }

        return false;
    }

    private void RunStates()
    {
        StateFn? state = ParseMain;
        long steps = 0;
        while (state is not null)
        {
            if (++steps > _stepLimit)
            {
                throw new FilenameParseException("Filename parser step budget exceeded (FN-05)");
            }

            state = state();
        }
    }

    // ---- primitives (spec 04 §3.5) ----
    private LexItem Get()
    {
        if (_pos >= _input.Count - 1)
        {
            _pos++;
            return _eof;
        }

        _pos++;
        return _input[_pos];
    }

    private LexItem Peek(int length = 1) => _pos + length >= _input.Count || _pos + length < 0 ? _eof : _input[_pos + length];

    private LexItem PeekBack(int length = 1) => _pos - length < 0 || _pos - length >= _input.Count ? _eof : _input[_pos - length];

    private void Backup() => _pos--;

    private StateFn ParseSeriesState(LexItem? i) => () => ParseSeries(i);

    // ---- parse (spec 04 §3.6) ----
    private StateFn? ParseMain()
    {
        var item = Get();
        if (item.Type == T.EOF)
        {
            return ParseFinish;
        }

        switch (item.Type)
        {
            case T.Number:
            {
                var next = HandleNumber(item);
                if (next is not null)
                {
                    return next;
                }

                break;
            }

            case T.IssueNumber:
                _firstItem = false;
                _issueNumberPassed = true;
                return ParseIssueNumber;

            case T.FCBD:
                Info.Fcbd = true;
                break;

            case T.C2C:
                Info.C2C = true;
                _skip = true;
                break;

            case T.ArchiveType:
                Info.Archive = Fold(item.Value);
                if (PeekBack().Type == T.Dot)
                {
                    _usedItems.Add(PeekBack());
                }

                _usedItems.Add(item);
                break;

            case T.Publisher:
                Info.Publisher = item.Value;
                _usedItems.Add(item);
                if (_firstItem)
                {
                    _firstItem = false;
                    if (_inSomething == 0)
                    {
                        return ParseSeriesState(item);
                    }
                }

                _publisherRemoved.Add(item);
                if (_inSomething == 0)
                {
                    return ParseSeriesState(item);
                }

                break;

            case T.ComicType:
            {
                var next = HandleComicType(item);
                if (next is not null)
                {
                    return next;
                }

                break;
            }

            case T.Text or T.Honorific:
                _firstItem = false;
                if (_inSomething == 0 && !_skip)
                {
                    Backup();
                    return ParseSeriesState(null);
                }

                break;

            case T.InfoSpecifier:
                _firstItem = false;
                return ParseInfoSpecifier;

            case T.Operator:
                if (_inSomething == 0)
                {
                    _irrelevant.Add(item);
                }

                break;

            case T.Calendar:
            {
                var next = HandleCalendar(item);
                if (next is not null)
                {
                    return next;
                }

                break;
            }

            case T.Skip:
                _skip = true;
                break;

            case T.LeftParen:
                _inParen++;
                _inSomething++;
                _bracketCountTotal++;
                break;
            case T.LeftBrace:
                _inBrace++;
                _inSomething++;
                _bracketCountTotal++;
                break;
            case T.LeftSBrace:
                _inSBrace++;
                _inSomething++;
                _bracketCountTotal++;
                break;
            case T.RightParen:
                _inParen--;
                _inSomething--;
                break;
            case T.RightBrace:
                _inBrace--;
                _inSomething--;
                break;
            case T.RightSBrace:
                _inSBrace--;
                _inSomething--;
                break;
        }

        // common tail
        _firstItem = false;
        if (_inParen < 0)
        {
            // FN-09: apply the negative depth once instead of on every later token.
            _inSomething += -_inParen;
            _inParen = 0;
        }

        if (_inBrace < 0)
        {
            _inSomething += -_inBrace;
            _inBrace = 0;
        }

        if (_inSBrace < 0)
        {
            _inSomething += -_inSBrace;
            _inSBrace = 0;
        }

        if (_bracketCountTotal >= 3)
        {
            _skip = true;
        }

        return ParseMain;
    }

    /// <summary>Number branch; returns a state to return from Parse or null to fall through to the common tail.</summary>
    private StateFn? HandleNumber(LexItem item)
    {
        var likelyYear = false;
        var likelyIssue = true;
        if (_firstItem && _firstIsAlt)
        {
            _alt = true;
            _firstItem = false;
            return ParseIssueNumber;
        }

        if (LStrip0(item.Value).Length < 4)
        {
            if (Peek().Type != T.Operator && PeekBack().Type != T.Operator)
            {
                if (item.Value[0] != '\'' && IssueNumberAt is null && _series.Count > 0)
                {
                    return ParseIssueNumber;
                }
            }
            else
            {
                _operatorRejected.Add(item);
            }
        }

        if (_inSomething > 0)
        {
            if (item.Value[0] == '\'' && item.Value.Length == 5 && NumberWords.IsNumeric(item.Value[1..]))
            {
                item.Value = item.Value[1..];
            }

            likelyYear = LStrip0(item.Value).Length == 4;
            likelyIssue = !likelyYear;
        }

        if (Peek().Type == T.Text)
        {
            likelyYear = false;
            likelyIssue = _inSomething == 0;
        }

        if (LStrip0(item.Value).Length == 4 || item.Value[0] == '\'')
        {
            var lastPart = _series.Count > 0 ? _series[^1] : [];
            var seriesText = string.Join(" ", lastPart.Select(x => x.Value));
            if (_series.Count > 0 && Fold(seriesText).EndsWith("free comic book day", StringComparison.Ordinal))
            {
                likelyIssue = false;
            }

            if (Peek().Type is T.Symbol or T.Operator or T.Dot)
            {
                var op = new List<LexItem> { Get() };
                if (Peek().Type == T.Number)
                {
                    var month = Get();
                    if (Peek().Type is T.Symbol or T.Operator or T.Dot)
                    {
                        op.Add(Get());
                        if (Peek().Type == T.Number)
                        {
                            likelyIssue = false;
                            var day = Get();
                            _usedItems.AddRange(op);
                            _usedItems.AddRange([month, day, item]);
                        }
                        else
                        {
                            Backup();
                            Backup();
                            Backup();
                        }
                    }
                    else
                    {
                        Backup();
                        Backup();
                    }
                }
                else
                {
                    Backup();
                }
            }

            likelyIssue = likelyIssue && item.Value[0] != '\'';
            _yearCandidates.Add((likelyYear, likelyIssue, item));
            if (_inSomething == 0)
            {
                if (_series.Count == 0)
                {
                    _series.Add([]);
                }

                _series[^1].Add(item);
                return ParseSeriesState(null);
            }
        }
        else if (_inSomething == 0)
        {
            return ParseSeriesState(item);
        }

        return null;
    }

    private StateFn? HandleComicType(LexItem item)
    {
        var seriesAppend = true;
        if (Peek().Type == T.Space)
        {
            Get();
        }

        var folded = Fold(item.Value);
        if (Peek().Type == T.Number || (Peek().Type == T.Text && NumberWords.IsNumberWord(Peek().Value)))
        {
            var number = Get();

            // The reference also has a "tpb" branch here; it is dead code because only "annual" is lexed as ComicType.
            if (folded == "annual")
            {
                Info.Annual = true;
                var num = NumberWords.Convert(number.Value, false);
                if (NumberWords.IsNumeric(num) && num.Length == 4)
                {
                    _yearCandidates.Add((true, false, number));
                }
                else
                {
                    Backup();
                }
            }
        }
        else if (folded == "annual")
        {
            Info.Annual = true;
        }

        if (seriesAppend)
        {
            _usedItems.Add(item);
            _firstItem = false;
            return ParseSeriesState(item);
        }

        return null;
    }

    private StateFn? HandleCalendar(LexItem item)
    {
        if (_inSomething > 0)
        {
            _irrelevant.Add(item);
            if (Peek().Type == T.Space)
            {
                Get();
            }

            if (Peek().Type == T.Number)
            {
                var number = Get();
                if (number.Value.Length < 3)
                {
                    _irrelevant.Add(number);
                }
                else
                {
                    Backup();
                    return ParseMain;
                }
            }
        }
        else if (Peek().Type is T.Symbol or T.Operator)
        {
            Get();
            if (Peek().Type == T.Calendar)
            {
                var symbol = CurrentItem ?? _eof;
                _irrelevant.AddRange([item, symbol, Get()]);
            }
            else
            {
                Backup();
                _firstItem = false;
                return ParseSeriesState(item);
            }
        }
        else
        {
            // FN-08: the reference consumes the next token blindly; only a Space is consumed here.
            if (Peek().Type == T.Space)
            {
                Get();
            }

            _firstItem = false;
            return ParseSeriesState(item);
        }

        return null;
    }

    // ---- parse_issue_number (spec 04 §3.7) ----
    private StateFn? ParseIssueNumber()
    {
        var item = CurrentItem ?? _eof;
        if (Info.Issue != "")
        {
            // FN-07: reproduced - the reference concatenation is overwritten immediately; '#' stays, item stays in remainder.
            Info.Alternate = item.Value;
        }
        else
        {
            if (_alt)
            {
                Info.Alternate = item.Value;
            }
            else
            {
                Info.Issue = item.Value;
                _issueNumberCharPos = item.Pos;
                _issueNumberAtIsChar = true;
            }

            _usedItems.Add(item);
            if (Peek().Type == T.Dot)
            {
                _usedItems.Add(Get());
                if (Peek().Type is T.Text or T.Number)
                {
                    item = Get();
                    if (_alt)
                    {
                        Info.Alternate += "." + item.Value;
                    }
                    else
                    {
                        Info.Issue += "." + item.Value;
                    }

                    _usedItems.Add(item);
                }
                else
                {
                    Backup();
                    _usedItems.RemoveAt(_usedItems.Count - 1);
                }
            }
        }

        _alt = false;
        return ParseMain;
    }

    // ---- parse_series (spec 04 §3.8) ----
    private StateFn? ParseSeries(LexItem? i)
    {
        var current = new List<LexItem>();
        var prevSpace = false;
        var issueMarkedOrPassed = (_issueNumberMarked && _issueNumberPassed) || (IssueNumberAt is not null && !_issueNumberMarked);
        if (i is not null)
        {
            if (!issueMarkedOrPassed && _series.Count > 0)
            {
                current = _series[^1];
                _series.RemoveAt(_series.Count - 1);
            }

            current.Add(i);
        }
        else
        {
            while (Peek().Type is T.Space or T.Operator or T.Symbol)
            {
                _irrelevant.Add(Get());
            }
        }

        while (!_skip)
        {
            var item = Get();
            if (item.Type == T.Space)
            {
                prevSpace = true;
                continue;
            }

            if (item.Type is T.Text or T.Symbol or T.Publisher or T.Honorific)
            {
                current.Add(item);
                if (Peek().Type == T.Dot)
                {
                    var dot = Get();
                    if (item.Type == T.Honorific || (Peek().Type == T.Space && item.Type is T.Text or T.Publisher))
                    {
                        current.Add(dot);
                    }
                    else
                    {
                        Backup();
                    }
                }

                if (item.Type == T.Publisher)
                {
                    Info.Publisher = item.Value;
                }
            }
            else if (item.Type == T.InfoSpecifier)
            {
                if (Fold(item.Value) == "of")
                {
                    current.Add(item);
                }
                else
                {
                    while (current.Count > 0 && current[^1].Type is not (T.Text or T.Symbol))
                    {
                        _irrelevant.Add(current[^1]);
                        current.RemoveAt(current.Count - 1);
                    }

                    Backup();
                    break;
                }
            }
            else if (item.Type == T.Operator)
            {
                var peek = Peek();
                if (!prevSpace && peek.Type == T.Space)
                {
                    current.Add(item);
                    break;
                }

                if (prevSpace && peek.Type == T.Space)
                {
                    item.Value = " " + item.Value + " ";
                }

                current.Add(item);
            }
            else if (item.Type == T.Skip)
            {
                Backup();
                break;
            }
            else if (item.Type == T.Number)
            {
                if (current.Count > 0 && Fold(current[^1].Value) == "book")
                {
                    Info.Volume = NumberWords.Convert(item.Value, true);
                    _series.Add(current);
                    var book = current[^1];
                    current.RemoveAt(current.Count - 1);
                    current = [book, item];
                    break;
                }

                if (GetNumber(_pos + 1) is not null)
                {
                    Backup();
                    break;
                }

                if (Peek().Type == T.Space)
                {
                    Get();
                    if (Peek().Type is T.Number or T.IssueNumber)
                    {
                        current.Add(item);
                        break;
                    }

                    if (issueMarkedOrPassed)
                    {
                        current.Add(item);
                    }
                    else
                    {
                        Backup();
                        Backup();
                        break;
                    }
                }
                else if (issueMarkedOrPassed)
                {
                    current.Add(item);
                }
                else
                {
                    Backup();
                    break;
                }
            }
            else if (item.Type == T.Dot)
            {
                if (PeekBack().Type == T.Honorific)
                {
                    current.Add(item);
                }
                else if (Peek().Type == T.Number || (PeekBack().Type == T.Text && PeekBack().Value.Length == 1))
                {
                    current.Add(item);
                    item.NoSpace = true;
                }
                else if (Peek().Type == T.Text)
                {
                    _usedItems.Add(item);
                }
            }
            else
            {
                Backup();
                break;
            }

            prevSpace = false;
        }

        if (current.Count > 0 && current[^1].Type == T.Dot && Peek().Type == T.ArchiveType)
        {
            current.RemoveAt(current.Count - 1);
        }

        _series.Add(current);
        return ParseMain;
    }

    // ---- parse_info_specifier (spec 04 §3.9) ----
    private StateFn? ParseInfoSpecifier()
    {
        var item = CurrentItem ?? _eof;
        var index = _pos;
        if (Peek().Type == T.Space)
        {
            Get();
        }

        if (Peek().Type == T.Number || (Peek().Type == T.Text && NumberWords.IsNumberWord(Peek().Value)))
        {
            var number = Get();
            var folded = Fold(item.Value);
            if (folded is "volume" or "vol" or "vol." or "v")
            {
                Info.Volume = NumberWords.Convert(number.Value, true);
                _usedItems.Add(item);
                _usedItems.Add(number);
            }
            else if (folded == "of")
            {
                var i = GetNumberRev(index);
                if (i is not null)
                {
                    if (_inSomething > 0)
                    {
                        var count = NumberWords.IntToString(NumberWords.Convert(number.Value, true));
                        if (count is not null)
                        {
                            if (IssueNumberAt is null || IssueNumberAt == i.Pos)
                            {
                                Info.IssueCount = count;
                                _usedItems.Add(item);
                                _usedItems.Add(number);
                            }
                            else
                            {
                                Info.Volume = i.Value;
                                Info.VolumeCount = count;
                                foreach (var part in _series)
                                {
                                    if (ContainsReference(part, i))
                                    {
                                        RemoveByReference(part, i);
                                        break;
                                    }
                                }

                                _usedItems.AddRange([i, item, number]);
                            }
                        }
                    }
                    else
                    {
                        if (_skip)
                        {
                            // FN-05: with skip set, ParseSeries consumes nothing, so the rewind would loop forever.
                            // N, of and M stay in the remainder.
                            return ParseMain;
                        }

                        // "Part 1 of 2": rewind to the '1' and parse it as series/title text.
                        var at = _input.IndexOf(i);
                        if (at >= 0)
                        {
                            _pos = at;
                        }
                    }
                }

                if (_inSomething == 0)
                {
                    return ParseSeriesState(i);
                }
            }
        }

        return ParseMain;
    }

    private LexItem? GetNumberRev(int index)
    {
        for (var k = Math.Min(index, _input.Count) - 1; k >= 0; k--)
        {
            var i = _input[k];
            if (i.Type is T.LeftParen or T.LeftBrace or T.LeftSBrace or T.Space)
            {
                continue;
            }

            if (i.Type is T.Number or T.IssueNumber)
            {
                return i;
            }

            break;
        }

        return null;
    }

    private LexItem? GetNumber(int index)
    {
        var ofFound = false;
        for (var k = Math.Max(index, 0); k < _input.Count; k++)
        {
            var i = _input[k];
            if (i.Type is T.LeftParen or T.LeftBrace or T.LeftSBrace or T.Space)
            {
                continue;
            }

            if (i.Value == "of")
            {
                ofFound = true; // FN-13: case-sensitive, as in the reference
                continue;
            }

            if (i.Type is T.Number or T.IssueNumber && ofFound)
            {
                return i;
            }

            break;
        }

        return null;
    }

    // ---- parse_finish (spec 04 §3.11) ----
    private StateFn? ParseFinish()
    {
        foreach (var part in _series)
        {
            _usedItems.AddRange(part);
        }

        (_seriesParts, _titleParts) = SplitSeries(_series);
        ResolveYear();
        ResolveIssue();
        if (_removePublisher)
        {
            foreach (var item in _publisherRemoved)
            {
                RemoveByReference(_seriesParts, item);
                RemoveByReference(_titleParts, item);
            }
        }

        Info.Series = Info.Issue;
        if (_seriesParts.Count > 0)
        {
            Info.Series = JoinTitle(_seriesParts);
        }

        if (Fold(Info.Series).Contains("free comic book", StringComparison.Ordinal))
        {
            Info.Fcbd = true;
        }

        Info.Title = JoinTitle(_titleParts);
        _irrelevant.AddRange(_input.Where(x => _removeFromRemainder.Contains(x.Type)));
        Info.Remainder = GetRemainder();
        return null;
    }

    private void ResolveYear()
    {
        if (_yearCandidates.Count == 0)
        {
            return;
        }

        var sorted = _yearCandidates.OrderBy(c => c.LikelyYear).ToList(); // stable: not-likely-year first
        _yearCandidates.Clear();
        _yearCandidates.AddRange(sorted);
        if (Info.Issue == "")
        {
            var year = _yearCandidates[0];
            _yearCandidates.RemoveAt(0);
            if (year.LikelyIssue)
            {
                Info.Issue = year.Item.Value;
                _usedItems.Add(year.Item);
                RemoveByReference(_seriesParts, year.Item);
                RemoveByReference(_titleParts, year.Item);
                if (_yearCandidates.Count == 0)
                {
                    return;
                }
            }
            else
            {
                _yearCandidates.Insert(0, year);
            }
        }

        var selected = _yearCandidates[^1];
        _yearCandidates.RemoveAt(_yearCandidates.Count - 1);
        Info.Year = selected.Item.Value;
        _usedItems.Add(selected.Item);
        if (Info.Volume == "" && _yearCandidates.Count > 0 && _yearCandidates[^1].LikelyYear)
        {
            var year = _yearCandidates[^1];
            if (!ContainsReference(_seriesParts, year.Item) && !ContainsReference(_titleParts, year.Item))
            {
                _yearCandidates.RemoveAt(_yearCandidates.Count - 1);
                Info.Volume = year.Item.Value;
                _usedItems.Add(year.Item);
                RemoveByReference(_seriesParts, year.Item);
                RemoveByReference(_titleParts, year.Item);
            }
        }

        RemoveByReference(_seriesParts, selected.Item);
        RemoveByReference(_titleParts, selected.Item);
    }

    private void ResolveIssue()
    {
        if (Info.Issue == "" && _seriesParts.Count > 0 && _seriesParts[^1].Type == T.Number)
        {
            var issueNum = _seriesParts[^1];
            _seriesParts.RemoveAt(_seriesParts.Count - 1);
            if (_yearCandidates.Any(x => ReferenceEquals(x.Item, issueNum)))
            {
                _seriesParts.Add(issueNum);
            }
            else if (ContainsReference(_operatorRejected, issueNum) && _seriesParts.Count > 0 && _seriesParts[^1].Type == T.Operator)
            {
                _seriesParts.Add(issueNum);
            }
            else
            {
                Info.Issue = issueNum.Value;
                _usedItems.Add(issueNum);
                _issueNumberCharPos = issueNum.Pos;
                _issueNumberAtIsChar = true;
            }
        }

        if (Info.Issue != "")
        {
            Info.Issue = new IssueString(Info.Issue.TrimStart('#')).AsString();
        }

        if (Info.Volume != "")
        {
            Info.Volume = Info.Volume.TrimStart('#').TrimStart('0'); // FN-12: "0" becomes "" as in the reference
        }

        if (Info.Issue == "")
        {
            if (Info.Alternate != "")
            {
                Info.Issue = Info.Alternate;
                Info.Alternate = "";
            }

            if (Info.Volume != "")
            {
                Info.Issue = Info.Volume;
            }
        }

        if (Info.Issue != "" && _protofolius && Info.Issue.Length > 1 && char.IsLetter(Info.Issue[0]) && NumberWords.IsNumeric(Info.Issue[1].ToString()))
        {
            if (Protofolius.TryGetValue(char.ToUpperInvariant(Info.Issue[0]), out var format))
            {
                Info.Format = format;
            }
        }
    }

    private string GetRemainder()
    {
        var remainder = new StringBuilder();
        var inp = _input.Where(x => !ContainsReference(_irrelevant, x) && !ContainsReference(_usedItems, x)).ToList();
        for (var i = 0; i < inp.Count; i++)
        {
            var item = inp[i];
            if (item.Type is T.Space or T.Skip)
            {
                if (i > 0 && !IsBracketSpace(inp[i - 1].Type) && i + 1 < inp.Count && inp[i + 1].Type is not (T.RightBrace or T.RightParen or T.RightSBrace))
                {
                    remainder.Append(' ');
                }
            }
            else if (item.Type is T.RightBrace or T.RightParen or T.RightSBrace && i > 0 && inp[i - 1].Type is T.LeftBrace or T.LeftParen or T.LeftSBrace)
            {
                var s = remainder.ToString().TrimEnd('[', '{', '(');
                remainder.Clear();
                remainder.Append(s);
            }
            else
            {
                remainder.Append(item.Value);
            }
        }

        var text = EmptyBrackets.Replace(remainder.ToString(), "");
        return text.Trim().TrimEnd('[', '{', '(');
    }
}
