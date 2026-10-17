using ComicBaeqqer.Web.Services.Layout;

namespace ComicBaeqqer.Web.Components.Layout;

/// <summary>Resolves the circuit's <see cref="LayoutController"/>; components outside a registered host get a private in-memory one.</summary>
internal static class LayoutAccess
{
    /// <summary>Returns the registered controller, or a new private one (stored in <paramref name="fallback"/>).</summary>
    public static LayoutController Resolve(IServiceProvider services, ref LayoutController? fallback) =>
        services.GetService(typeof(LayoutController)) as LayoutController ?? (fallback ??= new LayoutController());
}
