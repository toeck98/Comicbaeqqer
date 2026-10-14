using Comicbaecker.Core.Cbl;
using Comicbaecker.Core.Identifiers;
using Comicbaecker.Core.Renaming;
using Comicbaecker.Core.Templates;

namespace Comicbaecker.Core.Tests.Templates;

// Module core-templates-renamer (owns tests/Comicbaecker.Core.Tests/Templates/: TemplateEngine, renamer, CBL transformer, GTIN,
// ComicVineIdParser, CBL reading list parser). Skeleton smoke tests.
public sealed class TemplatesSmokeTests
{
    [Fact]
    public void ValueModelsAreComplete()
    {
        var values = new TemplateValues().Set("Series", "X-Men");
        Assert.True(values.TryGetValue("series", out var series));
        Assert.Equal("X-Men", series);
        Assert.Equal("4050-4605", new ComicVineId(ComicVineIdKind.Volume, "4605").ToString());
        Assert.True(new CblOptions().IsNoOp);
        Assert.Equal("{series} #{issue} ({year})", new FileRenamerOptions().Template);
    }

    [Theory]
    [InlineData("cli-rename-templates.json")]
    [InlineData("cli-rename-extra.json")]
    [InlineData("cli-formatter-helpers.json")]
    [InlineData("cli-cbl-transform.json")]
    [InlineData("gui-main-gtin.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
