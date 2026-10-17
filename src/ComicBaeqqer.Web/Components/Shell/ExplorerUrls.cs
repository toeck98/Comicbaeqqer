using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Builds and parses explorer URLs (<c>/explorer/{root}/{**path}</c>, relative to the root NAME, never the server path).</summary>
public static class ExplorerUrls
{
    /// <summary>Explorer URL of a folder.</summary>
    public static string For(FileLocation folder)
    {
        var url = "/explorer/" + Uri.EscapeDataString(folder.RootName);
        if (folder.RelativePath.Length > 0)
        {
            url += "/" + string.Join('/', folder.RelativePath.Split('/').Select(Uri.EscapeDataString));
        }

        return url;
    }

    /// <summary>Query switch that opens a folder with "Unterordner einbeziehen" (context menu "Mit Unterordnern anzeigen").</summary>
    public const string SubfoldersQuery = "unterordner=1";

    /// <summary>Query part that makes the explorer page run an action after opening the folder (e.g. "autotag").</summary>
    public static string IntentQuery(string intent) => "aktion=" + Uri.EscapeDataString(intent);

    /// <summary>Query string (with leading "?") that pre-selects a folder scope on the check pages (duplicates, quality, gaps, image cleanup).</summary>
    public static string FolderQuery(FileLocation folder) =>
        "?freigabe=" + Uri.EscapeDataString(folder.RootName) + (folder.RelativePath.Length > 0 ? "&ordner=" + Uri.EscapeDataString(folder.RelativePath) : "");

    /// <summary>Folder from the <c>freigabe</c>/<c>ordner</c> query values of <see cref="FolderQuery"/>; null when no root is given.</summary>
    public static FileLocation? FromQuery(string? root, string? folder) =>
        string.IsNullOrWhiteSpace(root) ? null : new FileLocation(root, (folder ?? "").Trim('/', '\\'));

    /// <summary>Location from the route values; null when no root is given. Policy validation happens in the browser service.</summary>
    public static FileLocation? Parse(string? root, string? path)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        return new FileLocation(root, (path ?? "").Trim('/'));
    }

    /// <summary>Breadcrumb segments (root first) with the location each one navigates to.</summary>
    public static IReadOnlyList<(string Text, FileLocation Location)> Breadcrumb(FileLocation folder)
    {
        var current = new FileLocation(folder.RootName, "");
        var result = new List<(string, FileLocation)> { (folder.RootName, current) };
        if (folder.RelativePath.Length > 0)
        {
            foreach (var segment in folder.RelativePath.Split('/'))
            {
                current = current.Combine(segment);
                result.Add((segment, current));
            }
        }

        return result;
    }
}
