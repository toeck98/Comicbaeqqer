using System.Globalization;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Builds the image endpoint URLs used by components (docs/plans/02-dateiexplorer.md "Thumbnails": requests carry root name +
/// relative path, every request is re-checked against IFileAccessPolicy by the endpoint). Complete implementation (FROZEN,
/// routes must match EndpointRouteBuilderExtensions).
/// </summary>
public interface IImageUrlBuilder
{
    /// <summary><c>/api/page?root=..&amp;path=..&amp;index=..&amp;w=..</c> – page image (archive index), optionally scaled.</summary>
    string PageUrl(FileLocation file, int archiveIndex, int? width = null);

    /// <summary><c>/api/thumb?root=..&amp;path=..&amp;w=..</c> – cover thumbnail (explorer tiles, editor cover).</summary>
    string ThumbUrl(FileLocation file, int? width = null);

    /// <summary><c>/api/images/remote?url=..</c> – remote cover through the image cache (allow-list checked by the endpoint).</summary>
    string RemoteImageUrl(string url);
}

/// <summary>Default <see cref="IImageUrlBuilder"/> (complete).</summary>
public sealed class ImageUrlBuilder : IImageUrlBuilder
{
    /// <inheritdoc />
    public string PageUrl(FileLocation file, int archiveIndex, int? width = null) =>
        $"/api/page?root={Uri.EscapeDataString(file.RootName)}&path={Uri.EscapeDataString(file.RelativePath)}&index={archiveIndex.ToString(CultureInfo.InvariantCulture)}{Width(width)}";

    /// <inheritdoc />
    public string ThumbUrl(FileLocation file, int? width = null) =>
        $"/api/thumb?root={Uri.EscapeDataString(file.RootName)}&path={Uri.EscapeDataString(file.RelativePath)}{Width(width)}";

    /// <inheritdoc />
    public string RemoteImageUrl(string url) => "/api/images/remote?url=" + Uri.EscapeDataString(url);

    private static string Width(int? width) => width is null ? "" : "&w=" + width.Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Who is using the circuit (job owner, log context). Scoped. Module web-explorer-editor.</summary>
public interface IUserContext
{
    /// <summary>User name ("Windows" auth) or "anonym" (display: job owner, log context).</summary>
    Task<string> GetUserNameAsync();

    /// <summary>
    /// Owner key for projects (plan 03 "Mehrbenutzer"): the authenticated user name with Windows authentication, null without
    /// authentication (= projects shared by everybody). Pass it to IProjectStore.GetProjectsAsync / CreateAsync / DuplicateAsync;
    /// never pass the display name "anonym".
    /// </summary>
    Task<string?> GetProjectOwnerAsync();
}

/// <summary>Default <see cref="IUserContext"/> (complete).</summary>
public sealed class UserContext : IUserContext
{
    private readonly AuthenticationStateProvider? _auth;

    /// <summary>Creates the context.</summary>
    public UserContext(IServiceProvider services)
    {
        _auth = services.GetService<AuthenticationStateProvider>();
    }

    /// <inheritdoc />
    public async Task<string> GetUserNameAsync()
    {
        if (_auth is null)
        {
            return "anonym";
        }

        // UserContext reads authentication state on demand and never caches it across calls.
#pragma warning disable BL0013
        var state = await _auth.GetAuthenticationStateAsync().ConfigureAwait(false);
#pragma warning restore BL0013
        return state.User.Identity?.IsAuthenticated == true ? state.User.Identity.Name ?? "anonym" : "anonym";
    }

    /// <inheritdoc />
    public async Task<string?> GetProjectOwnerAsync()
    {
        if (_auth is null)
        {
            return null;
        }

#pragma warning disable BL0013
        var state = await _auth.GetAuthenticationStateAsync().ConfigureAwait(false);
#pragma warning restore BL0013
        return state.User.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(state.User.Identity.Name) ? state.User.Identity.Name : null;
    }
}

/// <summary>ASP.NET Data Protection based <see cref="ISecretProtector"/> for API keys in settings.json (module web-explorer-editor).</summary>
public sealed class DataProtectionSecretProtector : ISecretProtector
{
    /// <summary>Creates the protector.</summary>
    public DataProtectionSecretProtector(IDataProtectionProvider provider)
    {
        Provider = provider;
    }

    /// <summary>Provider.</summary>
    public IDataProtectionProvider Provider { get; }

    /// <inheritdoc />
    public string? Protect(string? plaintext) =>
        string.IsNullOrEmpty(plaintext) ? plaintext : Prefix + Provider.CreateProtector(Purpose).Protect(plaintext);

    /// <inheritdoc />
    public string? Unprotect(string? protectedText)
    {
        if (string.IsNullOrEmpty(protectedText) || !protectedText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return protectedText; // legacy / hand-edited plain text value
        }

        try
        {
            return Provider.CreateProtector(Purpose).Unprotect(protectedText[Prefix.Length..]);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null; // key ring lost: the key must be entered again, never crash
        }
    }

    private const string Prefix = "dp:";

    private const string Purpose = "ComicBaeqqer.Settings.Secrets";
}
