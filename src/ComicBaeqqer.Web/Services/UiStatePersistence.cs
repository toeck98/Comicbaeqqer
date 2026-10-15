using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Writes small per-user UI state (read/write format choice, blur flag, ...) into the settings store at once instead of only on
/// shutdown (GM-42: runtime state must survive a crash). Failures are logged, never thrown: a lost preference must not break the UI.
/// </summary>
public static class UiStatePersistence
{
    /// <summary>Applies <paramref name="change"/> to a clone of the current settings and saves it; false when nothing was saved.</summary>
    public static async Task<bool> SaveAsync(ISettingsStore settings, Action<AppSettings> change, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            var clone = settings.Current.Clone();
            change(clone);
            var result = await settings.SaveAsync(clone, cancellationToken).ConfigureAwait(false);
            if (result is { IsValid: false })
            {
                logger?.LogWarning("The UI state could not be saved: settings validation failed");
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "The UI state could not be saved");
            return false;
        }
    }
}
