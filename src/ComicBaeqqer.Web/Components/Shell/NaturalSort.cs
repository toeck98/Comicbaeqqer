namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>
/// Case-insensitive natural ordering ("2" before "10", "Issue 9" before "Issue 10"; #475): digit runs compare numerically,
/// leading zeros are ignored, ties fall back to an ordinal compare so the order is total and stable.
/// </summary>
public sealed class NaturalComparer : IComparer<string?>
{
    /// <summary>Shared instance.</summary>
    public static NaturalComparer Instance { get; } = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y) => NaturalSort.Compare(x, y);
}

/// <summary>Natural string comparison.</summary>
public static class NaturalSort
{
    /// <summary>Compares two strings in natural order (null sorts first).</summary>
    public static int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var si = i;
                var sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                var byLength = a.Length.CompareTo(b.Length);
                if (byLength != 0)
                {
                    return byLength;
                }

                var byDigits = a.CompareTo(b, StringComparison.Ordinal);
                if (byDigits != 0)
                {
                    return byDigits;
                }
            }
            else
            {
                var c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0)
                {
                    return c;
                }

                i++;
                j++;
            }
        }

        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }
}
