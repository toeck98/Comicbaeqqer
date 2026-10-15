using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;

namespace ComicBaeqqer.Tagging.Tests.Identification;

// Module tagging-identify, part 2: pure logic against the spec vectors (docs/spec/06 §3.4 - §3.12).
public sealed class IdentifyVectorTests
{
    private static List<JsonElement> Cases(string file)
    {
        using var doc = TestData.ReadJson(file);
        return doc.RootElement.EnumerateArray().Select(x => x.Clone()).ToList();
    }

    public static IEnumerable<object[]> Idx(string file) => Cases(file).Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> SearchKeyIdx() => Idx("identify-search-keys.json");

    public static IEnumerable<object[]> FilterIdx() => Idx("identify-filter-series.json");

    public static IEnumerable<object[]> DecisionIdx() => Idx("identify-decision.json");

    public static IEnumerable<object[]> TpbIdx() => Idx("identify-tpb.json");

    public static IEnumerable<object[]> LeadingIdx() => Idx("gui-dialogs-leading-numbers.json");

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    [Theory]
    [MemberData(nameof(SearchKeyIdx))]
    public void SearchKeysVectors(int i)
    {
        var c = Cases("identify-search-keys.json")[i];
        var m = c.GetProperty("metadata");
        var md = new GenericMetadata
        {
            Series = Str(m, "series"),
            Issue = Str(m, "issue"),
            AlternateNumber = Str(m, "alternate_number"),
            Month = Int(m, "month"),
            Year = Int(m, "year"),
            IssueCount = Int(m, "issue_count"),
            AlternateCount = Int(m, "alternate_count"),
            Publisher = Str(m, "publisher"),
            Imprint = Str(m, "imprint"),
        };
        for (var p = 0; p < (Int(m, "pagesLength") ?? 0); p++)
        {
            md.Pages.Add(new PageInfo { ArchiveIndex = p, DisplayIndex = p });
        }

        var keys = IdentifySupport.GetSearchKeys(md);
        if (c.TryGetProperty("expectedPort", out var port))
        {
            Assert.Equal(Str(port, "issue_number"), keys.IssueNumber);
            return;
        }

        var e = c.GetProperty("expected");
        Assert.Equal(Str(e, "series"), keys.Series);
        Assert.Equal(Str(e, "issue_number"), keys.IssueNumber);
        Assert.Equal(Str(e, "alternate_number"), keys.AlternateNumber);
        Assert.Equal(Int(e, "month"), keys.Month);
        Assert.Equal(Int(e, "year"), keys.Year);
        Assert.Equal(Int(e, "issue_count"), keys.IssueCount);
        Assert.Equal(Int(e, "alternate_count"), keys.AlternateCount);
        Assert.Equal(Str(e, "publisher"), keys.Publisher);
        Assert.Equal(Str(e, "imprint"), keys.Imprint);
        Assert.Equal(Int(e, "page_count"), keys.PageCount);
    }

    [Theory]
    [MemberData(nameof(FilterIdx))]
    public void FilterSeriesVectors(int i)
    {
        var c = Cases("identify-filter-series.json")[i];
        var series = c.GetProperty("series").EnumerateArray().Select(s =>
        {
            var cs = new ComicSeries
            {
                Id = s.GetProperty("id").GetString()!,
                Name = s.GetProperty("name").GetString()!,
                StartYear = Int(s, "start_year"),
                Publisher = Str(s, "publisher") ?? "",
            };
            foreach (var a in s.GetProperty("aliases").EnumerateArray())
            {
                cs.Aliases.Add(a.GetString()!);
            }

            return cs;
        }).ToList();
        var options = new IdentifierOptions
        {
            SeriesMatchIdentifyThreshold = c.GetProperty("seriesMatchIdentifyThresh").GetInt32(),
            UsePublisherFilter = c.GetProperty("usePublisherFilter").GetBoolean(),
            PublisherFilter = [.. c.GetProperty("publisherFilter").EnumerateArray().Select(x => x.GetString()!)],
        };

        var kept = IdentifySupport.FilterSeries(c.GetProperty("termsSeries").GetString()!, Int(c, "termsYear"), series, options);

        Assert.Equal(c.GetProperty("expectedIds").EnumerateArray().Select(x => x.GetString()), kept.Select(s => s.Id));
    }

    private static IssueResult R(string id, int distance) =>
        new(new Score(distance, "", 0, "0", 0), new ComicSeries { Id = "s" + id, Name = "S" }, new GenericMetadata { IssueId = id });

    [Theory]
    [MemberData(nameof(DecisionIdx))]
    public async Task DecisionVectors(int i)
    {
        var c = Cases("identify-decision.json")[i];
        List<IssueResult> Round(JsonElement arr) => [.. arr.EnumerateArray().Select(x => R(x.GetProperty("id").GetString()!, x.GetProperty("distance").GetInt32()))];
        var r1 = Round(c.GetProperty("round1"));
        var r2 = c.GetProperty("round2").ValueKind == JsonValueKind.Null ? null : Round(c.GetProperty("round2"));
        var consulted = false;
        var options = new IdentifierOptions();

        var rounds = await IdentifySupport.RunRoundsAsync(
            alternates =>
            {
                if (alternates)
                {
                    consulted = true;
                }

                return Task.FromResult(alternates ? r2! : r1);
            },
            options,
            _ => { });
        var outcome = IdentifySupport.Classify(rounds.Final, options, _ => { });

        Assert.Equal(c.GetProperty("round2Consulted").GetBoolean(), consulted);
        var expectedResult = c.GetProperty("expectedResult").GetString();
        Assert.Equal(expectedResult, ToPython(outcome));

        // The vectors describe the ORIGINAL behaviour: multiple good matches return the "full" list (ID-B9).
        var expectedIds = c.GetProperty("expectedIds").EnumerateArray().Select(x => x.GetString()).ToList();
        var original = outcome == IdentificationOutcome.MultipleGoodMatches ? rounds.Full : rounds.Final;
        Assert.Equal(expectedIds, original.Select(x => x.Metadata.IssueId));

        // Port behaviour (ID-B9): the pared list is returned, never more than the original.
        Assert.All(rounds.Final, x => Assert.Contains(x.Metadata.IssueId, expectedIds));
        if (outcome == IdentificationOutcome.MultipleGoodMatches)
        {
            Assert.All(rounds.Final, x => Assert.True(x.Distance <= rounds.Final[0].Distance + options.MinScoreDistance));
        }
    }

    private static string ToPython(IdentificationOutcome o) => o switch
    {
        IdentificationOutcome.SingleGoodMatch => "single_good_match",
        IdentificationOutcome.NoMatches => "no_matches",
        IdentificationOutcome.SingleBadCoverScore => "single_bad_cover_score",
        IdentificationOutcome.MultipleBadCoverScores => "multiple_bad_cover_scores",
        IdentificationOutcome.MultipleGoodMatches => "multiple_good_matches",
        _ => o.ToString(),
    };

    [Fact]
    public async Task ParedListIsReturnedForMultipleGoodMatches_IdB9()
    {
        var r1 = new List<IssueResult> { R("a", 2), R("b", 4), R("c", 30), R("d", 40), R("e", 100), R("f", 6) };
        var options = new IdentifierOptions();

        var rounds = await IdentifySupport.RunRoundsAsync(_ => Task.FromResult(r1), options, _ => { });

        Assert.Equal(["a", "b", "f"], rounds.Final.Select(x => x.Metadata.IssueId));
        Assert.Equal(6, rounds.Full.Count);
    }

    [Theory]
    [MemberData(nameof(TpbIdx))]
    public void TpbVectorsOriginalFormatList(int i)
    {
        var c = Cases("identify-tpb.json")[i];
        var md = TpbMd(Str(c, "title"), Str(c, "format"), c.GetProperty("pageCount").GetInt32());

        Assert.Equal(c.GetProperty("expectedOriginal").GetBoolean(), IdentifySupport.ComicIsTpb(md, legacyFormats: true));
    }

    private static GenericMetadata TpbMd(string? title, string? format, int pages)
    {
        var md = new GenericMetadata { Title = title, Format = format };
        for (var p = 0; p < pages; p++)
        {
            md.Pages.Add(new PageInfo { ArchiveIndex = p, DisplayIndex = p });
        }

        return md;
    }

    [Theory]
    [InlineData("Annual")]
    [InlineData("One-Shot")]
    [InlineData("Giant-Size")]
    [InlineData("Special")]
    [InlineData("Year One")]
    public void SingleIssueFormatsAreNotTpb_IdB7(string format) =>
        Assert.False(IdentifySupport.ComicIsTpb(TpbMd("Anda's Game", format, 24)));

    [Theory]
    [InlineData("TPB")]
    [InlineData("Trade Paper Back")]
    [InlineData("Hardcover")]
    [InlineData("Box Set")]
    public void CollectedEditionFormatsAreTpb_IdB7(string format) =>
        Assert.True(IdentifySupport.ComicIsTpb(TpbMd("Anda's Game", format, 24)));

    [Fact]
    public void TpbFilterRemovesMismatchesAndFallsBackWhenNothingIsLeft()
    {
        var options = new IdentifierOptions { TpbDetection = true };
        var local = TpbMd("Story", null, 24);
        var tpb = new IssueResult(new Score(1, "", 0, "0", 0), new ComicSeries { Id = "1", Name = "A" }, TpbMd("Story TPB", null, 0));
        var single = new IssueResult(new Score(2, "", 0, "0", 0), new ComicSeries { Id = "2", Name = "B" }, TpbMd("Story", null, 0));

        Assert.Equal(["2"], IdentifySupport.FilterTpb(local, [tpb, single], options, _ => { }).Select(r => r.Series.Id));
        Assert.Equal(["1"], IdentifySupport.FilterTpb(local, [tpb, tpb], options with { }, _ => { }).Select(r => r.Series.Id).Distinct());
        Assert.Equal(2, IdentifySupport.FilterTpb(local, [tpb, single], options with { TpbDetection = false }, _ => { }).Count);
    }

    [Fact]
    public void TpbFilterDropsOneIssueSeriesWhenLocalCountIsLarger()
    {
        var options = new IdentifierOptions { TpbDetection = true };
        var local = TpbMd("Story", null, 24);
        local.IssueCount = 12;
        var oneShot = new IssueResult(new Score(1, "", 0, "0", 0), new ComicSeries { Id = "1", Name = "A", CountOfIssues = 1 }, TpbMd("Story", null, 0));
        var ongoing = new IssueResult(new Score(2, "", 0, "0", 0), new ComicSeries { Id = "2", Name = "B", CountOfIssues = 30 }, TpbMd("Story", null, 0));

        Assert.Equal(["2"], IdentifySupport.FilterTpb(local, [oneShot, ongoing], options, _ => { }).Select(r => r.Series.Id));
    }

    [Theory]
    [MemberData(nameof(LeadingIdx))]
    public void LeadingNumbersRecommendedVectors(int i)
    {
        var c = Cases("gui-dialogs-leading-numbers.json")[i];
        var input = c.GetProperty("input").GetString()!;

        Assert.Equal(c.GetProperty("recommended").GetString(), IdentifySupport.StripLeadingNumbers(input));
    }

    [Theory]
    [InlineData("1", "001", true)]
    [InlineData("1", "1.0", true)]
    [InlineData("001", "1.0", true)]
    [InlineData("1", "2", false)]
    [InlineData("1MU", "1.MU", true)]
    [InlineData("1.MU", "1.MU", true)]
    [InlineData("1.MU", "1", false)]
    [InlineData("½", "½", true)]
    [InlineData("0.5", "½", true)]
    [InlineData("5AU", "5au", true)]
    [InlineData("5", "5AU", false)]
    [InlineData("-", "-", true)]
    [InlineData("", "", false)]
    [InlineData(null, "1", false)]
    public void IssueNumbersAreComparedNormalised(string? a, string? b, bool same) =>
        Assert.Equal(same, IdentifySupport.SameIssueNumber(a, b));

    [Theory]
    [InlineData(IdentificationOutcome.SingleGoodMatch, false, OperationStatusCode.Success, MatchStatus.GoodMatch)]
    [InlineData(IdentificationOutcome.NoMatches, false, OperationStatusCode.NoMatch, MatchStatus.NoMatch)]
    [InlineData(IdentificationOutcome.SingleBadCoverScore, false, OperationStatusCode.LowConfidence, MatchStatus.LowConfidenceMatch)]
    [InlineData(IdentificationOutcome.SingleBadCoverScore, true, OperationStatusCode.Success, MatchStatus.LowConfidenceMatch)]
    [InlineData(IdentificationOutcome.MultipleBadCoverScores, true, OperationStatusCode.LowConfidence, MatchStatus.LowConfidenceMatch)]
    [InlineData(IdentificationOutcome.MultipleGoodMatches, false, OperationStatusCode.MultipleMatches, MatchStatus.MultipleMatch)]
    [InlineData(IdentificationOutcome.Failed, false, OperationStatusCode.FetchFailed, MatchStatus.GoodMatch)]
    public void MapOutcomeTable(IdentificationOutcome outcome, bool save, OperationStatusCode status, MatchStatus match)
    {
        var (s, m) = IssueIdentifier.MapOutcome(outcome, save);

        Assert.Equal(status.ToString(), s.ToString());
        Assert.Equal(match, m);
    }

    public enum OperationStatusCode
    {
        Success,
        NoMatch,
        LowConfidence,
        MultipleMatches,
        FetchFailed,
    }
}
