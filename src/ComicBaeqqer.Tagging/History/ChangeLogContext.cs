namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Ambient <see cref="ChangeLogScope"/> of the current async flow (job id, user, action override, trash switch). Writers that do not
/// know their job (e.g. <c>TaggingService.SaveMetadataAsync</c>) read it when they create an entry.
/// </summary>
public static class ChangeLogContext
{
    private static readonly AsyncLocal<ChangeLogScope?> CurrentScope = new();

    /// <summary>The scope of the current flow or null.</summary>
    public static ChangeLogScope? Current => CurrentScope.Value;

    /// <summary>Pushes a scope that inherits unset values of the current one; dispose to restore. Does not trigger a cleanup (see <see cref="IChangeLog.BeginScope"/>).</summary>
    public static IDisposable Push(ChangeLogScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var previous = CurrentScope.Value;
        var merged = previous is null
            ? scope
            : scope with
            {
                JobId = scope.JobId ?? previous.JobId,
                User = scope.User ?? previous.User,
                ActionOverride = scope.ActionOverride ?? previous.ActionOverride,
                SkipTrash = scope.SkipTrash || previous.SkipTrash,
            };
        CurrentScope.Value = merged;
        return new Restore(previous);
    }

    private sealed class Restore(ChangeLogScope? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                CurrentScope.Value = previous;
            }
        }
    }
}
