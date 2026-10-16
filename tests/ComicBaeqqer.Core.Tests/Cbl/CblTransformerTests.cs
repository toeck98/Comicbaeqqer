using System.Text.Json;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tests.Metadata;

namespace ComicBaeqqer.Core.Tests.Cbl;

public sealed class CblTransformerTests
{
    private static CblOptions ParseOptions(JsonElement e)
    {
        bool B(string n) => e.TryGetProperty(n, out var v) && v.GetBoolean();
        return new CblOptions
        {
            AssumeLoneCreditIsPrimary = B("assume_lone_credit_is_primary"),
            CopyCharactersToTags = B("copy_characters_to_tags"),
            CopyTeamsToTags = B("copy_teams_to_tags"),
            CopyLocationsToTags = B("copy_locations_to_tags"),
            CopyStoryArcsToTags = B("copy_storyarcs_to_tags"),
            CopyNotesToComments = B("copy_notes_to_comments"),
            CopyWebLinkToComments = B("copy_weblink_to_comments"),
        };
    }

    public static IEnumerable<object[]> Cases()
    {
        using var doc = TestData.ReadJson("cli-cbl-transform.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            yield return [c.GetProperty("id").GetString()!];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Vector(string id)
    {
        using var doc = TestData.ReadJson("cli-cbl-transform.json");
        var c = doc.RootElement.EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
        var input = MetadataJson.Load(c.GetProperty("input"));
        if (id == "notes-empty-description")
        {
            input.Description = ""; // the vector note says "empty-string description" (the JSON input omits the field)
        }

        var snapshot = input.Clone();
        var expectedElement = c.TryGetProperty("expected_fixed", out var fixedEl) ? fixedEl : c.GetProperty("expected_original");

        // Expected = input with the "expected" properties overlaid.
        var expected = MetadataJson.Load(c.GetProperty("input"));
        foreach (var p in expectedElement.EnumerateObject())
        {
            using var single = JsonDocument.Parse("{\"" + p.Name + "\":" + p.Value.GetRawText() + "}");
            Overlay(expected, MetadataJson.Load(single.RootElement), p.Name);
        }

        var actual = CblTransformer.Apply(input, ParseOptions(c.GetProperty("options")));

        Assert.Equal(expected.Credits, actual.Credits);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.Notes, actual.Notes);
        Assert.Equal(expected.Series, actual.Series);
        Assert.True(expected.Tags.SetEquals(actual.Tags), $"tags: {actual.Tags}");
        Assert.Equal(expected.Characters.ToList(), actual.Characters.ToList());
        Assert.Equal(expected.StoryArcs, actual.StoryArcs);
        Assert.Equal(expected.WebLinks.Select(w => w.Raw), actual.WebLinks.Select(w => w.Raw));

        // Pure function: the input is never mutated.
        Assert.Equal(snapshot.Credits, input.Credits);
        Assert.Equal(snapshot.Description, input.Description);
        Assert.True(snapshot.Tags.SetEquals(input.Tags));
    }

    private static void Overlay(GenericMetadata target, GenericMetadata overlay, string name)
    {
        switch (name)
        {
            case "credits": target.Credits = overlay.Credits; break;
            case "description": target.Description = overlay.Description; break;
            case "notes": target.Notes = overlay.Notes; break;
            case "series": target.Series = overlay.Series; break;
            case "tags": target.Tags = overlay.Tags; break;
            case "characters": target.Characters = overlay.Characters; break;
            case "teams": target.Teams = overlay.Teams; break;
            case "locations": target.Locations = overlay.Locations; break;
            case "story_arcs": target.StoryArcs = overlay.StoryArcs; break;
            case "web_links": target.WebLinks = overlay.WebLinks; break;
            default: throw new InvalidOperationException("Unhandled vector field " + name);
        }
    }

    [Fact]
    public void C2_PrimaryPencillerKeepsFlag()
    {
        var md = new GenericMetadata { Credits = [new Credit("B", "Penciler", true)] };
        var r = CblTransformer.Apply(md, new CblOptions { AssumeLoneCreditIsPrimary = true });
        Assert.Contains(r.Credits, c => c is { Person: "B", Role: "Penciler", Primary: true });
        Assert.Contains(r.Credits, c => c is { Person: "B", Role: "Artist", Primary: true });
    }

    [Fact]
    public void C3_IsIdempotent()
    {
        var md = new GenericMetadata { Description = "Desc", Notes = "N", WebLinks = [WebLink.TryParse("https://a.example/1")!] };
        var o = new CblOptions { CopyNotesToComments = true, CopyWebLinkToComments = true };
        var once = CblTransformer.Apply(md, o);
        var twice = CblTransformer.Apply(once, o);
        Assert.Equal(once.Description, twice.Description);
        Assert.Equal("Desc\n\nN\n\nhttps://a.example/1", twice.Description);
    }

    [Fact]
    public void C1_AppliedTwiceNeverGrows()
    {
        var md = new GenericMetadata { Notes = "Tagged" };
        var o = new CblOptions { CopyNotesToComments = true };
        var r = CblTransformer.Apply(CblTransformer.Apply(md, o), o);
        Assert.Equal("Tagged", r.Description);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => CblTransformer.Apply(null!, new CblOptions()));
        Assert.Throws<ArgumentNullException>(() => CblTransformer.Apply(new GenericMetadata(), null!));
    }
}
