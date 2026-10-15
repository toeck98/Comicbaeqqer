using System.Runtime.CompilerServices;

namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Default <see cref="IComicFileScanner"/> (module core-filesystem).</summary>
public sealed class ComicFileScanner : IComicFileScanner
{
    /// <summary>Creates the scanner.</summary>
    public ComicFileScanner(IFileAccessPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>The policy used for every check.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public async IAsyncEnumerable<ScanItem> ScanAsync(IEnumerable<string> paths, ScanOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var extensions = new HashSet<string>(options.Extensions.Select(NormalizeExtension), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(PathText.Comparer);

        foreach (var input in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();

            if (string.IsNullOrWhiteSpace(input))
            {
                yield return new ScanItem(input ?? "", "empty path");
                continue;
            }

            // Glob characters are literal (#449): paths are never interpreted as patterns.
            var isDirectory = SafeExists(input, directory: true);
            var isFile = !isDirectory && SafeExists(input, directory: false);
            if (!isDirectory && !isFile)
            {
                yield return new ScanItem(input, "path does not exist");
                continue;
            }

            var check = Policy.Check(input, isDirectory ? FileAccessKind.List : FileAccessKind.Read);
            if (!check.Allowed)
            {
                yield return new ScanItem(input, check.DenialReason);
                continue;
            }

            var full = check.FullPath!;
            if (isFile)
            {
                if (Matches(full, extensions) && seen.Add(full))
                {
                    yield return new ScanItem(full);
                }

                continue;
            }

            if (options.DirectoriesAsComics)
            {
                if (seen.Add(full))
                {
                    yield return new ScanItem(full);
                }

                continue;
            }

            if (!options.Recursive)
            {
                foreach (var item in ListFiles(full, extensions, seen, cancellationToken).Items)
                {
                    yield return item;
                }

                continue;
            }

            var pending = new Stack<string>();
            pending.Push(full);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                var directory = pending.Pop();
                var listing = ListFiles(directory, extensions, seen, cancellationToken);
                foreach (var item in listing.Items)
                {
                    yield return item;
                }

                // Reverse so the stack pops sub directories in natural order (top-down, depth first).
                for (var i = listing.Directories.Count - 1; i >= 0; i--)
                {
                    pending.Push(listing.Directories[i]);
                }
            }
        }
    }

    private static string NormalizeExtension(string extension) =>
        extension.Length == 0 || extension[0] == '.' ? extension : "." + extension;

    private static bool Matches(string path, HashSet<string> extensions) =>
        extensions.Count == 0 || extensions.Contains(Path.GetExtension(path));

    private static bool SafeExists(string path, bool directory)
    {
        try
        {
            return directory ? Directory.Exists(path) : File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Lists one directory: matching files (validated by the policy, natural order) and real sub directories (links are not followed).</summary>
    private Listing ListFiles(string directory, HashSet<string> extensions, HashSet<string> seen, CancellationToken cancellationToken)
    {
        var items = new List<ScanItem>();
        var directories = new List<string>();
        var files = new List<string>();
        try
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false,
                MatchType = MatchType.Simple,
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo)
                {
                    if (!IsLink(entry))
                    {
                        directories.Add(entry.FullName);
                    }
                }
                else
                {
                    files.Add(entry.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            items.Add(new ScanItem(directory, "directory cannot be read: " + ex.Message));
            return new Listing(items, directories);
        }

        files.Sort((a, b) => PathText.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
        directories.Sort((a, b) => PathText.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));

        var accepted = new List<ScanItem>();
        foreach (var file in files)
        {
            if (!Matches(file, extensions))
            {
                continue;
            }

            var check = Policy.Check(file, FileAccessKind.Read);
            if (!check.Allowed)
            {
                accepted.Add(new ScanItem(file, check.DenialReason));
            }
            else if (seen.Add(check.FullPath!))
            {
                accepted.Add(new ScanItem(check.FullPath!));
            }
        }

        // Sub directories are validated when they are listed themselves; denied ones are reported here and not descended into.
        var allowedDirectories = new List<string>();
        foreach (var sub in directories)
        {
            var check = Policy.Check(sub, FileAccessKind.List);
            if (check.Allowed)
            {
                allowedDirectories.Add(check.FullPath!);
            }
            else
            {
                accepted.Add(new ScanItem(sub, check.DenialReason));
            }
        }

        items.AddRange(accepted);
        return new Listing(items, allowedDirectories);
    }

    private static bool IsLink(FileSystemInfo info)
    {
        try
        {
            return info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private sealed record Listing(List<ScanItem> Items, List<string> Directories);
}
