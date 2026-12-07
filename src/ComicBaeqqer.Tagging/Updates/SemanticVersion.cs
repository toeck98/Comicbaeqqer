using System.Globalization;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Semantic version (semver.org 2.0): <c>major.minor.patch[-pre.release][+build]</c>, optionally with a leading "v" (git tags). Build metadata
/// is ignored for the precedence, as the specification demands. Used to compare the installed version with GitHub release tags.
/// </summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    private SemanticVersion(int major, int minor, int patch, IReadOnlyList<string> preRelease)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease;
    }

    /// <summary>Major number.</summary>
    public int Major { get; }

    /// <summary>Minor number.</summary>
    public int Minor { get; }

    /// <summary>Patch number.</summary>
    public int Patch { get; }

    /// <summary>Dot separated pre-release identifiers (empty for a stable version).</summary>
    public IReadOnlyList<string> PreRelease { get; }

    /// <summary>True for a pre-release (<c>1.0.0-beta.1</c>).</summary>
    public bool IsPreRelease => PreRelease.Count > 0;

    /// <summary>Parses a version; returns null for anything that is not a semantic version (tolerates a leading "v" and surrounding blanks).</summary>
    public static SemanticVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        if (value.Length > 1 && (value[0] is 'v' or 'V') && char.IsAsciiDigit(value[1]))
        {
            value = value[1..];
        }

        var plus = value.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            value = value[..plus];
        }

        var dash = value.IndexOf('-', StringComparison.Ordinal);
        var core = dash >= 0 ? value[..dash] : value;
        var pre = dash >= 0 ? value[(dash + 1)..] : "";
        var numbers = core.Split('.');
        if (numbers.Length != 3 || (dash >= 0 && pre.Length == 0))
        {
            return null;
        }

        var parsed = new int[3];
        for (var i = 0; i < 3; i++)
        {
            if (numbers[i].Length == 0 || !numbers[i].All(char.IsAsciiDigit) || !int.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out parsed[i]))
            {
                return null;
            }
        }

        var identifiers = pre.Length == 0 ? [] : pre.Split('.');
        if (identifiers.Any(id => id.Length == 0 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
        {
            return null;
        }

        return new SemanticVersion(parsed[0], parsed[1], parsed[2], identifiers);
    }

    /// <summary>
    /// "1.2.3", "v1.2.3" and "1.2.3+build" all mean the same release. Texts that are no semantic version are equal when they are the same ignoring case and
    /// blanks; two empty texts are never "the same" (an empty <c>Ui.DontNotifyAboutThisVersion</c> skips nothing).
    /// </summary>
    public static bool SameVersion(string? left, string? right)
    {
        var a = TryParse(left);
        var b = TryParse(right);
        if (a is not null && b is not null)
        {
            return a.Equals(b);
        }

        return !string.IsNullOrWhiteSpace(left) && string.Equals(left.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Canonical text without "v" and build metadata, e.g. <c>1.2.3-beta.1</c>.</summary>
    public override string ToString() =>
        $"{Major}.{Minor}.{Patch}" + (IsPreRelease ? "-" + string.Join('.', PreRelease) : "");

    /// <inheritdoc />
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        // A version without pre-release identifiers is greater than one with.
        if (!IsPreRelease || !other.IsPreRelease)
        {
            return IsPreRelease == other.IsPreRelease ? 0 : IsPreRelease ? -1 : 1;
        }

        for (var i = 0; i < Math.Min(PreRelease.Count, other.PreRelease.Count); i++)
        {
            result = ComparePreReleaseIdentifier(PreRelease[i], other.PreRelease[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return PreRelease.Count.CompareTo(other.PreRelease.Count);
    }

    private static int ComparePreReleaseIdentifier(string left, string right)
    {
        var leftNumeric = left.All(char.IsAsciiDigit);
        var rightNumeric = right.All(char.IsAsciiDigit);
        if (leftNumeric && rightNumeric)
        {
            // Numeric identifiers compare as numbers (arbitrary length: by length, then digit by digit).
            var a = left.TrimStart('0');
            var b = right.TrimStart('0');
            return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
        }

        if (leftNumeric != rightNumeric)
        {
            return leftNumeric ? -1 : 1; // numeric identifiers have lower precedence than alphanumeric ones
        }

        return string.CompareOrdinal(left, right);
    }

    /// <inheritdoc />
    public bool Equals(SemanticVersion? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as SemanticVersion);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', PreRelease));

    /// <summary>Greater than.</summary>
    public static bool operator >(SemanticVersion? left, SemanticVersion? right) => left is not null && left.CompareTo(right) > 0;

    /// <summary>Less than.</summary>
    public static bool operator <(SemanticVersion? left, SemanticVersion? right) => right is not null && right.CompareTo(left) > 0;

    /// <summary>Greater than or equal.</summary>
    public static bool operator >=(SemanticVersion? left, SemanticVersion? right) => left is null ? right is null : left.CompareTo(right) >= 0;

    /// <summary>Less than or equal.</summary>
    public static bool operator <=(SemanticVersion? left, SemanticVersion? right) => left is null || left.CompareTo(right) <= 0;

    /// <summary>Equality.</summary>
    public static bool operator ==(SemanticVersion? left, SemanticVersion? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(SemanticVersion? left, SemanticVersion? right) => !(left == right);
}
