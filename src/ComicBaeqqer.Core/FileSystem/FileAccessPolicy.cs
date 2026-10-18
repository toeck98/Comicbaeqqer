using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Default <see cref="IFileAccessPolicy"/> built from <see cref="FileAccessOptions"/> (module core-filesystem).</summary>
public sealed class FileAccessPolicy : IFileAccessPolicy
{
    private const int MaxLinkDepth = 8;

    private readonly ILogger<FileAccessPolicy> _logger;
    private readonly Lazy<IReadOnlyList<FileRoot>> _roots;

    /// <summary>
    /// Creates the policy. The constructor does no I/O; the configured roots are validated (absolute, unique names,
    /// existing directory) on first use and invalid ones are logged and skipped.
    /// </summary>
    public FileAccessPolicy(IOptions<FileAccessOptions> options, ILogger<FileAccessPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        Options = options.Value;
        _roots = new Lazy<IReadOnlyList<FileRoot>>(BuildRoots, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The bound options.</summary>
    public FileAccessOptions Options { get; }

    /// <inheritdoc />
    public IReadOnlyList<FileRoot> Roots => _roots.Value;

    /// <inheritdoc />
    public bool HasRoots => Roots.Any(r => r.Available);

    /// <inheritdoc />
    public bool ShowHiddenFiles => Options.ShowHiddenFiles;

    /// <inheritdoc />
    public PathCheckResult Check(string path, FileAccessKind kind)
    {
        try
        {
            return CheckCore(path, kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return PathCheckResult.Deny(null, "path could not be evaluated: " + ex.Message);
        }
    }

    /// <inheritdoc />
    public PathCheckResult CheckWritableDirectory(string path)
    {
        try
        {
            return CheckWritableDirectoryCore(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return PathCheckResult.Deny(null, "path could not be evaluated: " + ex.Message);
        }
    }

    /// <inheritdoc />
    public PathCheckResult ResolveWritableDirectory(FileLocation location) => ResolveCore(location, CheckWritableDirectory);

    /// <inheritdoc />
    public string EnsureAllowed(string path, FileAccessKind kind)
    {
        var result = Check(path, kind);
        if (!result.Allowed)
        {
            throw new FileAccessDeniedException(path ?? "", result.DenialReason ?? "denied");
        }

        return result.FullPath!;
    }

    /// <inheritdoc />
    public FileRoot? FindRoot(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Contains('\0'))
        {
            return null;
        }

        try
        {
            return FindRootCanonical(PathText.TrimTrailingSeparators(Path.GetFullPath(fullPath)));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public PathCheckResult Resolve(FileLocation location, FileAccessKind kind) => ResolveCore(location, path => Check(path, kind));

    /// <summary>Shared location rules of <see cref="Resolve"/> and <see cref="ResolveWritableDirectory"/>; <paramref name="check"/> checks the combined absolute path.</summary>
    private PathCheckResult ResolveCore(FileLocation location, Func<string, PathCheckResult> check)
    {
        ArgumentNullException.ThrowIfNull(location);
        var root = Roots.FirstOrDefault(r => string.Equals(r.Name, location.RootName, StringComparison.OrdinalIgnoreCase));
        if (root is null)
        {
            return PathCheckResult.Deny(null, "unknown root '" + location.RootName + "'");
        }

        var relative = location.RelativePath ?? "";
        if (relative.Length == 0)
        {
            return check(root.FullPath);
        }

        foreach (var segment in relative.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                return PathCheckResult.Deny(null, "relative path must not contain empty, '.' or '..' segments", root);
            }

            if (segment.Contains('\0') || (OperatingSystem.IsWindows() && (segment.Contains(':') || segment.Contains('\\'))))
            {
                return PathCheckResult.Deny(null, "relative path contains invalid characters (':' / '\\' / NUL)", root);
            }
        }

        var result = check(Path.Combine(root.FullPath, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (result.Allowed && result.Root is not null && !string.Equals(result.Root.Name, root.Name, StringComparison.OrdinalIgnoreCase))
        {
            // Overlapping roots: the longest matching root wins, but the location addressed the other one.
            return PathCheckResult.Deny(result.FullPath, "location resolves into a different root", root);
        }

        return result;
    }

    /// <inheritdoc />
    public FileLocation? ToLocation(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Contains('\0'))
        {
            return null;
        }

        try
        {
            var full = PathText.TrimTrailingSeparators(Path.GetFullPath(fullPath));
            var root = FindRootCanonical(full);
            if (root is null)
            {
                return null;
            }

            var relative = full[root.FullPath.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return new FileLocation(root.Name, relative.Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/'));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public string ResolveBelow(string targetDirectory, string relativePath, FileAccessKind kind)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new FileAccessDeniedException(relativePath ?? "", "empty entry name");
        }

        if (relativePath.Contains('\0'))
        {
            throw new FileAccessDeniedException(relativePath, "NUL character in entry name");
        }

        if (relativePath[0] is '/' or '\\')
        {
            throw new FileAccessDeniedException(relativePath, "absolute entry name not allowed");
        }

        // Both '/' and '\' separate segments (archive entries are not trusted to use the platform separator).
        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new FileAccessDeniedException(relativePath, "entry name has no path segments");
        }

        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                throw new FileAccessDeniedException(relativePath, "'.' and '..' segments are not allowed");
            }

            if (segment.Contains(':'))
            {
                if (OperatingSystem.IsWindows())
                {
                    throw new FileAccessDeniedException(relativePath, "drive letters and alternate data streams are not allowed");
                }
            }
        }

        var targetFull = EnsureAllowed(targetDirectory, FileAccessKind.List);
        var combined = PathText.TrimTrailingSeparators(Path.GetFullPath(Path.Combine(targetFull, string.Join(Path.DirectorySeparatorChar, segments))));
        if (!PathText.IsEqualOrBelow(combined, targetFull) || string.Equals(combined, targetFull, PathText.Comparison))
        {
            throw new FileAccessDeniedException(relativePath, "entry name escapes the target directory");
        }

        return EnsureAllowed(combined, kind);
    }

    /// <inheritdoc />
    public string ToDisplayPath(string fullPath)
    {
        var location = ToLocation(fullPath);
        if (location is not null)
        {
            return location.ToString();
        }

        // Never reveal absolute server paths: show only the last segment.
        var name = string.IsNullOrEmpty(fullPath) ? "" : Path.GetFileName(PathText.TrimTrailingSeparators(fullPath));
        return "(outside library)/" + name;
    }

    /// <inheritdoc />
    public string? FromDisplayPath(string displayPath)
    {
        if (string.IsNullOrEmpty(displayPath))
        {
            return null;
        }

        var index = displayPath.IndexOf(":/", StringComparison.Ordinal);
        if (index <= 0)
        {
            return null;
        }

        var name = displayPath[..index];
        var relative = displayPath[(index + 2)..].Trim('/');
        var result = Resolve(new FileLocation(name, relative), FileAccessKind.Read);
        return result.Allowed ? result.FullPath : null;
    }

    /// <inheritdoc />
    public string? GetWriteBlockReason(string fullPath)
    {
        _logger.LogTrace("Write check for {Path}", fullPath);
        var check = Check(fullPath, FileAccessKind.Write);
        if (!check.Allowed)
        {
            return check.DenialReason;
        }

        var file = new FileInfo(check.FullPath!);
        // An atomic replace by another operation (File.Replace) briefly makes the name unresolvable: re-check before
        // reporting the file as missing.
        for (var attempt = 0; !file.Exists && attempt < 10; attempt++)
        {
            Thread.Sleep(20);
            file.Refresh();
        }

        if (!file.Exists)
        {
            return "file does not exist";
        }

        if ((file.Attributes & FileAttributes.ReadOnly) != 0)
        {
            return "file is read-only";
        }

        var directory = file.DirectoryName;
        if (directory is null)
        {
            return "file has no parent directory";
        }

        var probe = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".probe.tmp");
        var probeCheck = Check(probe, FileAccessKind.Create);
        if (!probeCheck.Allowed)
        {
            return probeCheck.DenialReason;
        }

        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "directory does not accept new files (needed for the atomic rewrite): " + ex.Message;
        }

        return null;
    }

    private PathCheckResult CheckCore(string path, FileAccessKind kind)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return PathCheckResult.Deny(null, "empty path");
        }

        if (path.Contains('\0'))
        {
            return PathCheckResult.Deny(null, "NUL character in path");
        }

        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith("//?/", StringComparison.Ordinal) || path.StartsWith("//./", StringComparison.Ordinal)))
        {
            return PathCheckResult.Deny(null, "device and extended-length path prefixes are not allowed");
        }

        var segments = PathText.SegmentsAfterPrefix(path).ToList();
        if (segments.Contains(".."))
        {
            return PathCheckResult.Deny(null, "'..' not allowed");
        }

        if (OperatingSystem.IsWindows())
        {
            if (segments.Any(s => s.Contains(':')))
            {
                return PathCheckResult.Deny(null, "alternate data streams are not allowed");
            }

            if (segments.Any(PathText.IsDeviceName))
            {
                return PathCheckResult.Deny(null, "reserved device name");
            }
        }

        var full = PathText.TrimTrailingSeparators(Path.GetFullPath(path));
        var root = FindRootCanonical(full);
        if (root is null)
        {
            return PathCheckResult.Deny(full, "outside configured roots");
        }

        if (!root.Available)
        {
            return PathCheckResult.Deny(full, "root is not available", root);
        }

        var isRoot = string.Equals(full, root.FullPath, PathText.Comparison);
        if (kind is FileAccessKind.Write or FileAccessKind.Create or FileAccessKind.Delete)
        {
            if (root.ReadOnly)
            {
                return PathCheckResult.Deny(full, "root is read-only", root);
            }

            if (isRoot)
            {
                return PathCheckResult.Deny(full, "the root directory itself cannot be modified", root);
            }
        }

        if (!Options.FollowSymlinksOutsideRoots)
        {
            var linkProblem = CheckLinks(full, root, kind, 0);
            if (linkProblem is not null)
            {
                return PathCheckResult.Deny(full, linkProblem, root);
            }
        }

        return PathCheckResult.Allow(full, root);
    }

    /// <summary>
    /// Plan 12 12.2: the read/list checks of <see cref="CheckCore"/>, plus "root is read-only" and the write rules for symlink
    /// targets; the root directory itself is allowed (it receives entries, it is not modified).
    /// </summary>
    private PathCheckResult CheckWritableDirectoryCore(string path)
    {
        var result = CheckCore(path, FileAccessKind.List);
        if (!result.Allowed || result.Root is null || result.FullPath is null)
        {
            return result;
        }

        if (result.Root.ReadOnly)
        {
            return PathCheckResult.Deny(result.FullPath, "root is read-only", result.Root);
        }

        if (!Options.FollowSymlinksOutsideRoots)
        {
            // Entries created below a link land in its target: a link into a read-only root is not writable.
            var linkProblem = CheckLinks(result.FullPath, result.Root, FileAccessKind.Create, 0);
            if (linkProblem is not null)
            {
                return PathCheckResult.Deny(result.FullPath, linkProblem, result.Root);
            }
        }

        return result;
    }

    /// <summary>Walks every existing component below the root; links must resolve (finally) into a root. Returns a denial reason or null.</summary>
    private string? CheckLinks(string full, FileRoot root, FileAccessKind kind, int depth)
    {
        if (depth > MaxLinkDepth)
        {
            return "too many nested symlinks";
        }

        var relative = full[root.FullPath.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (relative.Length == 0)
        {
            return null;
        }

        var current = root.FullPath;
        foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            var info = new FileInfo(current);
            string? linkTarget;
            try
            {
                linkTarget = info.LinkTarget;
            }
            catch (IOException)
            {
                linkTarget = null;
            }

            if (linkTarget is null)
            {
                if (!info.Exists && !Directory.Exists(current))
                {
                    return null; // nothing below a missing component can be a link
                }

                continue;
            }

            FileSystemInfo? target;
            try
            {
                target = info.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (IOException)
            {
                return "symlink target cannot be resolved";
            }

            if (target is null)
            {
                return "symlink target cannot be resolved";
            }

            var targetFull = PathText.TrimTrailingSeparators(Path.GetFullPath(target.FullName));
            var targetRoot = FindRootCanonical(targetFull);
            if (targetRoot is null)
            {
                return "symlink target outside roots";
            }

            if (kind is FileAccessKind.Write or FileAccessKind.Create or FileAccessKind.Delete && targetRoot.ReadOnly)
            {
                return "symlink target is in a read-only root";
            }

            var nested = CheckLinks(targetFull, targetRoot, kind, depth + 1);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private FileRoot? FindRootCanonical(string full)
    {
        FileRoot? best = null;
        foreach (var root in Roots)
        {
            if (PathText.IsEqualOrBelow(full, root.FullPath) && (best is null || root.FullPath.Length > best.FullPath.Length))
            {
                best = root;
            }
        }

        return best;
    }

    private IReadOnlyList<FileRoot> BuildRoots()
    {
        var result = new List<FileRoot>();
        try
        {
            foreach (var option in Options.Roots ?? [])
            {
                if (option is null || string.IsNullOrWhiteSpace(option.Name))
                {
                    _logger.LogWarning("Ignoring file root without a name");
                    continue;
                }

                if (result.Any(r => string.Equals(r.Name, option.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogWarning("Ignoring file root '{Name}': duplicate name", option.Name);
                    continue;
                }

                string full;
                try
                {
                    if (string.IsNullOrWhiteSpace(option.Path) || option.Path.Contains('\0') || !Path.IsPathFullyQualified(option.Path)
                        || PathText.SegmentsAfterPrefix(option.Path).Contains(".."))
                    {
                        _logger.LogWarning("Ignoring file root '{Name}': path must be absolute without '..'", option.Name);
                        continue;
                    }

                    full = PathText.TrimTrailingSeparators(Path.GetFullPath(option.Path));
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
                {
                    _logger.LogWarning(ex, "Ignoring file root '{Name}': invalid path", option.Name);
                    continue;
                }

                bool exists;
                try
                {
                    exists = Directory.Exists(full);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    exists = false;
                }

                if (!exists)
                {
                    _logger.LogWarning("File root '{Name}' is not available (directory does not exist or is not accessible)", option.Name);
                }

                result.Add(new FileRoot(option.Name.Trim(), full, option.ReadOnly, exists));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate the configured file roots");
        }

        return result;
    }
}
