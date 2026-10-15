using System.Text.Json;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.Metadata;

/// <summary>GenericMetadata behaviour (spec 01 §3). Vectors: metadata-overlay/pages/credits/str/is-empty.json.</summary>
public sealed class GenericMetadataTests
{
    private static void AssertSame(GenericMetadata expected, GenericMetadata actual, string label)
    {
        var e = MetadataJson.SortedSets(expected);
        var a = MetadataJson.SortedSets(actual);
        Assert.True(e.ValueEquals(a), $"{label}\n--- expected ---\n{e.ToDisplayString()}\n--- actual ---\n{a.ToDisplayString()}");
    }

    private static List<JsonElement> Vectors(string file)
    {
        using var doc = TestData.ReadJson(file);
        return [.. doc.RootElement.EnumerateArray().Select(e => e.Clone())];
    }

    // ---------------------------------------------------------------- Overlay vectors

    [Fact]
    public void Overlay_Vectors()
    {
        var count = 0;
        foreach (var v in Vectors("metadata-overlay.json"))
        {
            var label = v.GetProperty("source").GetString()!;
            var mode = v.GetProperty("mode").GetString() == "add_missing" ? MergeMode.AddMissing : MergeMode.Overlay;
            var remove = new HashSet<MetadataField>();
            var md = MetadataJson.Load(v.GetProperty("md"));
            var input = MetadataJson.Load(v.GetProperty("new"), remove);
            var expected = MetadataJson.Load(v.GetProperty("expected"));
            if (v.GetProperty("expected").TryGetProperty("$replace", out var replace))
            {
                var patch = new MetadataPatch { Values = MetadataJson.Load(replace) };
                foreach (var p in replace.EnumerateObject())
                {
                    patch.FieldsToSet.Add(MetadataFieldInfo.FindByTemplateName(p.Name)!.Field);
                }

                expected = MetadataMerger.ApplyPatch(expected, patch);
            }

            if (v.TryGetProperty("expected_port_credits", out var portCredits))
            {
                expected.Credits = [.. portCredits.EnumerateArray().Select(MetadataJson.LoadCredit)];
            }

            var inputBefore = input.Clone();
            md.Overlay(input, mode, v.GetProperty("merge_lists").GetBoolean(), remove.Count > 0 ? remove : null);
            AssertSame(expected, md, label);
            Assert.True(inputBefore.ValueEquals(input), "source must not be modified: " + label);
            if (v.TryGetProperty("expected_credits_order_matters", out _))
            {
                Assert.Equal(expected.Credits, md.Credits);
            }

            count++;
        }

        Assert.Equal(15, count);
    }

    [Fact]
    public void Overlay_DoesNotAliasSourceObjects_B11()
    {
        var source = MetadataJson.MdTest();
        var target = new GenericMetadata();
        target.Overlay(source);
        Assert.NotSame(source.Pages[0], target.Pages[0]);
        Assert.NotSame(source.Credits[0], target.Credits[0]);
        Assert.NotSame(source.Genres, target.Genres);
        Assert.NotSame(source.Characters, target.Characters);
        target.Genres.Add("changed");
        target.Credits[0].Person = "changed";
        target.Pages[0].Type = "Other";
        target.StoryArcs.Add("x");
        Assert.DoesNotContain("changed", source.Genres);
        Assert.NotEqual("changed", source.Credits[0].Person);
        Assert.Equal("FrontCover", source.Pages[0].Type);
        Assert.Single(source.StoryArcs);
    }

    [Fact]
    public void Overlay_WithMergeLists_DoesNotAliasWhenOneSideIsEmpty_B11()
    {
        var source = new GenericMetadata { Tags = new OrderedStringSet(["a"]) };
        var target = new GenericMetadata();
        target.Overlay(source, MergeMode.Overlay, mergeLists: true);
        target.Tags.Add("b");
        Assert.Single(source.Tags);
    }

    [Fact]
    public void Overlay_AddMissing_MergeLists_KeepsOldOrderAndSpelling_B12()
    {
        var old = new GenericMetadata { StoryArcs = ["A"] };
        old.Overlay(new GenericMetadata { StoryArcs = ["B", "a"] }, MergeMode.AddMissing, mergeLists: true);
        Assert.Equal(["A", "B"], old.StoryArcs);
    }

    [Fact]
    public void Overlay_ZeroAndFalseOverwriteInOverlayMode_ButNotInAddMissing()
    {
        var a = new GenericMetadata { Day = 3, BlackAndWhite = true, CriticalRating = 4m };
        a.Overlay(new GenericMetadata { Day = 0, BlackAndWhite = false, CriticalRating = 0m });
        Assert.Equal(0, a.Day);
        Assert.False(a.BlackAndWhite);
        Assert.Equal(0m, a.CriticalRating);

        var b = new GenericMetadata { Day = 3, BlackAndWhite = true };
        b.Overlay(new GenericMetadata { Day = 0, BlackAndWhite = false }, MergeMode.AddMissing);
        Assert.Equal(3, b.Day);
        Assert.True(b.BlackAndWhite);
    }

    [Fact]
    public void Overlay_WhitespaceOnlyStringOverwrites_EmptyDoesNot()
    {
        var a = new GenericMetadata { Series = "x", Title = "t" };
        a.Overlay(new GenericMetadata { Series = " ", Title = "" });
        Assert.Equal(" ", a.Series);
        Assert.Equal("t", a.Title);
    }

    [Fact]
    public void Overlay_RemoveFields_ClearRegardlessOfMode()
    {
        foreach (var mode in new[] { MergeMode.Overlay, MergeMode.AddMissing })
        {
            var md = MetadataJson.MdTest();
            md.Overlay(new GenericMetadata { Series = "never" }, mode, true, new HashSet<MetadataField> { MetadataField.Series, MetadataField.Credits, MetadataField.Genres, MetadataField.Year });
            Assert.Null(md.Series);
            Assert.Empty(md.Credits);
            Assert.Empty(md.Genres);
            Assert.Null(md.Year);
            Assert.Equal("Anda's Game", md.Title);
        }
    }

    [Fact]
    public void Overlay_SelfOverlay_IsNoOp()
    {
        var md = MetadataJson.MdTest();
        var copy = md.Clone();
        md.Overlay(md, MergeMode.Overlay, true);
        Assert.True(copy.ValueEquals(md));
    }

    [Fact]
    public void Overlay_CreditsAreRenormalised_EvenWithoutNewCredits()
    {
        var md = new GenericMetadata
        {
            Credits = [new Credit("", "Writer"), new Credit("A", "Writer"), new Credit("a", "WRITER", true)],
        };
        md.Overlay(new GenericMetadata { Series = "s" });
        var credit = Assert.Single(md.Credits);
        Assert.Equal("A", credit.Person);
        Assert.True(credit.Primary);
    }

    [Fact]
    public void Overlay_PagesAreNeverListMerged()
    {
        var md = new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 0, Filename = "a" }] };
        md.Overlay(new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 0, Filename = "b" }, new PageInfo { ArchiveIndex = 1, Filename = "c" }] }, MergeMode.Overlay, true);
        Assert.Equal(["b", "c"], md.Pages.Select(p => p.Filename));
        md.Overlay(new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 5 }] }, MergeMode.AddMissing, true);
        Assert.Equal(2, md.Pages.Count);
    }

    [Fact]
    public void Overlay_StoryArcNumbers_AreReplacedAsAWhole()
    {
        var md = new GenericMetadata { StoryArcs = ["A"], StoryArcNumbers = ["1"] };
        md.Overlay(new GenericMetadata { StoryArcs = ["B"], StoryArcNumbers = ["2"] }, MergeMode.Overlay, true);
        Assert.Equal(["A", "B"], md.StoryArcs);
        Assert.Equal(["2"], md.StoryArcNumbers);
    }

    [Fact]
    public void Overlay_ImageHashesAndWebLinks_AreDeduplicated()
    {
        var md = new GenericMetadata { AlternateImages = [new ImageHash(1, "ahash", "u1")], WebLinks = [WebLink.TryParse("https://a.com/x")!] };
        md.Overlay(
            new GenericMetadata { AlternateImages = [new ImageHash(1, "ahash", "u1"), new ImageHash(2, "ahash", "u2")], WebLinks = [WebLink.TryParse("HTTPS://A.COM/X")!, WebLink.TryParse("https://b.com")!] },
            MergeMode.Overlay,
            true);
        Assert.Equal(2, md.AlternateImages.Count);
        Assert.Equal(2, md.WebLinks.Count);
    }

    // ---------------------------------------------------------------- IsEmpty / Clone / ValueEquals

    [Fact]
    public void IsEmpty_Vectors()
    {
        foreach (var v in Vectors("metadata-is-empty.json"))
        {
            var md = MetadataJson.Load(v.GetProperty("metadata"));
            Assert.True(v.GetProperty("expected_is_empty").GetBoolean() == md.IsEmpty, v.GetProperty("label").GetString());
        }
    }

    [Fact]
    public void Clone_IsDeepAndValueEqual()
    {
        var md = MetadataJson.MdTest();
        md.StoryArcNumbers = ["1"];
        md.Review = "r";
        var c = md.Clone();
        Assert.True(md.ValueEquals(c));
        c.Pages[0].Filename = "zzz";
        c.Credits[0].Person = "zzz";
        c.Genres.Add("new");
        c.StoryArcs.Add("new");
        c.WebLinks.Clear();
        Assert.NotEqual("zzz", md.Pages[0].Filename);
        Assert.NotEqual("zzz", md.Credits[0].Person);
        Assert.DoesNotContain("new", md.Genres);
        Assert.Single(md.StoryArcs);
        Assert.Single(md.WebLinks);
        Assert.False(md.ValueEquals(c));
    }

    [Fact]
    public void ValueEquals_DetectsEveryFieldDifference()
    {
        var baseMd = MetadataJson.MdTest();
        baseMd.StoryArcNumbers = ["1"];
        var mutations = new Action<GenericMetadata>[]
        {
            m => m.DataOrigin = null,
            m => m.IssueId = "x",
            m => m.OriginalHash = new FileHash("md5", "x"),
            m => m.Series = "x",
            m => m.SeriesAliases.Add("x"),
            m => m.Issue = "9",
            m => m.IssueCount = 99,
            m => m.Title = "x",
            m => m.TitleAliases.Add("x"),
            m => m.Volume = 9,
            m => m.VolumeCount = 9,
            m => m.Genres.Add("x"),
            m => m.Description = "x",
            m => m.Notes = "x",
            m => m.AlternateSeries = "x",
            m => m.AlternateNumber = "x",
            m => m.AlternateCount = 9,
            m => m.StoryArcs.Add("x"),
            m => m.StoryArcNumbers.Add("x"),
            m => m.SeriesGroups.Add("x"),
            m => m.Gtin = "x",
            m => m.Publisher = "x",
            m => m.Imprint = "x",
            m => m.Day = 9,
            m => m.Month = 9,
            m => m.Year = 1,
            m => m.Language = "x",
            m => m.Country = "x",
            m => m.WebLinks.Add(WebLink.TryParse("https://x.com")!),
            m => m.Format = "x",
            m => m.Manga = "x",
            m => m.BlackAndWhite = true,
            m => m.MaturityRating = "x",
            m => m.CriticalRating = 1m,
            m => m.Review = "x",
            m => m.MainCharacterOrTeam = "x",
            m => m.ScanInfo = "x",
            m => m.Tags.Add("x"),
            m => m.Pages[3].Bookmark = "x",
            m => m.PageCount = 1,
            m => m.Characters.Add("x"),
            m => m.Teams.Add("x"),
            m => m.Locations.Add("x"),
            m => m.Credits[0].Primary = true,
            m => m.Price = 1m,
            m => m.IsVersionOf = "x",
            m => m.Rights = "x",
            m => m.Identifier = "x",
            m => m.LastMark = "x",
            m => m.CoverImage = new ImageHash(1, "a", "u"),
            m => m.AlternateImages.Add(new ImageHash(1, "a", "u")),
        };
        foreach (var mutate in mutations)
        {
            var c = baseMd.Clone();
            mutate(c);
            Assert.False(baseMd.ValueEquals(c));
            Assert.False(c.ValueEquals(baseMd));
        }
    }

    [Fact]
    public void ValueEquals_NullAndEmptyStringAreEqual_DecimalScaleIgnored()
    {
        Assert.True(new GenericMetadata { Series = null, CriticalRating = 3.0m }.ValueEquals(new GenericMetadata { Series = "", CriticalRating = 3m }));
        Assert.False(new GenericMetadata { Day = 0 }.ValueEquals(new GenericMetadata()));
    }

    // ---------------------------------------------------------------- Pages

    [Fact]
    public void Pages_Vectors()
    {
        var checkedCount = 0;
        foreach (var v in Vectors("metadata-pages.json"))
        {
            var kind = v.GetProperty("kind").GetString();
            switch (kind)
            {
                case "apply_default_page_list":
                {
                    var md = new GenericMetadata { Pages = [.. v.GetProperty("pages").EnumerateArray().Select(MetadataJson.LoadPage)] };
                    var names = v.GetProperty("page_list").EnumerateArray().Select(x => x.GetString()!).ToList();
                    md.ApplyDefaultPageList(names);
                    var pagesKey = v.TryGetProperty("expected_pages_port", out _) ? "expected_pages_port" : "expected_pages";
                    var countKey = v.TryGetProperty("expected_page_count_port", out _) ? "expected_page_count_port" : "expected_page_count";
                    var expected = v.GetProperty(pagesKey).EnumerateArray().Select(MetadataJson.LoadPage).ToList();
                    Assert.Equal(expected, md.Pages);
                    Assert.Equal(v.GetProperty(countKey).GetInt32(), md.PageCount);
                    if (v.TryGetProperty("cover_page_index_list", out var covers))
                    {
                        Assert.Equal(covers.EnumerateArray().Select(x => x.GetInt32()), md.GetCoverPageIndexList());
                        Assert.Equal(v.GetProperty("archive_index_of_display_0").GetInt32(), md.GetArchivePageIndex(0));
                    }

                    break;
                }

                case "get_cover_page_index_list":
                {
                    var md = new GenericMetadata { Pages = [.. v.GetProperty("pages").EnumerateArray().Select(MetadataJson.LoadPage)] };
                    Assert.Equal(v.GetProperty("expected").EnumerateArray().Select(x => x.GetInt32()), md.GetCoverPageIndexList());
                    break;
                }

                case "is_double_page":
                {
                    var p = new PageInfo
                    {
                        Width = v.GetProperty("width").ValueKind == JsonValueKind.Null ? null : v.GetProperty("width").GetInt32(),
                        Height = v.GetProperty("height").ValueKind == JsonValueKind.Null ? null : v.GetProperty("height").GetInt32(),
                        DoublePage = v.GetProperty("double_page").ValueKind == JsonValueKind.Null ? null : v.GetProperty("double_page").GetBoolean(),
                    };
                    Assert.Equal(v.GetProperty("expected").GetBoolean(), p.IsDoublePage());
                    break;
                }

                case "set_type":
                {
                    var p = new PageInfo();
                    p.SetType(v.GetProperty("input").GetString());
                    Assert.Equal(v.GetProperty("expected").GetString(), p.Type);
                    break;
                }

                default:
                    throw new InvalidOperationException(kind);
            }

            checkedCount++;
        }

        Assert.Equal(22, checkedCount);
    }

    [Fact]
    public void ApplyDefaultPageList_EmptyListAndNoPages_DoesNotThrow_B05()
    {
        var md = new GenericMetadata();
        var warnings = md.ApplyDefaultPageList([]);
        Assert.Empty(md.Pages);
        Assert.Equal(0, md.PageCount);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ApplyDefaultPageList_DropsEntriesBeyondImageList_AndWarns_B06()
    {
        var md = new GenericMetadata
        {
            Pages = [.. Enumerable.Range(0, 30).Select(i => new PageInfo { ArchiveIndex = i, DisplayIndex = i })],
        };
        var warnings = md.ApplyDefaultPageList([.. Enumerable.Range(0, 24).Select(i => $"{i}.jpg")]);
        Assert.Equal(24, md.Pages.Count);
        Assert.Equal(24, md.PageCount);
        Assert.All(md.Pages, p => Assert.NotEqual("", p.Filename));
        Assert.Equal("ComicInfo lists 30 pages, archive has 24 images; 6 entries dropped", Assert.Single(warnings));
    }

    [Fact]
    public void ApplyDefaultPageList_ExistingPagesWithNegativeIndexAreDropped_AndDuplicatesLastWins()
    {
        var md = new GenericMetadata
        {
            Pages =
            [
                new PageInfo { ArchiveIndex = -1, Type = "Story" },
                new PageInfo { ArchiveIndex = 0, Bookmark = "first" },
                new PageInfo { ArchiveIndex = 0, Bookmark = "second" },
            ],
        };
        var warnings = md.ApplyDefaultPageList(["a", "b"]);
        Assert.Equal("second", md.Pages[0].Bookmark);
        Assert.Equal(2, md.Pages.Count);
        Assert.Single(warnings);
    }

    [Fact]
    public void MultiValuePageType_FrontCoverStory_IsRecognisedAsCover()
    {
        var md = new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 1, DisplayIndex = 1, Type = "FrontCover Story" }, new PageInfo { ArchiveIndex = 0, DisplayIndex = 0 }] };
        md.ApplyDefaultPageList(["a", "b"]);
        Assert.Equal("FrontCover Story", md.Pages[1].Type);
        Assert.Equal("", md.Pages[0].Type); // no second cover is added
        Assert.Equal([1], md.GetCoverPageIndexList());
    }

    [Fact]
    public void ApplyDefaultPageList_FrontCoverCompareIsCaseSensitive()
    {
        var md = new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 1, DisplayIndex = 1, Type = "frontcover" }] };
        md.ApplyDefaultPageList(["a", "b"]);
        Assert.Equal("FrontCover", md.Pages[0].Type);
    }

    [Fact]
    public void GetArchivePageIndex_RangeAndOrder()
    {
        var md = new GenericMetadata
        {
            Pages =
            [
                new PageInfo { ArchiveIndex = 0, DisplayIndex = 2 },
                new PageInfo { ArchiveIndex = 1, DisplayIndex = 0 },
                new PageInfo { ArchiveIndex = 2, DisplayIndex = 1 },
            ],
        };
        Assert.Equal(1, md.GetArchivePageIndex(0));
        Assert.Equal(2, md.GetArchivePageIndex(1));
        Assert.Equal(0, md.GetArchivePageIndex(2));
        Assert.Equal(0, md.GetArchivePageIndex(3));
        Assert.Equal(0, md.GetArchivePageIndex(-1));
        Assert.Equal(0, new GenericMetadata().GetArchivePageIndex(0));
        Assert.Equal([1], md.GetCoverPageIndexList());
    }

    // ---------------------------------------------------------------- Credits

    [Fact]
    public void Credits_Vectors()
    {
        var count = 0;
        foreach (var v in Vectors("metadata-credits.json"))
        {
            var kind = v.GetProperty("kind").GetString();
            if (kind == "get_primary_credit")
            {
                var md = new GenericMetadata { Credits = [.. v.GetProperty("credits").EnumerateArray().Select(MetadataJson.LoadCredit)] };
                var result = md.GetPrimaryCredit(v.GetProperty("role").GetString()!);
                var expected = v.GetProperty("expected");
                if (expected.ValueKind == JsonValueKind.Null)
                {
                    Assert.Null(result);
                }
                else
                {
                    Assert.Equal(MetadataJson.LoadCredit(expected), result);
                }
            }
            else
            {
                var md = new GenericMetadata();
                foreach (var call in v.GetProperty("calls").EnumerateArray())
                {
                    md.AddCredit(MetadataJson.LoadCredit(call.TryGetProperty("credit", out var c) ? c : call));
                }

                var key = v.TryGetProperty("expected_port", out _) ? "expected_port" : "expected_original";
                Assert.Equal(v.GetProperty(key).EnumerateArray().Select(MetadataJson.LoadCredit), md.Credits);
            }

            count++;
        }

        Assert.Equal(15, count);
    }

    [Fact]
    public void AddCredit_ClonesInput_AndReturnsWhetherAppended()
    {
        var md = new GenericMetadata();
        var credit = new Credit("A", "Writer");
        Assert.True(md.AddCredit(credit));
        Assert.NotSame(credit, md.Credits[0]);
        Assert.False(md.AddCredit("a", "writer", primary: true));
        Assert.True(md.Credits[0].Primary);
        Assert.False(md.AddCredit("", "Writer"));
        Assert.True(md.AddCredit(" ", "Writer")); // only exactly "" is dropped
        Assert.Equal(2, md.Credits.Count);
        Assert.False(credit.Primary);
    }

    [Fact]
    public void GetPrimaryCredit_RoleIsCaseFoldedOnly()
    {
        var md = new GenericMetadata { Credits = [new Credit("A", "Penciller")] };
        Assert.Null(md.GetPrimaryCredit("penciler"));
        Assert.Null(md.GetPrimaryCredit("Penciller "));
        Assert.NotNull(md.GetPrimaryCredit("PENCILLER"));
    }

    // ---------------------------------------------------------------- FixPublisher (B-17)

    private static IPublisherRegistry Registry()
    {
        var map = new Dictionary<string, (string Imprint, string Publisher)>(StringComparer.OrdinalIgnoreCase)
        {
            ["aircel"] = ("Aircel Comics", "Marvel"),
            ["marvel"] = ("", "Marvel"),
            ["marvel comics"] = ("", "Marvel"),
            ["vertigo"] = ("Vertigo", "DC Comics"),
            ["dc comics"] = ("", "DC Comics"),
        };
        var reg = Substitute.For<IPublisherRegistry>();
        reg.GetPublisher(Arg.Any<string>()).Returns(ci => map.TryGetValue(ci.Arg<string>(), out var r) ? r : ("", ci.Arg<string>()));
        return reg;
    }

    [Theory]
    [InlineData("aircel", null, "Marvel", "Aircel Comics")]
    [InlineData("Marvel", "Mar", "Marvel", "Mar")] // B-17: substring no longer clears the imprint
    [InlineData("Marvel", "aircel", "Marvel", "aircel")]
    [InlineData("nothing", null, "nothing", "")]
    [InlineData("vertigo", "Black Label", "DC Comics", "Black Label")]
    [InlineData("DC Comics", "DC", "DC Comics", "DC")]
    [InlineData("DC Comics", null, "DC Comics", "")]
    [InlineData("DC Comics", "dc comics", "DC Comics", "")]
    [InlineData("Marvel", "AIRCEL COMICS", "Marvel", "AIRCEL COMICS")]
    public void FixPublisher(string publisher, string? imprint, string expectedPublisher, string expectedImprint)
    {
        var md = new GenericMetadata { Publisher = publisher, Imprint = imprint };
        md.FixPublisher(Registry());
        Assert.Equal(expectedPublisher, md.Publisher);
        Assert.Equal(expectedImprint, md.Imprint);
    }

    [Fact]
    public void FixPublisher_NullPublisher_DoesNothing()
    {
        var md = new GenericMetadata { Imprint = null };
        md.FixPublisher(Registry());
        Assert.Null(md.Publisher);
        Assert.Null(md.Imprint);
    }

    [Fact]
    public void FixPublisher_ImprintCasingIsCanonicalised()
    {
        var reg = Substitute.For<IPublisherRegistry>();
        reg.GetPublisher("x").Returns(("Aircel Comics", "Marvel"));
        var md = new GenericMetadata { Publisher = "x", Imprint = "AIRCEL comics" };
        md.FixPublisher(reg);
        Assert.Equal("Aircel Comics", md.Imprint);
    }

    // ---------------------------------------------------------------- ToDisplayString

    [Fact]
    public void ToDisplayString_Vectors()
    {
        foreach (var v in Vectors("metadata-str.json"))
        {
            var md = MetadataJson.Load(v.GetProperty("metadata"));
            var expected = v.GetProperty("expected").GetString()!;

            // Port deviation: lists print as "a, b" instead of Python reprs.
            expected = Regex.Replace(expected, @"\['([^']*)'\]", "$1");
            Assert.Equal(expected, md.ToDisplayString());
        }
    }

    [Fact]
    public void ToDisplayString_PrimaryCreditsAndZeroValues()
    {
        var md = new GenericMetadata { Day = 0, BlackAndWhite = true, Credits = [new Credit("A", "Writer", true, "en")], Price = 3m };
        Assert.Equal("day:             0\nprice:           3.0\nblack_and_white: True\ncredit:          Writer: A [en] [P]\n", md.ToDisplayString());
        Assert.Equal("No metadata", new GenericMetadata { Day = 0, BlackAndWhite = false }.ToDisplayString());
    }
}
