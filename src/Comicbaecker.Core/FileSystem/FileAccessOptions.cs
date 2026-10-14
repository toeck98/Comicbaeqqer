namespace Comicbaecker.Core.FileSystem;

/// <summary>
/// <c>Comicbaecker:FileAccess</c> admin configuration (docs/ARCHITECTURE.md "Configuration", KI-REQ-07).
/// Only paths inside <see cref="Roots"/> can be browsed, read, written, renamed to or exported to.
/// No roots = no file access at all (deny by default).
/// </summary>
public sealed class FileAccessOptions
{
    /// <summary>Configured library roots. Order = display order in the folder picker.</summary>
    public List<FileRootOptions> Roots { get; set; } = [];

    /// <summary>
    /// When false (default) symlinks/junctions whose final target resolves outside every root are denied
    /// (the target is resolved with <c>FileSystemInfo.ResolveLinkTarget(returnFinalTarget: true)</c> and re-checked).
    /// </summary>
    public bool FollowSymlinksOutsideRoots { get; set; }

    /// <summary>Show hidden files/directories (dot files, Hidden attribute) in the file browser. Default false.</summary>
    public bool ShowHiddenFiles { get; set; }
}

/// <summary>One configured root (<c>{ "Name": "Comics", "Path": "D:\\Comics", "ReadOnly": false }</c>).</summary>
public sealed class FileRootOptions
{
    /// <summary>Display name, unique (case-insensitive). Used in display paths <c>"Name:/relative/path"</c>.</summary>
    public string Name { get; set; } = "";

    /// <summary>Absolute directory path (local path or UNC share).</summary>
    public string Path { get; set; } = "";

    /// <summary>When true nothing below this root may be written, renamed, deleted or created.</summary>
    public bool ReadOnly { get; set; }
}
