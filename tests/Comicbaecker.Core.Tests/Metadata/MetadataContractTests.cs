using Comicbaecker.Core.Metadata;

namespace Comicbaecker.Core.Tests.Metadata;

// Module core-metadata (owns tests/Comicbaecker.Core.Tests/Metadata/ and Text/). Skeleton smoke tests: they exercise only
// complete skeleton code and the deployment of the vectors this module needs.
public sealed class MetadataContractTests
{
    [Fact]
    public void EveryMetadataFieldIsDescribed()
    {
        foreach (var field in Enum.GetValues<MetadataField>())
        {
            var info = MetadataFieldInfo.Get(field);
            Assert.Equal(field, info.Field);
            Assert.False(string.IsNullOrWhiteSpace(info.Label));
        }

        Assert.Equal(Enum.GetValues<MetadataField>().Length, MetadataFieldInfo.All.Count);
        Assert.Equal(MetadataField.IssueCount, MetadataFieldInfo.FindByTemplateName("ISSUE_COUNT")?.Field);
        Assert.DoesNotContain(MetadataFieldInfo.BulkEditable, d => d.Field == MetadataField.Pages);
    }

    [Fact]
    public void CloneIsDeep()
    {
        var original = new GenericMetadata { Series = "X-Men", Issue = "1" };
        original.Genres.Add("Superhelden");
        original.Credits.Add(new Credit("Chris Claremont", CreditRoles.Writer, primary: true));
        original.Pages.Add(new PageInfo { ArchiveIndex = 0, Type = PageType.FrontCover });

        var clone = original.Clone();
        clone.Genres.Add("Action");
        clone.Credits[0].Person = "Jim Lee";
        clone.Pages[0].Type = PageType.Story;

        Assert.Single(original.Genres);
        Assert.Equal("Chris Claremont", original.Credits[0].Person);
        Assert.Equal(PageType.FrontCover, original.Pages[0].Type);
    }

    [Theory]
    [InlineData("metadata-fixtures.json")]
    [InlineData("metadata-overlay.json")]
    [InlineData("metadata-merge-lists.json")]
    [InlineData("utils-issuestring.json")]
    [InlineData("utils-casefold.json")]
    [InlineData("utils-publishers.json")]
    [InlineData("talker-cleanup_html.json")]
    [InlineData("talker-cv-role-titlecase.json")]
    [InlineData("identify-combine-notes.json")]
    [InlineData("gui-dialogs-sequencematcher-ratio.json")]
    [InlineData("gui-dialogs-issue-sort.json")]
    public void VectorsAreDeployed(string fileName)
    {
        using var json = TestData.ReadJson(fileName);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, json.RootElement.ValueKind);
    }
}
