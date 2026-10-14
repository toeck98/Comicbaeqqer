using System.Collections;

namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Insertion-ordered set of strings with ORDINAL (case-sensitive) semantics: <c>{"Batman","batman"}</c> are two elements.
/// Replaces Python's unordered <c>set[str]</c> fields of GenericMetadata so ComicInfo output is stable (fixes B-14,
/// docs/spec/01-metadata-and-tags.md §2.9). Complete implementation (module core-metadata owns it).
/// </summary>
public sealed class OrderedStringSet : IList<string>, IReadOnlyList<string>
{
    private readonly List<string> _items = [];
    private readonly HashSet<string> _lookup = new(StringComparer.Ordinal);

    /// <summary>Creates an empty set.</summary>
    public OrderedStringSet()
    {
    }

    /// <summary>Creates a set from <paramref name="items"/> keeping the first occurrence of duplicates.</summary>
    public OrderedStringSet(IEnumerable<string> items)
    {
        AddRange(items);
    }

    /// <inheritdoc cref="ICollection{T}.Count" />
    public int Count => _items.Count;

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <summary>Gets the element at <paramref name="index"/>. Setting replaces it (no-op duplicate check: throws if the value exists elsewhere).</summary>
    public string this[int index]
    {
        get => _items[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var old = _items[index];
            if (string.Equals(old, value, StringComparison.Ordinal))
            {
                return;
            }

            if (_lookup.Contains(value))
            {
                throw new ArgumentException($"'{value}' is already in the set.", nameof(value));
            }

            _lookup.Remove(old);
            _lookup.Add(value);
            _items[index] = value;
        }
    }

    /// <summary>Adds <paramref name="item"/> at the end if not present. Returns true if added.</summary>
    public bool Add(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_lookup.Add(item))
        {
            return false;
        }

        _items.Add(item);
        return true;
    }

    /// <summary>Adds all items in order (duplicates skipped).</summary>
    public void AddRange(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            Add(item);
        }
    }

    /// <inheritdoc />
    void ICollection<string>.Add(string item) => Add(item);

    /// <inheritdoc />
    public void Clear()
    {
        _items.Clear();
        _lookup.Clear();
    }

    /// <inheritdoc />
    public bool Contains(string item) => item is not null && _lookup.Contains(item);

    /// <inheritdoc />
    public void CopyTo(string[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc />
    public bool Remove(string item)
    {
        if (item is null || !_lookup.Remove(item))
        {
            return false;
        }

        _items.Remove(item);
        return true;
    }

    /// <inheritdoc />
    public int IndexOf(string item) => _items.IndexOf(item);

    /// <inheritdoc />
    public void Insert(int index, string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_lookup.Add(item))
        {
            return;
        }

        _items.Insert(index, item);
    }

    /// <inheritdoc />
    public void RemoveAt(int index)
    {
        _lookup.Remove(_items[index]);
        _items.RemoveAt(index);
    }

    /// <summary>True if both sets contain the same elements (order ignored, ordinal).</summary>
    public bool SetEquals(IEnumerable<string> other) => _lookup.SetEquals(other);

    /// <summary>True if both sets contain the same elements in the same order.</summary>
    public bool SequenceEquals(IEnumerable<string> other) => _items.SequenceEqual(other, StringComparer.Ordinal);

    /// <summary>Creates an independent copy.</summary>
    public OrderedStringSet Clone() => new(_items);

    /// <inheritdoc />
    public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Joins the items with <c>", "</c> (display only).</summary>
    public override string ToString() => string.Join(", ", _items);
}
