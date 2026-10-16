namespace ComicBaeqqer.Web.Components.ImageReview;

/// <summary>Process-wide notification that the number of open image reviews may have changed (keeps the menu badge current).</summary>
public static class ImageReviewCounter
{
    /// <summary>Raised after the review queue changed (decision, detection run).</summary>
    public static event Action? Changed;

    /// <summary>Raises <see cref="Changed"/>; subscriber failures never reach the caller.</summary>
    public static void Notify()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Image review counter subscriber failed: {ex.Message}");
        }
    }
}
