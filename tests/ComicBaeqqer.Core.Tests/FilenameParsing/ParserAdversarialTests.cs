using System.Diagnostics;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.FilenameParsing;

// R3 review: pathological inputs for all parser kinds (total, bounded time).
public sealed class ParserAdversarialTests
{
    private static FilenameParser Create()
    {
        var registry = Substitute.For<IPublisherRegistry>();
        registry.SingleWordPublisherKeywords.Returns(new HashSet<string> { "fawcett" });
        return new FilenameParser(registry, NullLogger<FilenameParser>.Instance);
    }

    public static IEnumerable<object[]> Names()
    {
        yield return [string.Concat(Enumerable.Repeat("1 of ", 800))];
        yield return [string.Concat(Enumerable.Repeat("- ", 2_000))];
        yield return [string.Concat(Enumerable.Repeat("2020-01-01 ", 370))];
        yield return [string.Concat(Enumerable.Repeat("#1 (a) [b] ", 370))];
        yield return [new string('a', 100_000) + ".cbz"];
        yield return [new string('1', 50_000)];
        yield return [new string('(', 20_000) + new string(')', 20_000)];
        yield return [new string('[', 20_000)];
        yield return [string.Concat(Enumerable.Repeat("#1 ", 20_000))];
        yield return [string.Concat(Enumerable.Repeat("1 of ", 10_000))];
        yield return [string.Concat(Enumerable.Repeat("v1 ", 10_000))];
        yield return [string.Concat(Enumerable.Repeat("- ", 20_000))];
        yield return [string.Concat(Enumerable.Repeat("1.", 20_000))];
        yield return [string.Concat(Enumerable.Repeat("'", 20_000))];
        yield return [string.Concat(Enumerable.Repeat("½", 20_000))];
        yield return ["𐀀\ud800 lone \udfff surrogate 1.cbz"];
        yield return ["\0\0\0 nul 1 \t\r\n.cbz"];
        yield return [string.Concat(Enumerable.Repeat("Batman 12 (2011) ", 3_000))];
        yield return [string.Concat(Enumerable.Repeat("Vol.1 #2 (of 3) ", 3_000))];
        yield return [string.Concat(Enumerable.Repeat("2020-01-01 ", 5_000))];
        yield return [string.Concat(Enumerable.Repeat("99999999999999999999 ", 3_000))];
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void PathologicalNamesAreTotalAndFast(string name)
    {
        var parser = Create();
        foreach (var kind in new[] { FilenameParserKind.Original, FilenameParserKind.Complicated, FilenameParserKind.ComicFn2Dict })
        {
            var options = new FilenameParserOptions { Parser = kind, AllowIssueStartWithLetter = true, ProtofoliusIssueNumberScheme = true };
            var sw = Stopwatch.StartNew();
            var md = parser.ExtractMetadata(name, options);
            Assert.NotNull(md);
            Assert.True(sw.ElapsedMilliseconds < 1000, $"{kind} took {sw.ElapsedMilliseconds} ms");
        }
    }
}
