using ComicBaeqqer.Tagging.Updates;

namespace ComicBaeqqer.Tagging.Tests.Updates;

public sealed class SemanticVersionTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("V0.10.0", "0.10.0")]
    [InlineData(" 1.2.3 ", "1.2.3")]
    [InlineData("1.2.3+abc123", "1.2.3")]
    [InlineData("1.2.3-beta.1", "1.2.3-beta.1")]
    [InlineData("v1.2.3-rc.2+sha.5114f85", "1.2.3-rc.2")]
    [InlineData("10.20.30", "10.20.30")]
    public void Parses(string text, string canonical) => Assert.Equal(canonical, SemanticVersion.TryParse(text)?.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("a.b.c")]
    [InlineData("1.2.x")]
    [InlineData("1.-2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-beta..1")]
    [InlineData("1.2.3-be ta")]
    [InlineData("latest")]
    [InlineData("v")]
    [InlineData("99999999999.0.0")]
    public void RejectsInvalid(string? text) => Assert.Null(SemanticVersion.TryParse(text));

    [Theory]
    [InlineData("1.0.0", "2.0.0", -1)]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("1.0.9", "1.0.10", -1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.0+a", "1.0.0+b", 0)]
    [InlineData("v1.0.0", "1.0.0", 0)]
    [InlineData("2.0.0", "1.9.9", 1)]
    // SemVer 2.0 section 11 (the example chain of the specification)
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta", -1)]
    [InlineData("1.0.0-beta", "1.0.0-beta.2", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.1-alpha", "1.0.0", 1)]
    public void ComparesByPrecedence(string left, string right, int expected)
    {
        var a = SemanticVersion.TryParse(left)!;
        var b = SemanticVersion.TryParse(right)!;
        Assert.Equal(expected, Math.Sign(a.CompareTo(b)));
        Assert.Equal(-expected, Math.Sign(b.CompareTo(a)));
        Assert.Equal(expected > 0, a > b);
        Assert.Equal(expected < 0, a < b);
        Assert.Equal(expected >= 0, a >= b);
        Assert.Equal(expected <= 0, a <= b);
        Assert.Equal(expected == 0, a == b);
        Assert.Equal(expected != 0, a != b);
    }

    [Theory]
    [InlineData("0.2.0", "v0.2.0", true)]
    [InlineData(" 0.2.0+abc ", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.1", false)]
    [InlineData("0.2.0-beta.1", "0.2.0", false)]
    [InlineData("", "0.2.0", false)]
    [InlineData(null, "0.2.0", false)]
    [InlineData("", "", false)]
    [InlineData(null, null, false)]
    [InlineData("nightly", " Nightly ", true)]
    [InlineData("nightly", "0.2.0", false)]
    public void SameVersionIgnoresPrefixBuildMetadataAndBlanks(string? left, string? right, bool expected) =>
        Assert.Equal(expected, SemanticVersion.SameVersion(left, right));

    [Fact]
    public void PreReleaseFlag() => Assert.True(SemanticVersion.TryParse("1.0.0-beta")!.IsPreRelease);

    [Fact]
    public void StableIsNotPreRelease() => Assert.False(SemanticVersion.TryParse("1.0.0")!.IsPreRelease);

    [Fact]
    public void EqualVersionsHaveTheSameHashCode() =>
        Assert.Equal(SemanticVersion.TryParse("v1.2.3+x")!.GetHashCode(), SemanticVersion.TryParse("1.2.3")!.GetHashCode());

    [Fact]
    public void NullIsSmallerThanAnyVersion()
    {
        var version = SemanticVersion.TryParse("0.0.1")!;
        Assert.True(version > null);
        Assert.False(version < null);
    }
}
