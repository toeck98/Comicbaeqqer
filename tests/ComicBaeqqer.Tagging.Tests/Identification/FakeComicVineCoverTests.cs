using ComicBaeqqer.FakeComicVine;
using ComicBaeqqer.Tagging.Identification;

namespace ComicBaeqqer.Tagging.Tests.Identification;

/// <summary>The synthetic covers of the fake Comic Vine server must behave under the real cover hashing: same seed = match, different seed = clear mismatch.</summary>
public sealed class FakeComicVineCoverTests
{
    [Theory]
    [InlineData(HashKind.AHash)]
    [InlineData(HashKind.DHash)]
    [InlineData(HashKind.PHash)]
    public void SameSeedMatches_DifferentSeedsAreFarApart(HashKind kind)
    {
        var hasher = new ImageHasher();
        var seeds = FakeCatalog.Volumes.SelectMany(v => v.Issues).Select(i => i.CoverSeed).Append(FakeCatalog.UnknownCoverSeed).Distinct().ToList();
        var hashes = seeds.ToDictionary(s => s, s => hasher.ComputeHashes(PatternImage.Render(s))!.Get(kind));

        Assert.Equal(0, ImageHasher.HammingDistance(hashes[11], hasher.ComputeHashes(PatternImage.Render(11))!.Get(kind)));
        foreach (var a in seeds)
        {
            foreach (var b in seeds.Where(b => b > a))
            {
                var distance = ImageHasher.HammingDistance(hashes[a], hashes[b]);
                Assert.True(distance >= 16, $"{kind}: seeds {a} and {b} are only {distance} bits apart");
            }
        }
    }
}
