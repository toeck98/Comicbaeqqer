using System.Text.Json;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>NaturalPathComparer (core-metadata, P1; SRC-19/U-12). Vectors: utils-os-sorted.json, archives-natural-sort-*.json.</summary>
public sealed class NaturalPathComparerTests
{
    private static List<string> Sorted(IEnumerable<string> input) => input.OrderBy(x => x, NaturalPathComparer.Instance).ToList();

    [Fact]
    public void PairVectors()
    {
        using var doc = TestData.ReadJson("archives-natural-sort-pairs.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var a = e.GetProperty("a").GetString()!;
            var b = e.GetProperty("b").GetString()!;
            var expected = e.GetProperty("expected").GetInt32();
            var actual = NaturalPathComparer.CompareNatural(a, b);
            Assert.True(expected == Math.Sign(actual), $"'{a}' vs '{b}': expected {expected} got {actual}");
            Assert.Equal(expected, -Math.Sign(NaturalPathComparer.CompareNatural(b, a))); // antisymmetric
            n++;
        }

        Assert.True(n >= 60);
    }

    [Fact]
    public void ListVectors()
    {
        using var doc = TestData.ReadJson("archives-natural-sort-lists.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").EnumerateArray().Select(x => x.GetString()!).ToList();
            var expected = e.GetProperty("expected").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.True(expected.SequenceEqual(Sorted(input)), $"list {e.GetProperty("name").GetString()}");

            // independent of the input order (total order)
            var rnd = new Random(12345);
            for (var round = 0; round < 5; round++)
            {
                Assert.True(expected.SequenceEqual(Sorted(input.OrderBy(_ => rnd.Next()))), $"shuffled {e.GetProperty("name").GetString()}");
            }

            n++;
        }

        Assert.True(n >= 20);
    }

    [Fact]
    public void OsSortedVector()
    {
        using var doc = TestData.ReadJson("utils-os-sorted.json");
        var e = doc.RootElement[0];
        var input = e.GetProperty("input").EnumerateArray().Select(x => x.GetString()!).ToList();
        var expected = e.GetProperty("expected").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(expected, Sorted(input));
        var list = input.ToList();
        list.Sort(NaturalPathComparer.Instance); // unstable sort is fine: the comparer is total
        Assert.Equal(expected, list);
    }

    [Fact]
    public void IsTotalOrder_OverVectorStrings()
    {
        using var doc = TestData.ReadJson("archives-natural-sort-lists.json");
        var all = doc.RootElement.EnumerateArray()
            .SelectMany(e => e.GetProperty("input").EnumerateArray().Select(x => x.GetString()!))
            .Distinct().Take(120).ToList();
        var c = NaturalPathComparer.Instance;
        foreach (var a in all)
        {
            Assert.Equal(0, c.Compare(a, a));
            foreach (var b in all)
            {
                Assert.Equal(-Math.Sign(c.Compare(b, a)), Math.Sign(c.Compare(a, b)));
            }
        }

        // transitivity on a sample
        for (var i = 0; i < all.Count; i += 3)
        {
            for (var j = 1; j < all.Count; j += 4)
            {
                for (var k = 2; k < all.Count; k += 5)
                {
                    if (c.Compare(all[i], all[j]) <= 0 && c.Compare(all[j], all[k]) <= 0)
                    {
                        Assert.True(c.Compare(all[i], all[k]) <= 0);
                    }
                }
            }
        }
    }

    [Fact]
    public void Compare_IsDeterministicTieBreak_AndNullSafe()
    {
        var c = NaturalPathComparer.Instance;
        Assert.True(c.Compare("A.jpg", "a.jpg") < 0); // ordinal tie-break, upper case first
        Assert.Equal(0, NaturalPathComparer.CompareNatural("A.jpg", "a.jpg"));
        Assert.True(c.Compare(null, "a") < 0);
        Assert.True(c.Compare("a", null) > 0);
        Assert.Equal(0, c.Compare(null, null));
        Assert.True(c.Compare("", "a") < 0);
        Assert.Equal(0, c.Compare("", ""));
    }

    [Fact]
    public void CommonPageSequences()
    {
        Assert.Equal(["page1.jpg", "page2.jpg", "page10.jpg"], Sorted(["page10.jpg", "page1.jpg", "page2.jpg"]));
        Assert.Equal(["01.jpg", "Cover.jpg"], Sorted(["Cover.jpg", "01.jpg"]));
        Assert.Equal(["a/2.jpg", "a/10.jpg", "b/1.jpg"], Sorted(["b/1.jpg", "a/10.jpg", "a/2.jpg"]));
        Assert.Equal(["a\\2.jpg", "a/10.jpg", "b\\1.jpg"], Sorted(["b\\1.jpg", "a/10.jpg", "a\\2.jpg"]));
    }

    [Fact]
    public void HugeDigitRunsDoNotOverflow()
    {
        var big1 = new string('9', 500) + ".jpg";
        var big2 = "1" + new string('0', 500) + ".jpg";
        Assert.True(NaturalPathComparer.Instance.Compare(big1, big2) < 0);
        Assert.True(NaturalPathComparer.Instance.Compare("2.jpg", big1) < 0);
    }

    [Fact]
    public void WeirdInput_DoesNotThrow()
    {
        var c = NaturalPathComparer.Instance;
        foreach (var s in new[] { "\uD800", "a\uDC00b", "///", "\\", ".", "..", "...", "a.", ".a.", "́x", "x​y", "\U0001F600.jpg" })
        {
            _ = c.Compare(s, "a");
            _ = c.Compare("a", s);
            Assert.Equal(0, c.Compare(s, s));
        }
    }

    [Fact]
    public void SoftHyphenAndZeroWidthAreInvisible()
    {
        Assert.Equal(0, NaturalPathComparer.CompareNatural("a­b", "ab"));
        Assert.Equal(0, NaturalPathComparer.CompareNatural("a​b", "ab"));
    }
}
