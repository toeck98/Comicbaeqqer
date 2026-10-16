using System.Numerics;
using ComicBaeqqer.Tagging.ImageCleanup;

namespace ComicBaeqqer.Tagging.Tests.ImageCleanup;

// Plan 07 7.10: conservative matching (all hashes must agree) and grouping through the multi-index.
public sealed class ImageMatcherTests
{
    private static ImageHashSet H(string id, ulong a, ulong d, ulong p) => new(id, a, d, p);

    [Fact]
    public void EqualByteHashAlwaysMatches()
    {
        Assert.True(ImageMatcher.IsMatch(new ImageHashSet("AB", null, null, null), new ImageHashSet("ab", 1, 2, 3), 0));
    }

    [Fact]
    public void NearHashesMatchWithinTheThresholdOnly()
    {
        var a = H("1", 0, 0, 0);
        Assert.True(ImageMatcher.IsMatch(a, H("2", 0b111, 0b11, 0b1), 3));
        Assert.False(ImageMatcher.IsMatch(a, H("2", 0b111, 0b11, 0b1), 2));
        Assert.False(ImageMatcher.IsMatch(a, H("2", 0, 0, 0), -1));
        Assert.True(ImageMatcher.IsMatch(a, H("2", 0, 0, 0), 0));
    }

    [Theory]
    [InlineData(0, 0, 9)]
    [InlineData(0, 9, 0)]
    [InlineData(9, 0, 0)]
    public void OneFarHashPreventsAMatch(ulong a, ulong d, ulong p)
    {
        // one hash at distance 2 of 3 bits: with threshold 1 each of them alone breaks the match
        var far = H("2", a == 0 ? 0UL : 0b11UL, d == 0 ? 0UL : 0b11UL, p == 0 ? 0UL : 0b11UL);
        Assert.False(ImageMatcher.IsMatch(H("1", 0, 0, 0), far, 1));
        Assert.True(ImageMatcher.IsMatch(H("1", 0, 0, 0), far, 2));
    }

    [Fact]
    public void UndecodableImagesOnlyMatchByBytes()
    {
        Assert.False(ImageMatcher.IsMatch(new ImageHashSet("1", null, null, null), H("2", 0, 0, 0), 64));
        Assert.Equal(int.MaxValue, ImageMatcher.Distance(new ImageHashSet("1", null, null, null), H("2", 0, 0, 0)));
    }

    [Fact]
    public void FindMatchUsesEachEntrysOwnThresholdAndPrefersTheClosest()
    {
        var wide = new ImageListEntry(1, ImageListKind.Blacklist, H("w", 0, 0, 0), 8, null, "", DateTime.UtcNow, "");
        var tight = new ImageListEntry(2, ImageListKind.Blacklist, H("t", 0b1, 0, 0), 0, null, "", DateTime.UtcNow, "");
        var probe = H("p", 0b1, 0, 0);
        Assert.Equal(2, ImageMatcher.FindMatch([wide, tight], probe)!.Id); // distance 0 beats distance 1
        Assert.Equal(1, ImageMatcher.FindMatch([wide], probe)!.Id);
        Assert.Null(ImageMatcher.FindMatch([tight], H("p", 0b11, 0, 0)));
        Assert.Null(ImageMatcher.FindMatch([], probe));
    }

    [Theory]
    [InlineData(0, 10, "F1")]
    [InlineData(1, 10, "F2")]
    [InlineData(2, 10, "mid")]
    [InlineData(7, 10, "mid")]
    [InlineData(8, 10, "L2")]
    [InlineData(9, 10, "L1")]
    [InlineData(0, 1, "F1")]
    [InlineData(1, 2, "F2")]
    [InlineData(2, 3, "L1")]
    public void PositionLabels(int index, int count, string expected) =>
        Assert.Equal(expected, ImageMatcher.PositionLabel(index, count));

    [Fact]
    public void HexRoundTrip()
    {
        Assert.Equal("00000000000000ff", ImageMatcher.ToHex(255));
        Assert.Equal(ulong.MaxValue, ImageMatcher.ParseHex(ImageMatcher.ToHex(ulong.MaxValue)));
        Assert.Null(ImageMatcher.ParseHex("zz"));
        Assert.Null(ImageMatcher.ParseHex(null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void GroupingEqualsBruteForce(int distance)
    {
        var random = new Random(42 + distance);
        var items = new List<ImageHashSet>();
        for (var i = 0; i < 150; i++)
        {
            var p = (ulong)random.NextInt64() ^ ((ulong)random.NextInt64() << 1);
            var d = (ulong)random.NextInt64();
            var a = (ulong)random.NextInt64();
            items.Add(H("seed" + i, a, d, p));
            if (i % 3 == 0)
            {
                // near copy: flip up to <distance> bits in every hash
                var q = p;
                var e = d;
                var f = a;
                for (var b = 0; b < distance; b++)
                {
                    q ^= 1UL << random.Next(64);
                    e ^= 1UL << random.Next(64);
                    f ^= 1UL << random.Next(64);
                }

                items.Add(H("near" + i, f, e, q));
            }
        }

        items.Add(items[5] with { ByteHash = "copy-of-5" });
        items.Add(items[5] with { }); // identical byte hash too
        var groups = ImageMatcher.Group(items, distance);

        // brute force connected components
        var expected = Components(items, distance);
        Assert.Equal(expected, [.. groups.Select(g => string.Join(',', g))]);
        Assert.Equal(items.Count, groups.Sum(g => g.Count));
    }

    private static List<string> Components(List<ImageHashSet> items, int distance)
    {
        var parent = Enumerable.Range(0, items.Count).ToArray();
        int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                var match = items[i].ByteHash == items[j].ByteHash || (items[i].HasPerceptual && items[j].HasPerceptual
                    && BitOperations.PopCount(items[i].PHash!.Value ^ items[j].PHash!.Value) <= distance
                    && BitOperations.PopCount(items[i].DHash!.Value ^ items[j].DHash!.Value) <= distance
                    && BitOperations.PopCount(items[i].AHash!.Value ^ items[j].AHash!.Value) <= distance);
                if (match)
                {
                    parent[Find(j)] = Find(i);
                }
            }
        }

        return [.. Enumerable.Range(0, items.Count).GroupBy(Find).OrderBy(g => g.Min()).Select(g => string.Join(',', g.Order()))];
    }

    [Fact]
    public void GroupingMergesChainsAndIgnoresUndecodable()
    {
        // a ~ b (distance 2), b ~ c (distance 2), a !~ c (distance 4) but all one group through b
        var a = H("a", 0, 0, 0);
        var b = H("b", 0b11, 0b11, 0b11);
        var c = H("c", 0b1111, 0b1111, 0b1111);
        var none1 = new ImageHashSet("n1", null, null, null);
        var none2 = new ImageHashSet("n2", null, null, null);
        var groups = ImageMatcher.Group([a, none1, b, none2, c], 2);
        Assert.Equal(3, groups.Count);
        Assert.Contains(groups, g => g.SequenceEqual([0, 2, 4]));
    }
}
