using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>
/// State machine implementation of the filename lexer (spec 04 section 1) over an array of code points. Every state either
/// consumes at least one code point or stops, so the loop is bounded (plus a defensive iteration guard).
/// </summary>
internal sealed class LexerImpl
{
    private const int Eof = -1;

    private static readonly HashSet<string> CalendarNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
        "January", "February", "March", "April", "June", "July", "August", "September", "October", "November", "December",
        "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun",
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
    };

    // CJK ideographs (category Lo) for which Python's str.isnumeric() is True (common numerals only, spec 04 1.8).
    private static readonly HashSet<int> CjkNumerals =
    [
        0x4E00, 0x4E8C, 0x4E09, 0x56DB, 0x4E94, 0x516D, 0x4E03, 0x516B, 0x4E5D, 0x5341, 0x767E, 0x5343, 0x4E07, 0x5104, 0x5146,
        0x96F6, 0x3007, 0x5EFF, 0x5345, 0x58F9, 0x8CB3, 0x53C3, 0x8086, 0x4F0D, 0x9678, 0x67D2, 0x634C, 0x7396, 0x62FE, 0x4F70,
        0x4EDF, 0x842C,
    ];

    private readonly int[] _input;
    private readonly bool _allowLetter;
    private readonly LexerKeywords _keys;
    private readonly List<LexItem> _items = [];
    private int _pos = -1;
    private int _start;
    private int _parenDepth;
    private int _braceDepth;
    private int _sbraceDepth;

    public LexerImpl(string text, bool allowIssueStartWithLetter, LexerKeywords keywords)
    {
        var runes = new List<int>(text.Length);
        foreach (var r in text.EnumerateRunes())
        {
            runes.Add(r.Value);
        }

        _input = [.. runes];
        _allowLetter = allowIssueStartWithLetter;
        _keys = keywords;
    }

    private enum State
    {
        Filename,
        Space,
        Operator,
        Text,
        Number,
        IssueNumber,
        Currency,
        Stop,
    }

    public IReadOnlyList<LexItem> Run()
    {
        var state = State.Filename;
        var guard = (_input.Length * 4) + 64;
        while (state != State.Stop)
        {
            if (--guard < 0)
            {
                state = Error("lexer step limit exceeded");
                continue;
            }

            state = state switch
            {
                State.Filename => LexFilename(),
                State.Space => LexSpace(),
                State.Operator => LexOperator(),
                State.Text => LexText(),
                State.Number => LexNumber(),
                State.IssueNumber => LexIssueNumber(),
                State.Currency => LexCurrency(),
                _ => State.Stop,
            };
        }

        return _items;
    }

    private static UnicodeCategory Cat(int c) => Rune.GetUnicodeCategory(new Rune(c));

    private static bool IsNumeric(int c) => c >= 0 && (Rune.IsNumber(new Rune(c)) || CjkNumerals.Contains(c));

    private static bool IsDigit(int c) => c >= 0 && Rune.IsDigit(new Rune(c));

    private static bool IsAlpha(int c) => c >= 0 && Rune.IsLetter(new Rune(c));

    private static bool IsAlphaNumeric(int c) => IsAlpha(c) || IsNumeric(c);

    private static bool IsMark(int c) => c >= 0 && Cat(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool IsFormat(int c) => c >= 0 && Cat(c) == UnicodeCategory.Format;

    // FN-01: separators and control characters are treated as spaces instead of aborting the lexer.
    private static bool IsSpace(int c) =>
        c >= 0 && (c is '_' or ' ' or '\t' || Cat(c) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Control);

    private static bool IsOperator(int c) => c is '-' or '|' or ':' or ';' or '/' or '\\';

    private static bool IsBracket(int c) => c is '(' or ')' or '[' or ']' or '{' or '}';

    private static bool IsSymbol(int c)
    {
        if (c < 0 || c == '.')
        {
            return false;
        }

        return Cat(c) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
            or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
            or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol;
    }

    // FN-10: symbol runs stop before brackets so that the bracket depth counters stay correct.
    private static bool IsRunSymbol(int c) => IsSymbol(c) && !IsBracket(c);

    private static bool IsCurrency(int c) => c >= 0 && Cat(c) == UnicodeCategory.CurrencySymbol;

    private static bool IsCalendar(string word) => word.Length > 0 && CalendarNames.Contains(word);

    private static string CaseFold(string word) => word.ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal).Replace("ſ", "s", StringComparison.Ordinal);

    private int At(int index) => index >= 0 && index < _input.Length ? _input[index] : Eof;

    private int Get()
    {
        if (_pos >= _input.Length - 1)
        {
            _pos++;
            return Eof;
        }

        _pos++;
        return _input[_pos];
    }

    private int Peek() => _pos >= _input.Length - 1 ? Eof : _input[_pos + 1];

    private void Backup() => _pos--;

    private string Slice(int from, int toExclusive)
    {
        var end = Math.Min(toExclusive, _input.Length);
        var begin = Math.Max(from, 0);
        if (begin >= end)
        {
            return "";
        }

        var sb = new StringBuilder(end - begin);
        for (var i = begin; i < end; i++)
        {
            sb.Append(char.ConvertFromUtf32(_input[i]));
        }

        return sb.ToString();
    }

    private void Emit(LexItemType type)
    {
        _items.Add(new LexItem(type, _start, Slice(_start, _pos + 1)));
        _start = _pos + 1;
    }

    private State Error(string message)
    {
        _items.Add(new LexItem(LexItemType.Error, _start, message));
        return State.Stop;
    }

    private bool Accept(Func<int, bool> valid)
    {
        var c = Get();
        if (valid(c))
        {
            return true;
        }

        Backup();
        return false;
    }

    private bool AcceptRun(Func<int, bool> valid)
    {
        var initial = _pos;
        while (valid(Get()))
        {
        }

        Backup();
        return initial != _pos;
    }

    private bool ScanNumber()
    {
        if (!AcceptRun(x => IsNumeric(x) || x is >= '0' and <= '9' or '.' or ','))
        {
            return false;
        }

        if (At(_pos) == '.')
        {
            Backup();
        }

        AcceptRun(IsAlpha);
        return true;
    }

    private State LexFilename()
    {
        var r = Get();
        if (r == Eof)
        {
            if (_parenDepth != 0 || _braceDepth != 0)
            {
                return Error("unclosed left paren");
            }

            Emit(LexItemType.EOF);
            return State.Stop;
        }

        if (IsSpace(r))
        {
            if (r == '_' && Peek() == '_')
            {
                Get();
                Emit(LexItemType.Skip);
                return State.Filename;
            }

            return State.Space;
        }

        if (r == '.')
        {
            if (IsNumeric(Peek()) && _pos > 0 && IsSpace(At(_pos - 1)))
            {
                return State.Number;
            }

            Emit(LexItemType.Dot);
            return State.Filename;
        }

        if (r == '\'')
        {
            var n = Peek();
            if (IsDigit(n))
            {
                return State.Number;
            }

            if (IsRunSymbol(n))
            {
                AcceptRun(IsRunSymbol);
                Emit(LexItemType.Symbol);
                return State.Filename;
            }

            return State.Text;
        }

        if (IsNumeric(r))
        {
            Backup();
            return State.Number;
        }

        if (r == '#')
        {
            var n = Peek();
            if ((_allowLetter && IsAlphaNumeric(n)) || IsNumeric(n) || n is '-' or '+' or '.')
            {
                return State.IssueNumber;
            }

            Emit(LexItemType.Symbol);
            return State.Filename;
        }

        if (IsOperator(r))
        {
            if (r == '-' && Peek() == '-')
            {
                Get();
                Emit(LexItemType.Skip);
                return State.Filename;
            }

            return State.Operator;
        }

        if (IsAlphaNumeric(r))
        {
            Backup();
            return State.Text;
        }

        switch (r)
        {
            case '(':
                Emit(LexItemType.LeftParen);
                _parenDepth++;
                return State.Filename;
            case ')':
                Emit(LexItemType.RightParen);
                if (--_parenDepth < 0)
                {
                    return Error("unexpected right paren )");
                }

                return State.Filename;
            case '{':
                Emit(LexItemType.LeftBrace);
                _braceDepth++;
                return State.Filename;
            case '}':
                Emit(LexItemType.RightBrace);
                if (--_braceDepth < 0)
                {
                    return Error("unexpected right brace }");
                }

                return State.Filename;
            case '[':
                Emit(LexItemType.LeftSBrace);
                _sbraceDepth++;
                return State.Filename;
            case ']':
                Emit(LexItemType.RightSBrace);
                if (--_sbraceDepth < 0)
                {
                    return Error("unexpected right brace ]");
                }

                return State.Filename;
        }

        if (IsSymbol(r))
        {
            if (IsCurrency(r))
            {
                return State.Currency;
            }

            AcceptRun(IsRunSymbol);
            Emit(LexItemType.Symbol);
            return State.Filename;
        }

        // FN-01: recover from unrecognised characters instead of aborting.
        if (IsFormat(r))
        {
            _start = _pos + 1;
            return State.Filename;
        }

        if (IsMark(r))
        {
            Backup();
            return State.Text;
        }

        Emit(LexItemType.Symbol);
        return State.Filename;
    }

    private State LexSpace()
    {
        AcceptRun(IsSpace);
        Emit(LexItemType.Space);
        return State.Filename;
    }

    private State LexOperator()
    {
        AcceptRun(x => x is '-' or '|' or ':' or ';');
        Emit(LexItemType.Operator);
        return State.Filename;
    }

    private State LexText()
    {
        while (true)
        {
            var r = Get();
            if (IsAlphaNumeric(r) || r == '\'' || IsMark(r))
            {
                if (IsNumeric(r))
                {
                    var word = Slice(_start, _pos);
                    if (word.Length > 0 && _keys.Entries.TryGetValue(CaseFold(word), out var t) && t == LexItemType.InfoSpecifier)
                    {
                        Backup();
                        Emit(LexItemType.InfoSpecifier);
                        return State.Filename;
                    }

                    if (IsCalendar(word))
                    {
                        Backup();
                        Emit(LexItemType.Calendar);
                        return State.Filename;
                    }
                }
            }
            else
            {
                Backup();
                var word = Slice(_start, _pos + 1);
                if (_keys.Entries.TryGetValue(CaseFold(word), out var type))
                {
                    if (type is LexItemType.Honorific or LexItemType.InfoSpecifier)
                    {
                        Accept(c => c == '.');
                    }

                    Emit(type);
                }
                else if (IsCalendar(word))
                {
                    Emit(LexItemType.Calendar);
                }
                else
                {
                    Emit(LexItemType.Text);
                }

                return State.Filename;
            }
        }
    }

    private State LexNumber()
    {
        if (!ScanNumber())
        {
            return Error("bad number syntax: " + Slice(_start, _pos));
        }

        if (At(_start) == '#')
        {
            Emit(LexItemType.IssueNumber);
        }
        else if (!IsNumeric(At(_pos)))
        {
            Emit(LexItemType.Text);
        }
        else
        {
            var endNumber = _pos;
            AcceptRun(IsSpace);
            if (IsCurrency(At(_start)))
            {
                _pos = endNumber;
                Emit(LexItemType.Text);
            }
            else if (IsCurrency(Get()))
            {
                var endCurrency = _pos;
                AcceptRun(IsSpace);
                if (IsNumeric(Peek()))
                {
                    _pos = endNumber;
                    Emit(LexItemType.Number);
                }
                else
                {
                    _pos = endCurrency;
                    Emit(LexItemType.Text);
                }
            }
            else
            {
                _pos = endNumber;
                Emit(LexItemType.Number);
            }
        }

        return State.Filename;
    }

    private State LexIssueNumber()
    {
        var originalStart = _pos;
        AcceptRun(IsAlpha);
        if (IsNumeric(Peek()))
        {
            return State.Number;
        }

        _pos = originalStart;
        Emit(LexItemType.Symbol);
        return State.Filename;
    }

    private State LexCurrency()
    {
        var orig = _pos;
        AcceptRun(IsSpace);
        if (IsNumeric(Peek()))
        {
            return State.Number;
        }

        _pos = orig;
        Emit(LexItemType.Symbol);
        return State.Filename;
    }
}
