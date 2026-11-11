namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Outcome of <see cref="ShortcutEditing.Assign"/>.</summary>
/// <param name="Map">The resulting map (unchanged when nothing was applied).</param>
/// <param name="Applied">True when the binding was set.</param>
/// <param name="Problem">German reason when the combination is not allowed.</param>
/// <param name="Conflicts">Other commands using the combination (when not applied because of them).</param>
public sealed record ShortcutAssignResult(ShortcutMap Map, bool Applied, string? Problem, IReadOnlyList<string> Conflicts);

/// <summary>Editing operations of the settings tab "Tastatur" (pure, testable).</summary>
public static class ShortcutEditing
{
    /// <summary>
    /// Binds <paramref name="id"/> to <paramref name="binding"/>. A combination that is not allowed is refused; one used by other commands
    /// is only applied with <paramref name="takeOver"/>, which removes it from the others.
    /// </summary>
    public static ShortcutAssignResult Assign(ShortcutMap map, string id, KeyBinding binding, bool takeOver)
    {
        if (binding.Problem() is { } problem)
        {
            return new ShortcutAssignResult(map, false, problem, []);
        }

        var others = map.UsedBy(binding, id);
        if (others.Count > 0 && !takeOver)
        {
            return new ShortcutAssignResult(map, false, null, others);
        }

        var result = others.Aggregate(map, (m, other) => m.With(other, null));
        return new ShortcutAssignResult(result.With(id, binding), true, null, others);
    }
}
