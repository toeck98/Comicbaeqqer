namespace ComicBaeqqer.Core.Diagnostics;

/// <summary>
/// Ambient lane name ("background" or "foreground") of the job running in the current async flow (plan 15 15.2). The job service sets it,
/// <see cref="JobScope"/> adds it as the attribute <c>job.lane</c> to the job span. Null outside the job service.
/// </summary>
public static class JobLaneContext
{
    private static readonly AsyncLocal<string?> CurrentValue = new();

    /// <summary>Lane name of the current flow, null if not running inside the job service.</summary>
    public static string? Current => CurrentValue.Value;

    /// <summary>Sets the lane name until the returned scope is disposed.</summary>
    public static IDisposable Push(string lane)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = lane;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
