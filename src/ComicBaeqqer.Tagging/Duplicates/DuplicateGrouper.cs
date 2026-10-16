using System.Numerics;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>BK-tree over 64 bit hashes with the Hamming distance (range queries without comparing every pair).</summary>
internal sealed class BkTree<T>
{
    private sealed class Node(ulong key)
    {
        public readonly ulong Key = key;
        public readonly List<T> Values = [];
        public readonly Dictionary<int, Node> Children = [];
    }

    private Node? _root;

    public int Count { get; private set; }

    public void Add(ulong key, T value)
    {
        Count++;
        if (_root is null)
        {
            _root = new Node(key);
            _root.Values.Add(value);
            return;
        }

        var node = _root;
        while (true)
        {
            var distance = BitOperations.PopCount(node.Key ^ key);
            if (distance == 0)
            {
                node.Values.Add(value);
                return;
            }

            if (!node.Children.TryGetValue(distance, out var child))
            {
                child = new Node(key);
                child.Values.Add(value);
                node.Children[distance] = child;
                return;
            }

            node = child;
        }
    }

    /// <summary>All values whose key lies within <paramref name="radius"/> bits of <paramref name="key"/> (including equal keys).</summary>
    public IEnumerable<(T Value, int Distance)> Query(ulong key, int radius)
    {
        if (_root is null || radius < 0)
        {
            yield break;
        }

        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var distance = BitOperations.PopCount(node.Key ^ key);
            if (distance <= radius)
            {
                foreach (var value in node.Values)
                {
                    yield return (value, distance);
                }
            }

            foreach (var (edge, child) in node.Children)
            {
                if (edge >= distance - radius && edge <= distance + radius)
                {
                    stack.Push(child);
                }
            }
        }
    }
}

/// <summary>Union-find that joins files into groups and remembers which levels linked them and the weakest link.</summary>
internal sealed class DuplicateGrouper(int count)
{
    private readonly int[] _parent = [.. Enumerable.Range(0, count)];
    private readonly DuplicateLevel[] _levels = new DuplicateLevel[count];
    private readonly double[] _confidence = [.. Enumerable.Repeat(1.0, count)];

    private int Find(int x)
    {
        while (_parent[x] != x)
        {
            _parent[x] = _parent[_parent[x]];
            x = _parent[x];
        }

        return x;
    }

    /// <summary>Links two files by evidence of <paramref name="level"/> with a certainty of <paramref name="confidence"/>.</summary>
    public void Link(int a, int b, DuplicateLevel level, double confidence)
    {
        if (a == b)
        {
            return;
        }

        var ra = Find(a);
        var rb = Find(b);
        if (ra == rb)
        {
            _levels[ra] |= level; // more evidence for the same group does not lower the certainty
            return;
        }

        _parent[rb] = ra;
        _levels[ra] |= _levels[rb] | level;
        _confidence[ra] = Math.Min(Math.Min(_confidence[ra], _confidence[rb]), confidence);
    }

    /// <summary>Groups with at least two members: member indexes (ascending), levels and weakest link.</summary>
    public IReadOnlyList<(IReadOnlyList<int> Members, DuplicateLevel Levels, double Confidence)> Build()
    {
        var map = new Dictionary<int, List<int>>();
        for (var i = 0; i < _parent.Length; i++)
        {
            var root = Find(i);
            if (!map.TryGetValue(root, out var list))
            {
                map[root] = list = [];
            }

            list.Add(i);
        }

        return [.. map.Where(p => p.Value.Count >= 2).OrderBy(p => p.Value[0]).Select(p => ((IReadOnlyList<int>)p.Value, _levels[p.Key], _confidence[p.Key]))];
    }
}
