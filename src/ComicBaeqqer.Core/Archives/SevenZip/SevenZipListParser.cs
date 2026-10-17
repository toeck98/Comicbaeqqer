using System.Globalization;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>One entry of a <c>7z l -slt</c> listing.</summary>
/// <param name="Path">Entry path as printed (normalised to '/' separators by the parser).</param>
/// <param name="Size">Uncompressed size (null if not printed).</param>
/// <param name="IsDirectory">Directory flag (Folder = + or attribute D).</param>
/// <param name="Encrypted">Encrypted = +.</param>
/// <param name="Attributes">Raw attribute text.</param>
/// <param name="Modified">Modification time if parsable.</param>
public sealed record SevenZipListEntry(string Path, long? Size, bool IsDirectory, bool Encrypted, string? Attributes, DateTime? Modified);

/// <summary>Parsed listing of an archive.</summary>
/// <param name="ArchivePath">Archive.</param>
/// <param name="Type">Archive type from the "Type = ..." header line ("Rar5", "7z", "tar", "zip" ...).</param>
/// <param name="IsSolid">Solid archive ("Solid = +").</param>
/// <param name="Entries">Entries in archive order.</param>
/// <param name="Comment">Archive comment from the header block ("Comment = ..." line plus continuation lines), "" if none.</param>
public sealed record SevenZipListing(string ArchivePath, string? Type, bool IsSolid, IReadOnlyList<SevenZipListEntry> Entries, string Comment = "")
{
    /// <summary>True if any entry is encrypted ("passwortgeschützt – nicht unterstützt").</summary>
    public bool IsEncrypted => Entries.Any(e => e.Encrypted);

    /// <summary>Sum of the uncompressed sizes (zip-bomb check before extraction).</summary>
    public long TotalSize => Entries.Sum(e => e.Size ?? 0);
}

/// <summary>
/// Pure parser of <c>7z l -slt [-ba]</c> output (Path/Size/Attributes/Encrypted/Type/Solid blocks; works with and without
/// -ba; Windows 7z, Linux 7zz and p7zip variants; umlauts/spaces/brackets in names). Unit-tested with recorded fixtures,
/// no installed 7-Zip needed (plan 01 "Tests"). Module core-archives.
/// </summary>
public static class SevenZipListParser
{
    private static readonly Regex FractionTail = new(@"(\.\d{7})\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parses the listing text.</summary>
    public static SevenZipListing Parse(string archivePath, string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split('\n');
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = new List<SevenZipListEntry>();

        var separatorIndex = Array.FindIndex(lines, IsSeparator);
        var start = 0;
        if (separatorIndex >= 0)
        {
            // Full output: everything before the dashes line is the archive header block (Type, Solid, ...).
            string? commentKey = null;
            for (var i = 0; i < separatorIndex; i++)
            {
                var headerLine = lines[i].TrimEnd('\r');
                if (TrySplit(headerLine, out var key, out var value) && IsHeaderKey(key))
                {
                    header[key] = value;
                    commentKey = key == "Comment" ? key : null;
                }
                else if (commentKey is not null)
                {
                    // multi-line archive comment: continuation lines belong to the comment
                    header[commentKey] += "\n" + headerLine;
                }
            }

            start = separatorIndex + 1;
        }

        Dictionary<string, string>? current = null;

        void Flush()
        {
            if (current is not null && current.ContainsKey("Path") && ToEntry(current) is { } entry)
            {
                entries.Add(entry);
            }

            current = null;
        }

        for (var i = start; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            if (!TrySplit(line, out var key, out var value))
            {
                continue; // "Warnings:", "ERRORS:", free text
            }

            if (key == "Path" && current is not null && current.ContainsKey("Path"))
            {
                Flush(); // a block start without the separating blank line
            }

            current ??= new Dictionary<string, string>(StringComparer.Ordinal);
            current[key] = value;
        }

        Flush();

        header.TryGetValue("Type", out var type);
        var solid = header.TryGetValue("Solid", out var solidText) && solidText.Trim() == "+";
        header.TryGetValue("Comment", out var comment);
        return new SevenZipListing(archivePath, string.IsNullOrWhiteSpace(type) ? null : type.Trim(), solid, entries, comment?.Trim() ?? "");
    }

    /// <summary>Maps the "Type = ..." value of a listing to the container format (<see cref="ArchiveFormat.Unknown"/> if it is none of ours).</summary>
    public static ArchiveFormat FormatOf(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return ArchiveFormat.Unknown;
        }

        return type.Trim().ToLowerInvariant() switch
        {
            "zip" => ArchiveFormat.Zip,
            "7z" => ArchiveFormat.SevenZip,
            "rar" or "rar5" => ArchiveFormat.Rar,
            "tar" => ArchiveFormat.Tar,
            _ => ArchiveFormat.Unknown,
        };
    }

    /// <summary>True if the attribute text marks a directory (Windows letters "D", Unix mode "drwx...").</summary>
    internal static bool AttributesMarkDirectory(string? attributes)
    {
        if (string.IsNullOrWhiteSpace(attributes))
        {
            return false;
        }

        foreach (var token in attributes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 10 && token[0] == 'd' && token.Skip(1).All(c => c is 'r' or 'w' or 'x' or '-' or 's' or 't' or 'S' or 'T'))
            {
                return true;
            }

            if (token.All(c => char.IsUpper(c) || c == '_') && token.Contains('D'))
            {
                return true;
            }
        }

        return false;
    }

    // A header key is a short plain label ("Type", "Physical Size", "Comment"); keeps text like `"a" = "b"` of a comment out.
    private static bool IsHeaderKey(string key) =>
        key.Length is > 0 and <= 40 && char.IsAsciiLetter(key[0]) && key.All(c => char.IsAsciiLetterOrDigit(c) || c == ' ');

    private static bool IsSeparator(string line)
    {
        var t = line.TrimEnd('\r', ' ');
        return t.Length >= 10 && t.All(c => c == '-');
    }

    private static bool TrySplit(string line, out string key, out string value)
    {
        var text = line.TrimEnd('\r');
        var idx = text.IndexOf(" = ", StringComparison.Ordinal);
        if (idx > 0)
        {
            key = text[..idx];
            value = text[(idx + 3)..];
            return true;
        }

        // "Key =" with an empty value (7-Zip prints "CRC = " with a trailing blank; trimmed copies lose it).
        if (text.EndsWith(" =", StringComparison.Ordinal) && text.Length > 2)
        {
            key = text[..^2];
            value = "";
            return true;
        }

        key = "";
        value = "";
        return false;
    }

    private static SevenZipListEntry? ToEntry(Dictionary<string, string> fields)
    {
        if (fields.TryGetValue("Alternate Stream", out var ads) && ads.Trim() == "+")
        {
            return null; // NTFS alternate data stream of a RAR entry, never a page
        }

        var path = fields["Path"].Replace('\\', '/');
        long? size = fields.TryGetValue("Size", out var sizeText) && long.TryParse(sizeText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        if (!fields.TryGetValue("Attributes", out var attributes) && fields.TryGetValue("Mode", out var mode))
        {
            attributes = mode; // tar listings print "Mode = drwxr-xr-x" instead of "Attributes"
        }

        var folder = fields.TryGetValue("Folder", out var folderText)
            ? folderText.Trim() == "+"
            : AttributesMarkDirectory(attributes);
        var encrypted = fields.TryGetValue("Encrypted", out var encryptedText) && encryptedText.Trim() == "+";
        DateTime? modified = null;
        if (fields.TryGetValue("Modified", out var modifiedText) && !string.IsNullOrWhiteSpace(modifiedText))
        {
            var text = FractionTail.Replace(modifiedText.Trim(), "$1");
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                modified = time;
            }
        }

        return new SevenZipListEntry(path, size, folder, encrypted, string.IsNullOrWhiteSpace(attributes) ? null : attributes.Trim(), modified);
    }
}
