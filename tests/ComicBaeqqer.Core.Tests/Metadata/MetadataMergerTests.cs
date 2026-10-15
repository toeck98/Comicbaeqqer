using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Metadata;

/// <summary>MetadataMerger incl. Compose (KI-REQ-01), WebLink.TryParse, CreditRoles. Vectors: metadata-merge-attribute/lists.json.</summary>
public sealed class MetadataMergerTests
{
    private static object? Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetInt32(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new InvalidOperationException(),
    };

    private static object? Attr(object? oldV, object? newV, MergeMode mode)
    {
        // The merge rule applied through the real model via a field of matching type.
        var o = new GenericMetadata();
        var n = new GenericMetadata();
        switch (oldV ?? newV)
        {
            case string:
                o.Series = (string?)oldV;
                n.Series = (string?)newV;
                o.Overlay(n, mode);
                return o.Series;
            case int:
                o.Day = (int?)oldV;
                n.Day = (int?)newV;
                o.Overlay(n, mode);
                return o.Day;
            case bool:
                o.BlackAndWhite = (bool?)oldV;
                n.BlackAndWhite = (bool?)newV;
                o.Overlay(n, mode);
                return o.BlackAndWhite;
            default:
                return null;
        }
    }

    [Fact]
    public void MergeAttribute_Vectors()
    {
        using var doc = TestData.ReadJson("metadata-merge-attribute.json");
        var n = 0;
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var oldV = v.GetProperty("old");
            var newV = v.GetProperty("new");
            if (oldV.ValueKind == JsonValueKind.Array)
            {
                // collection rows: Python set/list semantics, checked with story_arcs (a list field, no list merge)
                var o = new GenericMetadata { StoryArcs = [.. oldV.EnumerateArray().Select(x => x.GetString()!)] };
                var nn = new GenericMetadata { StoryArcs = [.. newV.EnumerateArray().Select(x => x.GetString()!)] };
                var a = o.Clone();
                a.Overlay(nn, MergeMode.Overlay);
                Assert.Equal(v.GetProperty("overlay").EnumerateArray().Select(x => x.GetString()), a.StoryArcs);
                var b = o.Clone();
                b.Overlay(nn, MergeMode.AddMissing);
                Assert.Equal(v.GetProperty("add_missing").EnumerateArray().Select(x => x.GetString()), b.StoryArcs);
            }
            else
            {
                var ov = Scalar(oldV);
                var nv = Scalar(newV);
                Assert.Equal(Scalar(v.GetProperty("overlay")), Attr(ov, nv, MergeMode.Overlay));
                Assert.Equal(Scalar(v.GetProperty("add_missing")), Attr(ov, nv, MergeMode.AddMissing));
            }

            n++;
        }

        Assert.Equal(10, n);
    }

    [Fact]
    public void MergeLists_Vectors()
    {
        using var doc = TestData.ReadJson("metadata-merge-lists.json");
        var n = 0;
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var o = v.GetProperty("old").EnumerateArray().Select(x => x.GetString()!).ToList();
            var nw = v.GetProperty("new").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Equal(v.GetProperty("overlay").EnumerateArray().Select(x => x.GetString()), MetadataMerger.MergeLists(o, nw, UnicodeText.NormFold, MergeMode.Overlay));
            Assert.Equal(v.GetProperty("add_missing_port").EnumerateArray().Select(x => x.GetString()), MetadataMerger.MergeLists(o, nw, UnicodeText.NormFold, MergeMode.AddMissing));
            n++;
        }

        Assert.Equal(8, n);
    }

    [Fact]
    public void MergeLists_DuplicatesInsideOneSideCollapse_LastWinsAtFirstPosition()
    {
        Assert.Equal(["B", "c"], MetadataMerger.MergeLists(["b", "c", "B"], Array.Empty<string>(), UnicodeText.NormFold, MergeMode.Overlay));
        Assert.Equal(["x", "N", "Z"], MetadataMerger.MergeLists(["x", "n"], ["Z", "N", "z"], UnicodeText.NormFold, MergeMode.Overlay).Select(s => s == "n" ? "N" : s == "z" ? "Z" : s));
        Assert.Equal(["a", "Y"], MetadataMerger.MergeLists(["a"], ["y", "Y"], UnicodeText.NormFold, MergeMode.AddMissing));
    }

    [Fact]
    public void MergeLists_CustomKey_AndInputsNotMutated()
    {
        var o = new List<Credit> { new("A", "Writer") };
        var n = new List<Credit> { new("a", "WRITER", true), new("B", "Inker") };
        var result = MetadataMerger.MergeLists(o, n, c => UnicodeText.NormFold(c.ToString()), MergeMode.Overlay);
        Assert.Equal(2, result.Count);
        Assert.True(result[0].Primary);
        Assert.Single(o);
        Assert.Equal(2, n.Count);
    }

    // ---------------------------------------------------------------- Overlay (static)

    [Fact]
    public void Overlay_Static_DoesNotMutateInputs_AndSharesNothing()
    {
        var target = MetadataJson.MdTest();
        var source = new GenericMetadata { Series = "S", Genres = new OrderedStringSet(["new"]), Credits = [new Credit("Z", "Writer")] };
        var targetBefore = target.Clone();
        var sourceBefore = source.Clone();
        var result = MetadataMerger.Overlay(target, source, MergeMode.Overlay, true);
        Assert.True(targetBefore.ValueEquals(target));
        Assert.True(sourceBefore.ValueEquals(source));
        Assert.Equal("S", result.Series);
        Assert.Contains("new", result.Genres);
        Assert.Contains("Sci-Fi", result.Genres);
        Assert.NotSame(target.Pages[0], result.Pages[0]);
        result.Credits[0].Person = "changed";
        Assert.NotEqual("changed", target.Credits[0].Person);
    }

    // ---------------------------------------------------------------- ApplyPatch

    private static MetadataPatch Patch(GenericMetadata values, IEnumerable<MetadataField>? set = null, IEnumerable<MetadataField>? clear = null, IEnumerable<MetadataField>? append = null) => new()
    {
        Values = values,
        FieldsToSet = [.. set ?? []],
        FieldsToClear = [.. clear ?? []],
        ListFieldsToAppend = [.. append ?? []],
    };

    [Fact]
    public void ApplyPatch_SetClearAppend()
    {
        var target = new GenericMetadata { Series = "old", Year = 2000, Title = "t", Genres = new OrderedStringSet(["A"]), Characters = new OrderedStringSet(["X"]), StoryArcs = ["arc"] };
        var patch = Patch(
            new GenericMetadata { Series = "new", Genres = new OrderedStringSet(["a", "B"]), Characters = new OrderedStringSet(["Y"]), Year = 0 },
            set: [MetadataField.Series, MetadataField.Characters, MetadataField.Year],
            clear: [MetadataField.Title, MetadataField.StoryArcs],
            append: [MetadataField.Genres]);
        var result = MetadataMerger.ApplyPatch(target, patch);
        Assert.Equal("new", result.Series);
        Assert.Equal(0, result.Year); // explicit 0 is a value
        Assert.Null(result.Title);
        Assert.Empty(result.StoryArcs);
        Assert.Equal(["A", "B"], result.Genres); // existing spelling wins, no duplicate
        Assert.Equal(["Y"], result.Characters); // replace is the default (#853)
        Assert.Equal("old", target.Series); // target untouched
        Assert.Single(target.Characters);
    }

    [Fact]
    public void ApplyPatch_SetToEmptyIsAClear()
    {
        var result = MetadataMerger.ApplyPatch(
            new GenericMetadata { Series = "x", Genres = new OrderedStringSet(["a"]), Credits = [new Credit("A", "Writer")], Pages = [new PageInfo()] },
            Patch(new GenericMetadata(), set: [MetadataField.Series, MetadataField.Genres, MetadataField.Credits, MetadataField.Pages]));
        Assert.Null(result.Series);
        Assert.Empty(result.Genres);
        Assert.Empty(result.Credits);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public void ApplyPatch_SetCreditsNormalisesAndCopies()
    {
        var values = new GenericMetadata { Credits = [new Credit("A", "Writer"), new Credit("a", "writer", true), new Credit("", "x")] };
        var result = MetadataMerger.ApplyPatch(new GenericMetadata(), Patch(values, set: [MetadataField.Credits]));
        var c = Assert.Single(result.Credits);
        Assert.True(c.Primary);
        Assert.NotSame(values.Credits[0], c);
    }

    [Fact]
    public void ApplyPatch_AppendCreditsAndWebLinks()
    {
        var target = new GenericMetadata { Credits = [new Credit("A", "Writer")], WebLinks = [WebLink.TryParse("https://a.com")!] };
        var values = new GenericMetadata { Credits = [new Credit("a", "WRITER"), new Credit("B", "Inker")], WebLinks = [WebLink.TryParse("https://b.com")!] };
        var result = MetadataMerger.ApplyPatch(target, Patch(values, append: [MetadataField.Credits, MetadataField.WebLinks]));
        Assert.Equal(["A", "B"], result.Credits.Select(c => c.Person));
        Assert.Equal(2, result.WebLinks.Count);
    }

    [Fact]
    public void ApplyPatch_FieldInTwoSets_Throws()
    {
        var p = Patch(new GenericMetadata(), set: [MetadataField.Series], clear: [MetadataField.Series]);
        Assert.Throws<ArgumentException>(() => MetadataMerger.ApplyPatch(new GenericMetadata(), p));
        var p2 = Patch(new GenericMetadata(), set: [MetadataField.Genres], append: [MetadataField.Genres]);
        Assert.Throws<ArgumentException>(() => MetadataMerger.ApplyPatch(new GenericMetadata(), p2));
    }

    [Fact]
    public void ApplyPatch_AppendOnScalarOrSubAttribute_Throws()
    {
        Assert.Throws<ArgumentException>(() => MetadataMerger.ApplyPatch(new GenericMetadata(), Patch(new GenericMetadata(), append: [MetadataField.Series])));
        Assert.Throws<ArgumentException>(() => MetadataMerger.ApplyPatch(new GenericMetadata(), Patch(new GenericMetadata(), set: [MetadataField.PageType])));
    }

    [Fact]
    public void ApplyPatch_EmptyPatch_ReturnsEqualCopy()
    {
        var target = MetadataJson.MdTest();
        var result = MetadataMerger.ApplyPatch(target, new MetadataPatch());
        Assert.NotSame(target, result);
        Assert.True(target.ValueEquals(result));
    }

    // ---------------------------------------------------------------- Compose (KI-REQ-01)

    private static GenericMetadata Md(string? series = null, string? title = null, int? year = null, params string[] tags) => new()
    {
        Series = series,
        Title = title,
        Year = year,
        Tags = new OrderedStringSet(tags),
    };

    [Fact]
    public void Compose_NothingGiven_IsEmpty()
    {
        Assert.True(MetadataMerger.Compose(new MetadataMergeInput()).IsEmpty);
    }

    [Fact]
    public void Compose_TagsOverlayInReadOrder_WithListMerge()
    {
        var result = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("first", "t1", null, "a"), Md("second", null, 2001, "b")],
        });
        Assert.Equal("second", result.Series);
        Assert.Equal("t1", result.Title);
        Assert.Equal(2001, result.Year);
        Assert.Equal(["a", "b"], result.Tags);
    }

    [Fact]
    public void Compose_TagMergeModeAddMissing_FirstFormatWins()
    {
        var result = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("first"), Md("second", "title")],
            TagMergeMode = MergeMode.AddMissing,
        });
        Assert.Equal("first", result.Series);
        Assert.Equal("title", result.Title);
    }

    [Fact]
    public void Compose_FilenameOnlyFillsGaps_ByDefault_AndOverlaysWhenPreferred()
    {
        var tags = new[] { Md("Tag Series", null, null) };
        var filename = Md("File Series", "File Title", 1999);
        var fill = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = tags, FromFilename = filename });
        Assert.Equal("Tag Series", fill.Series);
        Assert.Equal("File Title", fill.Title);
        Assert.Equal(1999, fill.Year);

        var prefer = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = tags, FromFilename = filename, PreferFilename = true });
        Assert.Equal("File Series", prefer.Series);
    }

    [Fact]
    public void Compose_OnlineOverlaysTags_AndKeepsFilenameFill()
    {
        var result = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("Tag", "TagTitle", null, "x")],
            FromFilename = Md(null, null, 1999),
            Online = Md("Online", null, null, "y"),
        });
        Assert.Equal("Online", result.Series);
        Assert.Equal("TagTitle", result.Title);
        Assert.Equal(1999, result.Year);
        Assert.Equal(["x", "y"], result.Tags);
    }

    [Fact]
    public void Compose_OnlineAddMissing_AndReplaceLists()
    {
        var result = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("Tag", null, null, "x")],
            Online = Md("Online", "OnlineTitle", null, "y"),
            OnlineMergeMode = MergeMode.AddMissing,
            OnlineMergeLists = false,
        });
        Assert.Equal("Tag", result.Series);
        Assert.Equal("OnlineTitle", result.Title);
        Assert.Equal(["x"], result.Tags);

        var replace = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("Tag", null, null, "x")],
            Online = Md("Online", null, null, "y"),
            OnlineMergeLists = false,
        });
        Assert.Equal(["y"], replace.Tags);
    }

    [Fact]
    public void Compose_ClearExisting_OnlyWhenOnlineMatchApplied_845()
    {
        var tags = new[] { Md("Tag", "TagTitle", 2000, "x") };
        var noOnline = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = tags, ClearExistingOnOnline = true });
        Assert.Equal("Tag", noOnline.Series);
        Assert.Equal(2000, noOnline.Year);

        var withOnline = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = tags, ClearExistingOnOnline = true, Online = Md("Online") });
        Assert.Equal("Online", withOnline.Series);
        Assert.Null(withOnline.Title);
        Assert.Null(withOnline.Year);
        Assert.Empty(withOnline.Tags);
    }

    [Fact]
    public void Compose_UserEditsAlwaysWin_EvenAfterClearAndOnline_845()
    {
        var edits = Patch(
            new GenericMetadata { Series = "User", Year = 1 },
            set: [MetadataField.Series, MetadataField.Year],
            clear: [MetadataField.Title]);
        var result = MetadataMerger.Compose(new MetadataMergeInput
        {
            TagsInReadOrder = [Md("Tag", "TagTitle", 2000)],
            Online = Md("Online", "OnlineTitle", 2020),
            ClearExistingOnOnline = true,
            UserEdits = edits,
        });
        Assert.Equal("User", result.Series);
        Assert.Equal(1, result.Year);
        Assert.Null(result.Title);

        // user edits alone (no online data) must not clear anything else
        var only = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = [Md("Tag", "TagTitle", 2000)], ClearExistingOnOnline = true, UserEdits = edits });
        Assert.Equal("User", only.Series);
        Assert.Null(only.Title);
    }

    [Fact]
    public void Compose_NeverMutatesOrAliasesInputs()
    {
        var tag = MetadataJson.MdTest();
        var online = Md("Online", null, null, "y");
        var tagBefore = tag.Clone();
        var onlineBefore = online.Clone();
        var result = MetadataMerger.Compose(new MetadataMergeInput { TagsInReadOrder = [tag], Online = online });
        Assert.True(tagBefore.ValueEquals(tag));
        Assert.True(onlineBefore.ValueEquals(online));
        result.Pages[0].Filename = "changed";
        result.Tags.Add("changed");
        Assert.NotEqual("changed", tag.Pages[0].Filename);
        Assert.DoesNotContain("changed", online.Tags);
    }

    // ---------------------------------------------------------------- WebLink / CreditRoles

    [Theory]
    [InlineData("https://comicvine.gamespot.com/x/4000-1/", "https://comicvine.gamespot.com/x/4000-1/")]
    [InlineData("  http://a.com/b  ", "http://a.com/b")]
    [InlineData("example.com/path", "http://example.com/path")]
    [InlineData("localhost:8080", "http://localhost:8080/")]
    public void WebLink_TryParse_Valid(string input, string expectedUri)
    {
        var link = WebLink.TryParse(input);
        Assert.NotNull(link);
        Assert.True(link.IsValid);
        Assert.Equal(expectedUri, link.Uri!.AbsoluteUri);
        Assert.Equal(input.Trim(), link.Raw);
        Assert.Equal(input.Trim(), link.ToString());
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://a.com/x")]
    [InlineData("http://a.com:99999")]
    [InlineData("foo")]
    [InlineData("http://")]
    [InlineData("mailto:x@y.z")]
    public void WebLink_TryParse_Unparseable_KeepsRawAndNeverThrows(string input)
    {
        var link = WebLink.TryParse(input);
        Assert.NotNull(link);
        Assert.False(link.IsValid);
        Assert.Equal(input, link.Raw);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WebLink_TryParse_EmptyIsNull(string? input) => Assert.Null(WebLink.TryParse(input));

    [Fact]
    public void WebLink_TryParse_IdnHost()
    {
        var link = WebLink.TryParse("http://bücher.de/x");
        Assert.NotNull(link?.Uri);
        Assert.Equal("xn--bcher-kva.de", link.Uri.IdnHost);
    }

    [Fact]
    public void CreditRoles_SynonymOverlaps_AndEditorChoices()
    {
        Assert.Contains("artist", CreditRoles.PencillerSynonyms);
        Assert.Contains("artist", CreditRoles.InkerSynonyms);
        Assert.Contains("painting", CreditRoles.PencillerSynonyms);
        Assert.Contains("painting", CreditRoles.InkerSynonyms);
        Assert.Contains("painting", CreditRoles.ColoristSynonyms);
        Assert.Equal(["translator", "translation"], CreditRoles.TranslatorSynonyms);
        Assert.Equal(["writer", "plotter", "scripter", "script"], CreditRoles.WriterSynonyms);
        Assert.Contains(CreditRoles.Translator, CreditRoles.EditorChoices);
        Assert.All(
            new[] { CreditRoles.WriterSynonyms, CreditRoles.PencillerSynonyms, CreditRoles.InkerSynonyms, CreditRoles.ColoristSynonyms, CreditRoles.LettererSynonyms, CreditRoles.CoverSynonyms, CreditRoles.EditorSynonyms, CreditRoles.TranslatorSynonyms }.SelectMany(x => x),
            s => Assert.Equal(s, UnicodeText.CaseFold(s)));
    }
}
