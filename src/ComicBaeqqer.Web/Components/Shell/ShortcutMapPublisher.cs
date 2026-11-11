using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>
/// Keeps <see cref="Shortcuts.Active"/> (used for tooltips and the help) in step with the saved keyboard settings (plan 15 15.8). The
/// settings are server-wide, so one static map is enough. The constructor does no I/O; the map is applied when the host starts and after
/// every settings change.
/// </summary>
public sealed class ShortcutMapPublisher(ISettingsStore settings) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        settings.Changed += OnChanged;
        Apply(settings.Current);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnChanged;
        return Task.CompletedTask;
    }

    private static void OnChanged(object? sender, AppSettings current) => Apply(current);

    private static void Apply(AppSettings current) => Shortcuts.Active = ShortcutMap.From(current.Keyboard);
}
