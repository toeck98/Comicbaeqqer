namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>
/// Pure multi-selection logic of the file list (docs/plans/02-dateiexplorer.md "Auswahl": click, Ctrl/Shift-click, select all,
/// keyboard). Works on stable row keys in display order. Not thread safe (component state).
/// </summary>
public sealed class SelectionModel
{
    private IReadOnlyList<string> _order = [];
    private HashSet<string> _selected = new(StringComparer.Ordinal);

    /// <summary>Range anchor (last plainly clicked row).</summary>
    public string? Anchor { get; private set; }

    /// <summary>Keyboard focus row.</summary>
    public string? Focus { get; private set; }

    /// <summary>Number of selected rows.</summary>
    public int Count => _selected.Count;

    /// <summary>Selected keys in display order.</summary>
    public IReadOnlyList<string> SelectedKeys => [.. _order.Where(_selected.Contains)];

    /// <summary>True if the key is selected.</summary>
    public bool IsSelected(string key) => _selected.Contains(key);

    /// <summary>
    /// Sets the display order (after filter/sort/reload). Selected rows that are no longer displayed are dropped
    /// (vanished files, #187/#19). Returns true if the selection changed.
    /// </summary>
    public bool SetOrder(IReadOnlyList<string> keys)
    {
        _order = keys;
        var present = new HashSet<string>(keys, StringComparer.Ordinal);
        var changed = _selected.RemoveWhere(k => !present.Contains(k)) > 0;
        if (Anchor is not null && !present.Contains(Anchor))
        {
            Anchor = null;
        }

        if (Focus is not null && !present.Contains(Focus))
        {
            Focus = null;
        }

        return changed;
    }

    /// <summary>Replaces the selection from outside (workspace). Unknown keys are ignored.</summary>
    public bool Replace(IEnumerable<string> keys)
    {
        var present = new HashSet<string>(_order, StringComparer.Ordinal);
        var next = new HashSet<string>(keys.Where(present.Contains), StringComparer.Ordinal);
        if (next.SetEquals(_selected))
        {
            return false;
        }

        _selected = next;
        Anchor = Focus = _selected.Count > 0 ? SelectedKeys[^1] : null;
        return true;
    }

    /// <summary>Row click. Plain = only this row; Ctrl = toggle; Shift = range from the anchor (Ctrl+Shift adds the range).</summary>
    public bool Click(string key, bool ctrl, bool shift)
    {
        var index = IndexOf(key);
        if (index < 0)
        {
            return false;
        }

        var before = Signature();
        if (shift && Anchor is not null && IndexOf(Anchor) >= 0)
        {
            SelectRange(IndexOf(Anchor), index, additive: ctrl);
        }
        else if (ctrl)
        {
            if (!_selected.Remove(key))
            {
                _selected.Add(key);
            }

            Anchor = key;
        }
        else
        {
            _selected.Clear();
            _selected.Add(key);
            Anchor = key;
        }

        Focus = key;
        return before != Signature();
    }

    /// <summary>Selects every displayed row ("Alle auswählen", Ctrl+A).</summary>
    public bool SelectAll()
    {
        var before = Signature();
        _selected = new HashSet<string>(_order, StringComparer.Ordinal);
        Anchor ??= _order.Count > 0 ? _order[0] : null;
        Focus ??= Anchor;
        return before != Signature();
    }

    /// <summary>Clears the selection.</summary>
    public bool Clear()
    {
        var changed = _selected.Count > 0;
        _selected.Clear();
        return changed;
    }

    /// <summary>Toggles the focused row (Space).</summary>
    public bool ToggleFocus()
    {
        if (Focus is null)
        {
            return false;
        }

        if (!_selected.Remove(Focus))
        {
            _selected.Add(Focus);
        }

        Anchor = Focus;
        return true;
    }

    /// <summary>
    /// Moves the focus by <paramref name="delta"/> rows (clamped; <see cref="int.MinValue"/>/<see cref="int.MaxValue"/> = Home/End).
    /// Plain = selects the target only; Shift = extends the range from the anchor; Ctrl = moves the focus without selecting.
    /// </summary>
    public bool Move(int delta, bool ctrl, bool shift)
    {
        if (_order.Count == 0)
        {
            return false;
        }

        var current = Focus is null ? -1 : IndexOf(Focus);
        var target = delta switch
        {
            int.MinValue => 0,
            int.MaxValue => _order.Count - 1,
            _ => current < 0 ? (delta > 0 ? 0 : _order.Count - 1) : Math.Clamp(current + delta, 0, _order.Count - 1),
        };

        var key = _order[target];
        if (ctrl && !shift)
        {
            var moved = Focus != key;
            Focus = key;
            return moved;
        }

        var wasFocus = Focus;
        var changed = Click(key, ctrl: false, shift: shift);
        return changed || wasFocus != key;
    }

    /// <summary>Copy of the state (to restore after a cancelled dirty question, GM-24).</summary>
    public Snapshot Save() => new([.. _selected], Anchor, Focus);

    /// <summary>Restores a saved state.</summary>
    public void Restore(Snapshot snapshot)
    {
        var present = new HashSet<string>(_order, StringComparer.Ordinal);
        _selected = new HashSet<string>(snapshot.Selected.Where(present.Contains), StringComparer.Ordinal);
        Anchor = snapshot.Anchor is not null && present.Contains(snapshot.Anchor) ? snapshot.Anchor : null;
        Focus = snapshot.Focus is not null && present.Contains(snapshot.Focus) ? snapshot.Focus : null;
    }

    /// <summary>Saved selection state.</summary>
    public sealed record Snapshot(string[] Selected, string? Anchor, string? Focus);

    private void SelectRange(int from, int to, bool additive)
    {
        if (!additive)
        {
            _selected.Clear();
        }

        var (lo, hi) = from <= to ? (from, to) : (to, from);
        for (var i = lo; i <= hi; i++)
        {
            _selected.Add(_order[i]);
        }
    }

    private int IndexOf(string key)
    {
        for (var i = 0; i < _order.Count; i++)
        {
            if (string.Equals(_order[i], key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private string Signature() => string.Join('\n', SelectedKeys);
}
