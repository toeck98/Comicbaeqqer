using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.Identification;

namespace ComicBaeqqer.Tagging.Tests.Identification;

// Module tagging-identify, part 3: quick-tag pure logic against docs/spec/testdata/identify-quicktag-*.json (*Fixed columns).
public sealed class QuickTagVectorTests
{
    internal static readonly HashKind[] KindOrder = [HashKind.PHash, HashKind.DHash, HashKind.AHash];

    private static List<JsonElement> Cases(string file)
    {
        using var doc = TestData.ReadJson(file);
        return doc.RootElement.EnumerateArray().Select(x => x.Clone()).ToList();
    }

    public static IEnumerable<object[]> HashIdx() => Cases("identify-quicktag-hashes.json").Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> LimitIdx() => Cases("identify-quicktag-limit.json").Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> NameIdx() => Cases("identify-quicktag-match-names.json").Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> ResultIdx() => Cases("identify-quicktag-match-results.json").Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> BreakIdx() => Cases("identify-quicktag-should-break.json").Select((_, i) => new object[] { i });

    internal static HashKind KindOf(string name) => name switch { "phash" => HashKind.PHash, "dhash" => HashKind.DHash, _ => HashKind.AHash };

    internal static HashHit ReadHit(JsonElement e)
    {
        var id = e.GetProperty("ID");
        return new HashHit(
            e.GetProperty("Hash").GetProperty("Hash").GetUInt64(),
            KindOf(e.GetProperty("Hash").GetProperty("Kind").GetString()!),
            new HashId(id.GetProperty("Domain").GetString()!, id.GetProperty("ID").GetString()!),
            e.GetProperty("Distance").GetInt32(),
            [.. e.GetProperty("EquivalentIDs").EnumerateArray().Select(x => new HashId(x.GetProperty("Domain").GetString()!, x.GetProperty("ID").GetString()!))]);
    }

    internal static Hashes Make(string id, params (HashKind Kind, int Distance)[] distances) =>
        new(distances.Select(d => new HashHit(1, d.Kind, new HashId("d", id), d.Distance, [])), "d");

    /// <summary>Builds an aggregate with <paramref name="count"/> hits at the same distance (phash, dhash, ahash order).</summary>
    internal static Hashes Uniform(string id, int count, int distance) => Make(id, [.. KindOrder.Take(count).Select(k => (k, distance))]);

    [Theory]
    [MemberData(nameof(HashIdx))]
    public void Hashes_Vector(int index)
    {
        var c = Cases("identify-quicktag-hashes.json")[index];
        var ex = c.GetProperty("expected");
        var h = new Hashes(c.GetProperty("results").EnumerateArray().Select(ReadHit), c.GetProperty("domain").GetString());
        if (ex.TryGetProperty("scoreFixed", out var scoreFixed))
        {
            Assert.Equal(ex.GetProperty("count").GetInt32(), h.Count);
            Assert.Equal(ex.GetProperty("kindsInOrder").EnumerateArray().Select(k => KindOf(k.GetString()!)), h.Items.Select(i => i.Kind));
            Assert.Equal(ex.GetProperty("id").GetProperty("Domain").GetString(), h.Id.Domain);
            Assert.Equal(ex.GetProperty("id").GetProperty("ID").GetString(), h.Id.Id);
            Assert.Equal(ex.GetProperty("distance").GetInt32(), h.Distance);
            Assert.Equal(scoreFixed.GetInt32(), h.Score);
            Assert.Equal(ex.GetProperty("exactFixed").GetBoolean(), h.Exact);
            var key = ex.GetProperty("key");
            Assert.Equal(-key[0].GetInt32(), h.Count);
            Assert.Equal(key[1].EnumerateArray().Select(x => x.GetInt32()), h.Distances.Select(d => d.Distance));
        }
        else
        {
            // QT-2: four hits (two phash images) collapse to the best hit per kind instead of a KeyError.
            Assert.Equal(3, h.Count);
            Assert.Equal([1, 2, 2], h.Distances.Select(d => d.Distance));
            Assert.Equal(1, h.Distance);
        }
    }

    [Theory]
    [MemberData(nameof(LimitIdx))]
    public void Limit_Vector(int index)
    {
        var c = Cases("identify-quicktag-limit.json")[index];
        var counts = c.GetProperty("inputCounts").EnumerateArray().Select(x => x.GetInt32()).ToList();
        var ids = c.GetProperty("inputIds").EnumerateArray().Select(x => x.GetString()!).ToList();
        var dist = c.GetProperty("inputDistances").EnumerateArray().Select(x => x.EnumerateArray().Select(y => y.GetInt32()).ToList()).ToList();
        var input = Enumerable.Range(0, ids.Count).Select(i => Make(ids[i], [.. dist[i].Select((d, k) => (KindOrder[k], d))])).ToList();
        for (var i = 0; i < input.Count; i++)
        {
            Assert.Equal(counts[i], input[i].Count);
        }

        var groups = QuickTagMath.Limit(input, c.GetProperty("limit").GetInt32());
        var expected = c.GetProperty("expectedGroups").EnumerateArray().Select(g => g.EnumerateArray().Select(x => x.GetString()!).ToList()).ToList();
        Assert.Equal(expected, groups.Select(g => g.Select(h => h.Id.Id).ToList()).ToList());
    }

    [Theory]
    [MemberData(nameof(NameIdx))]
    public void MatchNames_Vector(int index)
    {
        var c = Cases("identify-quicktag-match-names.json")[index];
        var results = c.GetProperty("results").EnumerateArray().Select(r => (
            Make(r.GetProperty("id").GetString()!, (HashKind.PHash, r.GetProperty("distance").GetInt32())),
            new GenericMetadata { IssueId = r.GetProperty("id").GetString(), Series = r.GetProperty("series").GetString(), Issue = r.GetProperty("issue").GetString() })).ToList();
        string? Str(string n) => c.GetProperty(n).ValueKind == JsonValueKind.Null ? null : c.GetProperty(n).GetString();
        var (confident, probable) = QuickTagMath.MatchNames(Str("tagsSeries"), Str("tagsIssue"), results);
        Assert.Equal(c.GetProperty("expectedConfident").EnumerateArray().Select(x => x.GetString()), confident.Select(x => x.Metadata.IssueId));
        Assert.Equal(c.GetProperty("expectedProbable").EnumerateArray().Select(x => x.GetString()), probable.Select(x => x.Metadata.IssueId));
    }

    [Theory]
    [MemberData(nameof(ResultIdx))]
    public void MatchResults_Vector(int index)
    {
        var c = Cases("identify-quicktag-match-results.json")[index];
        var groups = c.GetProperty("groups").EnumerateArray().Select(g => Make(
            g.GetProperty("id").GetString()!,
            [.. g.GetProperty("distances").EnumerateObject().Select(p => (KindOf(p.Name), p.Value.GetInt32()))])).ToList();
        var sorted = QuickTagMath.Sort(groups);
        Assert.Equal(c.GetProperty("sortedIds").EnumerateArray().Select(x => x.GetString()), sorted.Select(h => h.Id.Id));
        var limit = c.GetProperty("limit").GetInt32();
        Assert.Equal(
            c.GetProperty("limitedIds").EnumerateArray().Select(g => g.EnumerateArray().Select(x => x.GetString()!).ToList()),
            QuickTagMath.Limit(sorted, limit).Select(g => g.Select(h => h.Id.Id).ToList()));

        var (aggressive, normal) = QuickTagMath.MatchResults(sorted, c.GetProperty("aggressiveFiltering").GetBoolean(), limit);
        var expected = c.GetProperty("expectedFixed");
        Assert.Equal(expected.GetProperty("aggressive").EnumerateArray().Select(x => x.GetString()), aggressive.Select(h => h.Id.Id));
        Assert.Equal(expected.GetProperty("normal").EnumerateArray().Select(x => x.GetString()), normal.Select(h => h.Id.Id));
    }

    [Theory]
    [MemberData(nameof(BreakIdx))]
    public void ShouldBreak_Vector(int index)
    {
        var c = Cases("identify-quicktag-should-break.json")[index];
        Hashes Build(string name, string distanceName, string id)
        {
            var e = c.GetProperty(name);
            return e.ValueKind == JsonValueKind.Number
                ? Uniform(id, e.GetInt32(), c.GetProperty(distanceName).GetInt32())
                : new Hashes(e.EnumerateArray().Select(ReadHit), null);
        }

        var previous = Build("previous", "previousDistance", "1");
        var current = Build("current", "currentDistance", "2");
        Assert.Equal(c.GetProperty("previousDistance").GetInt32(), previous.Distance);
        Assert.Equal(c.GetProperty("currentDistance").GetInt32(), current.Distance);
        Assert.Equal(c.GetProperty("expectedShouldBreak").GetBoolean(), current.ShouldBreak(previous));
    }
}
