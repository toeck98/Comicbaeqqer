using System.Runtime.CompilerServices;

namespace ComicBaeqqer.Web.Tests;

internal static class TestDefaults
{
    /// <summary>Generous bUnit wait timeout so WaitFor* helpers survive heavy parallel load.</summary>
    [ModuleInitializer]
    internal static void Init() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(15);
}

internal static class StableClickExtensions
{
    /// <summary>
    /// Clicks the element matching <paramref name="selector"/>. bUnit snapshots only the root component, so child components that
    /// re-render on their own leave stale event handler ids in the snapshot; refresh the root, look up and click atomically on the
    /// renderer dispatcher and retry (the failed attempt never reached a handler) until the timeout.
    /// </summary>
    internal static async Task StableClickAsync<T>(this IRenderedComponent<T> cut, string selector, int timeoutMs = 20000)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            try
            {
                await cut.InvokeAsync(() =>
                {
                    cut.Render();
                    return cut.Find(selector).ClickAsync(new());
                });
                return;
            }
            catch (Exception ex) when (DateTime.UtcNow < end && ex is ArgumentException or Bunit.Rendering.UnknownEventHandlerIdException or Bunit.ElementNotFoundException)
            {
                await Task.Delay(25, Xunit.TestContext.Current.CancellationToken);
            }
        }
    }
}
