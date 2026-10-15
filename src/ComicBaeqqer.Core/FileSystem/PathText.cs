using System.Text;

namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Internal path helpers shared by the file system services (module core-filesystem).</summary>
internal static class PathText
{
    /// <summary>Path comparison used for containment checks: case-insensitive on Windows, ordinal elsewhere.</summary>
    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Comparer matching <see cref="Comparison"/>.</summary>
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Removes trailing directory separators but keeps a drive/UNC root intact.</summary>
    public static string TrimTrailingSeparators(string fullPath) =>
        fullPath.Length > 1 ? Path.TrimEndingDirectorySeparator(fullPath) : fullPath;

    /// <summary>True if <paramref name="path"/> equals <paramref name="parent"/> or lies below it (both canonical, no trailing separator except roots).</summary>
    public static bool IsEqualOrBelow(string path, string parent)
    {
        if (!path.StartsWith(parent, Comparison))
        {
            return false;
        }

        if (path.Length == parent.Length)
        {
            return true;
        }

        return IsSeparator(parent[^1]) || IsSeparator(path[parent.Length]);
    }

    /// <summary>True for the directory separators of the current platform ('/' everywhere, '\' on Windows).</summary>
    public static bool IsSeparator(char c) => c == '/' || (c == '\\' && OperatingSystem.IsWindows()) || c == Path.DirectorySeparatorChar;

    /// <summary>True if the segment is a reserved Windows device name (CON, NUL.txt, "COM1 ", ...). Always false off Windows.</summary>
    public static bool IsDeviceName(string segment)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var dot = segment.IndexOf('.');
        var stem = (dot >= 0 ? segment[..dot] : segment).TrimEnd(' ');
        return stem.Length > 0 && ReservedDeviceNames.Contains(stem);
    }

    /// <summary>Splits a path into segments for the device name check, skipping a drive letter prefix.</summary>
    public static IEnumerable<string> SegmentsAfterPrefix(string path)
    {
        var rest = path;
        if (OperatingSystem.IsWindows() && rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':')
        {
            rest = rest[2..];
        }

        return rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Counter-suffix name "stem (n).ext" derived from the ORIGINAL stem; only the last suffix counts (spec 02 §1.23).</summary>
    public static string WithCounter(string path, int counter)
    {
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        var dot = name.LastIndexOf('.');
        var hasExt = dot > 0 && dot < name.Length - 1;
        var stem = hasExt ? name[..dot] : name;
        var ext = hasExt ? name[dot..] : "";
        var candidate = $"{stem} ({counter}){ext}";
        return string.IsNullOrEmpty(dir) ? candidate : Path.Combine(dir, candidate);
    }

    /// <summary>True if the path exists as file, directory or (dangling) link.</summary>
    public static bool IsTaken(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    /// <summary>Case-insensitive natural comparison (digit runs compare numerically) used for scanner ordering.</summary>
    public static int NaturalCompare(string? x, string? y)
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

    /// <summary>Builds a temp file name <c>.&lt;name&gt;.&lt;guid&gt;.tmp</c> next to <paramref name="targetPath"/>.</summary>
    public static string TempPathFor(string targetPath)
    {
        var dir = Path.GetDirectoryName(targetPath) ?? "";
        var name = Path.GetFileName(targetPath);
        if (name.Length > 100)
        {
            name = name[..100];
        }

        return Path.Combine(dir, new StringBuilder(".").Append(name).Append('.').Append(Guid.NewGuid().ToString("N")).Append(".tmp").ToString());
    }
}
