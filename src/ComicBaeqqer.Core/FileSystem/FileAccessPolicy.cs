using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Default <see cref="IFileAccessPolicy"/> built from <see cref="FileAccessOptions"/> (module core-filesystem).</summary>
public sealed class FileAccessPolicy : IFileAccessPolicy
{
    private readonly ILogger<FileAccessPolicy> _logger;

    /// <summary>Validates the configured roots (absolute, existing, unique names; logs warnings for invalid ones).</summary>
    public FileAccessPolicy(IOptions<FileAccessOptions> options, ILogger<FileAccessPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        Options = options.Value;
        // core-filesystem: build the canonical root list here (docs/ARCHITECTURE.md "Configuration", KI-REQ-07).
        Roots = [];
    }

    /// <summary>The bound options.</summary>
    public FileAccessOptions Options { get; }

    /// <inheritdoc />
    public IReadOnlyList<FileRoot> Roots { get; }

    /// <inheritdoc />
    public bool HasRoots => Roots.Any(r => r.Available);

    /// <inheritdoc />
    public bool ShowHiddenFiles => Options.ShowHiddenFiles;

    /// <inheritdoc />
    public PathCheckResult Check(string path, FileAccessKind kind) =>
        throw new NotImplementedException("core-filesystem: see docs/ARCHITECTURE.md Cross-cutting rules, docs/spec/10-known-github-issues.md KI-REQ-07");

    /// <inheritdoc />
    public string EnsureAllowed(string path, FileAccessKind kind) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/10-known-github-issues.md KI-REQ-07");

    /// <inheritdoc />
    public FileRoot? FindRoot(string fullPath) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/10-known-github-issues.md KI-REQ-07");

    /// <inheritdoc />
    public PathCheckResult Resolve(FileLocation location, FileAccessKind kind) =>
        throw new NotImplementedException("core-filesystem: see docs/plans/02-dateiexplorer.md (Dateisystem-Zugriff), KI-REQ-07");

    /// <inheritdoc />
    public FileLocation? ToLocation(string fullPath) =>
        throw new NotImplementedException("core-filesystem: see docs/plans/02-dateiexplorer.md, docs/plans/03-projektansicht.md (Speicherung)");

    /// <inheritdoc />
    public string ResolveBelow(string targetDirectory, string relativePath, FileAccessKind kind) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §7.3, SRC-10, B-27");

    /// <inheritdoc />
    public string ToDisplayPath(string fullPath) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/02-utils-issuestring-publishers.md §1.11");

    /// <inheritdoc />
    public string? FromDisplayPath(string displayPath) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/02-utils-issuestring-publishers.md §1.11");

    /// <inheritdoc />
    public string? GetWriteBlockReason(string fullPath)
    {
        _logger.LogTrace("Write check for {Path}", fullPath);
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §4.5");
    }
}
