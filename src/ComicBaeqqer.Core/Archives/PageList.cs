using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Page detection rules (Python <c>get_page_name_list</c>, docs/spec/02-utils-issuestring-publishers.md §1.12,
/// docs/spec/03-archives.md §4.7). Module core-archives.
/// </summary>
public static class PageList
{
    /// <summary>
    /// Fixed, documented image extension set (case-insensitive; must stay stable once released because ComicInfo page
    /// indices depend on it). Page counting does not depend on decoder availability (#752).
    /// </summary>
    public static readonly IReadOnlySet<string> DefaultImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff", ".jxl", ".heic", ".heif",
    };

    /// <summary>
    /// Filters and sorts archive entries into the page list: NaturalPathComparer order, extension in
    /// <paramref name="imageExtensions"/>, basename not starting with '.', no path component "__MACOSX" (documented deviation);
    /// both '/' and '\' are separators. Vectors: utils-page-name-list.json, archives-page-list.json.
    /// </summary>
    public static IReadOnlyList<string> FromEntries(IEnumerable<string> entryNames, IReadOnlySet<string>? imageExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(entryNames);
        var extensions = imageExtensions ?? DefaultImageExtensions;

        // Sorting happens on the full list first and the filter afterwards (spec §4.7); OrderBy is stable like Python's sorted().
        return [.. entryNames.OrderBy(n => n, NaturalPathComparer.Instance).Where(n => IsPage(n, extensions))];
    }

    /// <summary>
    /// Scanner page heuristic (spec 03 §4.8): index of the last page if it looks like a scanner credit, else null.
    /// Lengths in code points. Vectors: archives-scanner-page.json.
    /// </summary>
    public static int? GuessScannerPageIndex(IReadOnlyList<string> pageNames)
    {
        ArgumentNullException.ThrowIfNull(pageNames);
        var count = pageNames.Count;
        if (count < 5)
        {
            return null;
        }

        var basenames = pageNames.Select(BaseName).ToList();
        var buckets = basenames
            .GroupBy(CodePointLength)
            .Select(g => (Length: g.Key, Count: g.Count()))
            .OrderByDescending(b => b.Count)
            .ThenByDescending(b => b.Length)
            .ToList();
        var modeLength = buckets[0].Length;
        var finalName = basenames[count - 1];
        var prefix = CommonPrefix([.. basenames.Where(n => CodePointLength(n) == modeLength)]);

        if (modeLength <= 7 && prefix.Length == 0)
        {
            // Probably all numbers: the last page is a scanner page only if its name is longer than the others.
            return CodePointLength(finalName) > modeLength ? count - 1 : null;
        }

        return finalName.StartsWith(prefix, StringComparison.Ordinal) ? null : count - 1;
    }

    private static bool IsPage(string name, IReadOnlySet<string> extensions)
    {
        var parts = name.Split('/', '\\');
        var basename = parts[^1];
        if (basename.Length == 0 || basename[0] == '.')
        {
            return false;
        }

        if (parts.Take(parts.Length - 1).Any(p => string.Equals(p, "__MACOSX", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // splitext semantics: leading dots of the basename are not an extension separator.
        var trimmed = basename.TrimStart('.');
        var dot = trimmed.LastIndexOf('.');
        return dot >= 0 && extensions.Contains(trimmed[dot..]);
    }

    private static string BaseName(string name)
    {
        var index = name.LastIndexOfAny(['/', '\\']);
        return index >= 0 ? name[(index + 1)..] : name;
    }

    private static int CodePointLength(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static string CommonPrefix(List<string> values)
    {
        if (values.Count == 0)
        {
            return "";
        }

        var runes = values.Select(v => v.EnumerateRunes().ToList()).ToList();
        var length = runes.Min(r => r.Count);
        var prefix = new StringBuilder();
        for (var i = 0; i < length; i++)
        {
            var rune = runes[0][i];
            if (runes.Any(r => r[i] != rune))
            {
                break;
            }

            prefix.Append(rune.ToString());
        }

        return prefix.ToString();
    }
}

/// <summary>
/// Original-hash computation for <c>ScanInformation sum:</c> (docs/spec/03-archives.md §4.9 step 5 "Port"): file opened
/// read-only with FileShare.Read (SRC-12), streamed; algorithm names case-insensitive; SHAKE digests 16/32 bytes.
/// Module core-archives.
/// </summary>
public static class FileHashing
{
    private const int BufferSize = 256 * 1024;

    /// <summary>Algorithms supported on this platform (lowercase Python names).</summary>
    public static IReadOnlyList<string> SupportedAlgorithms { get; } = BuildSupported();

    /// <summary>Computes the hash; null + no exception if the algorithm is unsupported (caller reports a settings warning).</summary>
    public static async Task<Metadata.FileHash?> ComputeAsync(string path, string algorithm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = (algorithm ?? "").Trim().ToLowerInvariant();
        if (!SupportedAlgorithms.Contains(name))
        {
            return null;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[BufferSize];

        if (name is "shake_128" or "shake_256")
        {
            return await ShakeAsync(stream, name, buffer, cancellationToken).ConfigureAwait(false);
        }

        using var hash = IncrementalHash.CreateHash(ToName(name));
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return new Metadata.FileHash(name, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static async Task<Metadata.FileHash> ShakeAsync(Stream stream, string name, byte[] buffer, CancellationToken cancellationToken)
    {
        int read;
        if (name == "shake_128")
        {
            using var shake = new Shake128();
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                shake.AppendData(buffer.AsSpan(0, read));
            }

            return new Metadata.FileHash(name, Convert.ToHexStringLower(shake.GetHashAndReset(16)));
        }

        using var shake256 = new Shake256();
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            shake256.AppendData(buffer.AsSpan(0, read));
        }

        return new Metadata.FileHash(name, Convert.ToHexStringLower(shake256.GetHashAndReset(32)));
    }

    private static HashAlgorithmName ToName(string name) => name switch
    {
        "md5" => HashAlgorithmName.MD5,
        "sha1" => HashAlgorithmName.SHA1,
        "sha256" => HashAlgorithmName.SHA256,
        "sha384" => HashAlgorithmName.SHA384,
        "sha512" => HashAlgorithmName.SHA512,
        "sha3_256" => HashAlgorithmName.SHA3_256,
        "sha3_384" => HashAlgorithmName.SHA3_384,
        "sha3_512" => HashAlgorithmName.SHA3_512,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported hash algorithm"),
    };

    private static List<string> BuildSupported()
    {
        var list = new List<string> { "md5", "sha1", "sha256", "sha384", "sha512" };
        if (SHA3_256.IsSupported)
        {
            list.Add("sha3_256");
        }

        if (SHA3_384.IsSupported)
        {
            list.Add("sha3_384");
        }

        if (SHA3_512.IsSupported)
        {
            list.Add("sha3_512");
        }

        if (Shake128.IsSupported)
        {
            list.Add("shake_128");
        }

        if (Shake256.IsSupported)
        {
            list.Add("shake_256");
        }

        return list;
    }
}
