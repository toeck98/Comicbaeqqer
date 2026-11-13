using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Renaming;

/// <summary>Default <see cref="IFileRenamer"/> (module core-templates-renamer).</summary>
public sealed class FileRenamer : IFileRenamer
{
    /// <summary>Maximum length of one file name component (bytes on POSIX, UTF-16 units on Windows).</summary>
    private const int MaxComponent = 255;

    /// <summary>Creates the renamer.</summary>
    public FileRenamer(IMetadataTemplateFormatter formatter, IFileAccessPolicy policy)
    {
        Formatter = formatter;
        Policy = policy;
    }

    /// <summary>Template engine.</summary>
    public IMetadataTemplateFormatter Formatter { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public RenameNameResult DetermineName(GenericMetadata metadata, string originalFileName, string extension, FileRenamerOptions options)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);
        var ext = extension ?? "";
        var rendered = Formatter.Render(options.Template, metadata, options);
        var parts = rendered.Text.Split('/');
        var windows = UsesUtf16Budget(options.Platform);

        string relative;
        if (options.MoveOnly)
        {
            // Directories from the template (all components), file name = original stem.
            var dirs = parts.Where(p => p.Length > 0).Select(p => Fit(CleanBackslash(p), "", windows, options.Platform)).ToList();
            var stem = Fit(CleanBackslash(SplitExtension(originalFileName ?? "").Stem), ext, windows, options.Platform);
            dirs.Add(stem);
            relative = string.Join('/', dirs) + ext;
        }
        else
        {
            var last = Fit(CleanBackslash(parts[^1]), ext, windows, options.Platform);
            if (options.Move)
            {
                var dirs = parts[..^1].Where(p => p.Length > 0).Select(p => Fit(CleanBackslash(p), "", windows, options.Platform)).ToList();
                relative = dirs.Count == 0 ? last + ext : string.Join('/', dirs) + "/" + last + ext;
            }
            else
            {
                relative = last + ext;
            }
        }

        if (FileNameSanitizer.IsStrict(options.Platform))
        {
            relative = string.Join('/', relative.Split('/').Select(p => FileNameSanitizer.EnsureNotDeviceName(p, options.Platform)));
        }

        return new RenameNameResult(relative, rendered.Warnings) { Platform = options.Platform };
    }

    /// <inheritdoc />
    public RenameTarget ResolveTarget(string sourcePath, RenameNameResult name, string? renameDirectory, bool move)
    {
        var warnings = name?.Warnings ?? [];

        RenameTarget Fail(string error) => new(sourcePath, null, false, false, false, error, warnings);

        try
        {
            ArgumentNullException.ThrowIfNull(name);
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                return Fail("Source path is empty");
            }

            var sourceFull = Path.GetFullPath(sourcePath);
            var sourceDir = Path.GetDirectoryName(sourceFull);
            if (string.IsNullOrEmpty(sourceDir))
            {
                return Fail("Source file has no folder");
            }

            var relative = name.RelativePath ?? "";
            var segments = relative.Split('/');
            var lastSegment = segments[^1];
            var trimmed = lastSegment.Trim();
            if (trimmed.Length == 0 || (trimmed[0] == '.' && trimmed.IndexOf('.', 1) < 0))
            {
                return Fail("The template produces an empty file name");
            }

            var windows = UsesUtf16Budget(name.Platform);
            foreach (var segment in segments)
            {
                if (segment is "." or "..")
                {
                    return Fail("The template produces '.' or '..' path components");
                }

                var length = windows ? segment.Length : Encoding.UTF8.GetByteCount(segment);
                if (length > MaxComponent)
                {
                    return Fail("File name is too long");
                }
            }

            var targetDir = sourceDir;
            if (move && !string.IsNullOrWhiteSpace(renameDirectory))
            {
                var dir = renameDirectory.Trim();
                targetDir = Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(sourceDir, dir)); // R-3: relative to the archive folder
            }

            string target;
            try
            {
                target = Policy.ResolveBelow(targetDir, relative, FileAccessKind.Create);
            }
            catch (FileAccessDeniedException)
            {
                return Fail("Destination outside allowed folders");
            }

            var check = Policy.Check(sourceFull, FileAccessKind.Read);
            var canonicalSource = check.Allowed && check.FullPath is not null ? check.FullPath : sourceFull;
            var unchanged = string.Equals(target, canonicalSource, StringComparison.Ordinal) || string.Equals(target, sourceFull, StringComparison.Ordinal);
            var caseOnly = !unchanged && string.Equals(target, canonicalSource, StringComparison.OrdinalIgnoreCase);
            var conflict = !unchanged && Exists(target) && !(caseOnly && !ExistsWithExactName(target));
            return new RenameTarget(sourcePath, target, unchanged, caseOnly, conflict, null, warnings);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return Fail(ex.Message);
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Case-only rename: true if ANOTHER entry with exactly the target spelling exists (case-sensitive file system).</summary>
    private static bool ExistsWithExactName(string target)
    {
        var dir = Path.GetDirectoryName(target);
        var file = Path.GetFileName(target);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return false;
        }

        return Directory.EnumerateFileSystemEntries(dir).Any(e => string.Equals(Path.GetFileName(e), file, StringComparison.Ordinal));
    }

    private static bool UsesUtf16Budget(RenamePlatform platform) =>
        platform == RenamePlatform.Windows || (platform == RenamePlatform.Auto && OperatingSystem.IsWindows());

    /// <summary>A backslash would be read as a path separator by the containment check; the default value replacement maps it to '-'.</summary>
    private static string CleanBackslash(string part) => part.Replace('\\', '-');

    internal static (string Stem, string Extension) SplitExtension(string fileName)
    {
        var leading = 0;
        while (leading < fileName.Length && fileName[leading] == '.')
        {
            leading++;
        }

        var dot = fileName.LastIndexOf('.');
        return dot >= leading
            ? (fileName[..dot], fileName[dot..])
            : (fileName, "");
    }

    /// <summary>
    /// R-8: shortens <paramref name="text"/> on a grapheme boundary so that text + suffix fits the component budget (UTF-8 bytes,
    /// UTF-16 units on Windows). Trailing spaces/periods that the cut exposes are removed again on strict platforms.
    /// </summary>
    private static string Fit(string text, string suffix, bool utf16, RenamePlatform platform)
    {
        int Measure(string s) => utf16 ? s.Length : Encoding.UTF8.GetByteCount(s);

        if (Measure(text) + Measure(suffix) <= MaxComponent)
        {
            return text;
        }

        var budget = MaxComponent - Measure(suffix);
        if (budget <= 0)
        {
            return text;
        }

        var cut = FileNameSanitizer.FirstGraphemes(text, candidate => Measure(candidate) <= budget);
        return FileNameSanitizer.TrimTrailingForStrict(cut, platform).TrimEnd();
    }
}
