using System.Globalization;
using ComicBaeqqer.Tagging.Updates;
using Ganss.Xss;
using Markdig;

namespace ComicBaeqqer.Web.Components.Settings;

/// <summary>
/// German texts and rendering of the version area (settings tab "System", header notice; plan 16 16.2, U3). Pure functions, tested without a browser.
/// </summary>
internal static class UpdateText
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().UseAutoLinks().Build();
    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    /// <summary>Name of the hosting kind.</summary>
    public static string Hosting(HostingKind kind) => kind switch
    {
        HostingKind.Docker => "Docker-Container",
        HostingKind.Development => "Entwicklung (dotnet run)",
        _ => "Nativ (Dienst oder Programmordner)",
    };

    /// <summary>"20.11.2026" (local time); "–" when unknown.</summary>
    public static string Date(DateTimeOffset? value) =>
        value is { } v ? v.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "–";

    /// <summary>"07.12.2026 12:30" (local time); "–" when unknown.</summary>
    public static string Timestamp(DateTimeOffset? value) =>
        value is { } v ? v.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "–";

    /// <summary>The user skipped exactly this version (<c>Ui.DontNotifyAboutThisVersion</c>).</summary>
    public static bool IsSkipped(string? skipped, string version) => SemanticVersion.SameVersion(skipped, version);

    /// <summary>True when the release is newer than the installed version.</summary>
    public static bool IsNewer(InstalledVersionInfo installed, ReleaseInfo release) =>
        release.Semantic is { } latest && installed.Semantic is { } current && latest > current;

    /// <summary>True when the release is the installed version.</summary>
    public static bool IsInstalled(InstalledVersionInfo installed, ReleaseInfo release) =>
        release.Semantic is { } latest && installed.Semantic is { } current && latest == current;

    /// <summary>Docker image without tag, e.g. <c>ghcr.io/toeck98/comicbaeqqer</c> (the owner of the update repository, lower case as ghcr.io demands).</summary>
    public static string DockerImage(string repository)
    {
        var owner = (repository ?? "").Split('/')[0].Trim().ToLowerInvariant();
        return "ghcr.io/" + (owner.Length > 0 ? owner : "toeck98") + "/comicbaeqqer";
    }

    /// <summary>The text is an absolute https address (release pages come from the network; only such links are rendered).</summary>
    public static bool IsHttps(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>"v0.2.0" for "0.2.0" (the version is shown with a "v" everywhere).</summary>
    public static string V(string version) => "v" + version;

    /// <summary>Address of the hosting instructions in the repository.</summary>
    public static string HostingDocumentUrl(string repository) => $"https://github.com/{repository}/blob/main/docs/HOSTING.md";

    /// <summary>
    /// What to do to get a release, as long as the one-click update does not exist (steps U7/U8): Docker = switch the tag, native = unpack and
    /// switch <c>current</c> (docs/HOSTING.md), development = nothing.
    /// </summary>
    public static string InstallHint(HostingKind hosting, string repository, ReleaseInfo release) => hosting switch
    {
        HostingKind.Docker => $"Docker: In der docker-compose.yml das Image auf {DockerImage(repository)}:{release.Version} setzen und danach „docker compose pull && docker compose up -d“ ausführen. Zurück geht es mit dem alten Tag.",
        HostingKind.Development => "In der Entwicklungsumgebung gibt es keine Versionsverwaltung; die neue Version wird aus dem Quellcode gebaut.",
        _ => $"Das Ein-Klick-Update ist noch nicht verfügbar. Bis dahin: das Archiv von der Release-Seite laden, nach releases/v{release.Version} entpacken, „current“ umlegen und den Dienst neu starten (siehe Hosting-Anleitung).",
    };

    /// <summary>Markdown of a release text as sanitised HTML: raw HTML in the text is not accepted, scripts and handlers are removed, images are dropped, links open in a new tab.</summary>
    public static string Notes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "";
        }

        var html = Markdown.ToHtml(markdown.ReplaceLineEndings("\n"), Pipeline);
        lock (Sanitizer)
        {
            return Sanitizer.Sanitize(html);
        }
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedTags.Remove("img"); // release texts must not load images from other servers
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is AngleSharp.Html.Dom.IHtmlAnchorElement anchor)
            {
                anchor.SetAttribute("target", "_blank");
                anchor.SetAttribute("rel", "noopener noreferrer");
            }
        };
        return sanitizer;
    }
}
