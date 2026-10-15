#pragma warning disable xUnit1051 // fakes do not need the test cancellation token
using System.Net;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Identification;

internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return respond(request, cancellationToken);
    }
}

internal sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal sealed class StubHasher : IImageHasher
{
    public DecodedImage? Decode(ReadOnlySpan<byte> encodedImage) => null;

    public ulong ComputeHash(DecodedImage image, HashKind kind) => 0;

    public ImageHashes? ComputeHashes(ReadOnlySpan<byte> encodedImage) => encodedImage.Length == 0 ? null : new ImageHashes(0xF, 0xD, 0xA);
}

public sealed class QuickTagServiceTests : IDisposable
{
    private const string Cv = "comicvine.gamespot.com";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qt-" + Guid.NewGuid().ToString("N"));
    private readonly IMetadataSource _source = Substitute.For<IMetadataSource>();
    private readonly IComicArchive _archive = Substitute.For<IComicArchive>();
    private readonly QuickTagSettings _settings = new();
    private string _body = "{\"results\":[]}";
    private HttpStatusCode _status = HttpStatusCode.OK;
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _custom;

    public QuickTagServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _source.Id.Returns("comicvine");
        _source.Website.Returns("https://comicvine.gamespot.com");
        _archive.Path.Returns("a.cbz");
        _archive.SeemsToBeAComicArchive().Returns(true);
        _archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new PageReadResult(0, "1.jpg", [1, 2, 3], "image/jpeg", null));
        Handler = new StubHandler((req, ct) => _custom is not null
            ? _custom(req, ct)
            : Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") }));
    }

    private StubHandler Handler { get; }

    private QuickTagService Create() => new(new StubFactory(Handler), new MetadataSourceRegistry([_source]), new StubHasher(), new AppPaths(_dir, _dir));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private static string Json(params (string Id, string Kind, int Distance)[] hits) =>
        "{\"results\":[" + string.Join(",", hits.Select(h => $"{{\"Hash\":{{\"Hash\":{{0}},\"Kind\":\"{h.Kind}\"}},\"ID\":{{\"Domain\":\"{Cv}\",\"ID\":\"{h.Id}\"}},\"Distance\":{h.Distance},\"EquivalentIDs\":[]}}".Replace("{0}", "12345"))) + "]}";

    private static (string, string, int)[] Three(string id, int d) => [(id, "phash", d), (id, "dhash", d), (id, "ahash", d)];

    private static GenericMetadata Md(string id, string? series = "Batman", string? issue = "1") => new() { IssueId = id, Series = series, Issue = issue };

    private void Fetch(params GenericMetadata[] mds)
    {
        _source.FetchIssuesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<GenericMetadata>>([.. mds.Where(m => ((IReadOnlyList<string>)ci[0]).Contains(m.IssueId!))]));
        _source.FetchIssueAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(mds.FirstOrDefault(m => m.IssueId == (string)ci[0])));
    }

    private Task<QuickTagOutcome> RunAsync(GenericMetadata? terms = null, bool select = false, CancellationToken ct = default) =>
        Create().IdentifyAsync(_archive, terms ?? new GenericMetadata { Series = "Batman", Issue = "1" }, _settings, "comicvine", select, ct);

    // ---- request (spec 06 §6.3, QT-9) ----

    [Fact]
    public async Task Request_UsesExactParameterOrderAndHexEncoding()
    {
        await RunAsync();
        var uri = Assert.Single(Handler.Requests);
        Assert.Equal("https://comic-hasher.narnian.us/match_cover_hash?max=8&ahash=f&dhash=d&phash=a&exactOnly=True", uri.ToString());
    }

    [Fact]
    public void BuildRequestUri_UnselectedKindsAreEmptyAndExactOnlyIsCapitalised()
    {
        var uri = QuickTagService.BuildRequestUri("https://h.example/x", 5, [HashKind.PHash], new ImageHashes(255, 0, 4096), false);
        Assert.Equal("https://h.example/x/match_cover_hash?max=5&ahash=&dhash=&phash=1000&exactOnly=False", uri.ToString());
    }

    [Fact]
    public void BuildRequestUri_HashZeroIsSingleDigitAndFullRangeIsNotPadded()
    {
        var uri = QuickTagService.BuildRequestUri("https://h.example/", 8, [HashKind.AHash, HashKind.DHash, HashKind.PHash], new ImageHashes(0, ulong.MaxValue, 1), true);
        Assert.Equal("https://h.example/match_cover_hash?max=8&ahash=0&dhash=ffffffffffffffff&phash=1&exactOnly=True", uri.ToString());
    }

    [Theory]
    [InlineData("https://host/hasher/")]
    [InlineData("https://host/hasher")]
    public void BuildRequestUri_Qt9_KeepsBasePath(string url)
    {
        var uri = QuickTagService.BuildRequestUri(url, 8, [HashKind.PHash], new ImageHashes(1, 1, 1), true);
        Assert.Equal("/hasher/match_cover_hash", uri.AbsolutePath);
    }

    [Fact]
    public async Task Request_EmptyKindListFallsBackToAllKinds()
    {
        _settings.Hash = [];
        await RunAsync();
        Assert.Contains("ahash=f&dhash=d&phash=a", Handler.Requests[0].Query);
    }

    // ---- responses ----

    [Fact]
    public async Task NoHashesFound_IsNoMatchNotAnError()
    {
        _status = HttpStatusCode.NotFound;
        _body = "{\"msg\":\"No hashes found\"}";
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.NoMatch, r.Status);
    }

    [Fact]
    public async Task ServerError_IsFailedWithServerText()
    {
        _status = HttpStatusCode.InternalServerError;
        _body = "{\"msg\":\"database down\"}";
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("database down", r.Message);
        Assert.StartsWith("QuickTagFailed: ", r.Message);
    }

    [Fact]
    public async Task ServerError_PlainTextBodyIsUsed()
    {
        _status = HttpStatusCode.BadGateway;
        _body = "Bad gateway";
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("Bad gateway", r.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"other\":1}")]
    public async Task InvalidSuccessBody_IsFailed(string body)
    {
        _body = body;
        Assert.Equal(QuickTagStatus.Failed, (await RunAsync()).Status);
    }

    [Fact]
    public async Task EmptyResults_AreNoMatch()
    {
        Assert.Equal(QuickTagStatus.NoMatch, (await RunAsync()).Status);
    }

    [Fact]
    public async Task Qt9_HangingServer_TimesOutAsFailed()
    {
        _settings.TimeoutSeconds = 1;
        _custom = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        };
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("did not answer", r.Message);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(ct: cts.Token));
    }

    [Fact]
    public async Task NetworkException_IsFailed()
    {
        _custom = (_, _) => throw new HttpRequestException("connection refused");
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("connection refused", r.Message);
    }

    [Fact]
    public void ParseResults_ReadsFullUInt64AndEquivalents()
    {
        var hits = QuickTagService.ParseResults("{\"results\":[{\"Hash\":{\"Hash\":18446744073709551615,\"Kind\":\"phash\"},\"ID\":{\"Domain\":\"metron.cloud\",\"ID\":\"77\"},\"Distance\":2,\"EquivalentIDs\":[{\"Domain\":\"comicvine.gamespot.com\",\"ID\":\"5\"}]}]}");
        var hit = Assert.Single(hits);
        Assert.Equal(ulong.MaxValue, hit.Hash);
        Assert.Equal(new HashId(Cv, "5"), Assert.Single(hit.EquivalentIds));
    }

    // ---- preconditions ----

    [Fact]
    public async Task NotAnArchive_IsFailed()
    {
        _archive.SeemsToBeAComicArchive().Returns(false);
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("is not an archive", r.Message);
        Assert.Empty(Handler.Requests);
    }

    [Fact]
    public async Task UnreadableOrUndecodableCover_IsFailed()
    {
        _archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new PageReadResult(0, "1.jpg", null, null, "corrupt"));
        Assert.Equal(QuickTagStatus.Failed, (await RunAsync()).Status);
        _archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new PageReadResult(0, "1.jpg", [], "image/jpeg", null));
        Assert.Equal(QuickTagStatus.Failed, (await RunAsync()).Status);
    }

    [Fact]
    public async Task UnknownSource_IsFailed()
    {
        var r = await Create().IdentifyAsync(_archive, new GenericMetadata(), _settings, "nope", false, default);
        Assert.Equal(QuickTagStatus.Failed, r.Status);
    }

    [Fact]
    public async Task SearchTermsAreNotMutated()
    {
        _body = Json(Three("1", 0));
        Fetch(Md("1"));
        var terms = new GenericMetadata { Series = "Batman", Issue = "1" };
        await RunAsync(terms);
        Assert.Equal("Batman", terms.Series);
        Assert.Equal("1", terms.Issue);
    }

    // ---- matching ----

    [Fact]
    public async Task ConfidentNameMatch_IsMatched()
    {
        _body = Json(Three("1", 0));
        Fetch(Md("1"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Equal("1", r.MatchedIssueId);
        Assert.Contains("confident", r.Message);
        Assert.Contains("'Batman'", r.Message);
    }

    [Fact]
    public async Task ProbableSingleMatch_IsMatched()
    {
        _body = Json(Three("1", 2));
        Fetch(Md("1", "Detective Comics", "1"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Contains("probable", r.Message);
    }

    [Fact]
    public async Task Qt6_SingleAggressiveResultThatMatchesByNameIsReturned()
    {
        // id 1 is exact (the aggressive list is replaced by [1]); id 2 is also in the display list and also matches by name,
        // so the display list alone has two confident matches. The original dropped the match found for the single result.
        _settings.AggressiveFiltering = true;
        _body = Json([.. Three("1", 0), ("2", "phash", 2)]);
        Fetch(Md("1"), Md("2"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Equal("1", r.MatchedIssueId);
    }

    [Fact]
    public async Task Qt8_IncompleteCandidateIsSkipped()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 1)]);
        Fetch(Md("1"), Md("2", "Batman", null));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Equal("1", r.MatchedIssueId);
    }

    [Fact]
    public async Task Qt14_UnrequestedIdFromSourceDoesNotAbort()
    {
        _body = Json(Three("1", 0));
        _source.FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Md("0001"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.NoMatch, r.Status);
    }

    [Fact]
    public async Task NoMatchingNames_NonInteractive_IsNoMatch()
    {
        _body = Json(Three("1", 0));
        Fetch(Md("1", "Superman", "9"));
        Assert.Equal(QuickTagStatus.NoMatch, (await RunAsync()).Status);
    }

    [Fact]
    public async Task NoMatchingNames_Interactive_OffersRankedCandidates()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 3)]);
        Fetch(Md("1", "Superman", "9"), Md("2", "Flash", "3"));
        var r = await RunAsync(select: true);
        Assert.Equal(QuickTagStatus.NeedsSelection, r.Status);
        Assert.Equal(["1", "2"], r.Candidates.Select(c => c.Id));
        Assert.All(r.Candidates, c => Assert.Equal(Cv, c.Domain));
        Assert.True(r.Candidates[0].Exact);
        Assert.Equal(100, r.Candidates[0].Score);
        Assert.Equal("Superman", r.Candidates[0].Metadata?.Series);
        Assert.Equal(3, r.Candidates[0].Distances.Count);
    }

    [Fact]
    public async Task Interactive_MarksCandidatesThatSurvivedAggressiveFiltering()
    {
        _settings.AggressiveFiltering = true;
        _body = Json([.. Three("1", 0), .. Three("2", 3)]);
        Fetch(Md("1", "X", "9"), Md("2", "Y", "8"));
        var r = await RunAsync(select: true);
        Assert.Equal(QuickTagStatus.NeedsSelection, r.Status);
        Assert.True(r.Candidates.Single(c => c.Id == "1").SurvivedAggressiveFilter);
    }

    [Fact]
    public async Task NoSeriesNoIssue_AggressiveSingleCloseResult_IsAssumedCorrect()
    {
        _settings.AggressiveFiltering = true;
        _body = Json(Three("1", 1));
        var r = await RunAsync(new GenericMetadata());
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Equal("1", r.MatchedIssueId);
    }

    [Fact]
    public async Task NoSeriesNoIssue_NotAggressive_IsNoMatch()
    {
        _body = Json(Three("1", 1));
        Assert.Equal(QuickTagStatus.NoMatch, (await RunAsync(new GenericMetadata())).Status);
    }

    [Fact]
    public async Task ForeignDomainWithoutEquivalent_IsNoMatch()
    {
        _body = "{\"results\":[{\"Hash\":{\"Hash\":1,\"Kind\":\"phash\"},\"ID\":{\"Domain\":\"metron.cloud\",\"ID\":\"77\"},\"Distance\":0,\"EquivalentIDs\":[]}]}";
        Fetch();
        Assert.Equal(QuickTagStatus.NoMatch, (await RunAsync()).Status);
        await _source.DidNotReceive().FetchIssueAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EquivalentIdInSourceDomain_IsUsed()
    {
        _body = "{\"results\":[{\"Hash\":{\"Hash\":1,\"Kind\":\"phash\"},\"ID\":{\"Domain\":\"metron.cloud\",\"ID\":\"77\"},\"Distance\":0,\"EquivalentIDs\":[{\"Domain\":\"comicvine.gamespot.com\",\"ID\":\"140529\"}]}]}";
        Fetch(Md("140529"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Matched, r.Status);
        Assert.Equal("140529", r.MatchedIssueId);
    }

    [Fact]
    public async Task SeveralIds_UseTheBulkFetch()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 1)]);
        Fetch(Md("1"), Md("2", "X", "7"));
        await RunAsync();
        await _source.Received(1).FetchIssuesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SourceException_IsFailed()
    {
        _body = Json(Three("1", 0));
        _source.FetchIssueAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns<Task<GenericMetadata?>>(_ => throw new InvalidOperationException("rate limited"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.Failed, r.Status);
        Assert.Contains("rate limited", r.Message);
    }

    // ---- bad ids (QT-5, QT-12) ----

    [Fact]
    public async Task Qt5_IdsTheSourceDoesNotReturnArePersistedAndSkippedNextTime()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 1)]);
        Fetch(Md("1", "X", "9")); // id 2 is not returned
        await RunAsync(select: true);
        var stored = new QuickTagBadIds(() => new AppPaths(_dir, _dir).CacheDatabase).Load();
        Assert.Contains(new HashId(Cv, "2"), stored);

        _source.ClearReceivedCalls();
        Fetch(Md("1", "X", "9"));
        await RunAsync(select: true);
        await _source.Received().FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
        await _source.DidNotReceive().FetchIssueAsync("2", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
        await _source.DidNotReceive().FetchIssuesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Qt5_StaticKnownBadIdsAreFiltered()
    {
        _body = Json(Three("737049", 0));
        Fetch(Md("737049"));
        var r = await RunAsync();
        Assert.Equal(QuickTagStatus.NoMatch, r.Status);
        await _source.DidNotReceive().FetchIssueAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Qt5_EmptyBulkAnswerIsNotBlacklisted()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 1)]);
        Fetch(); // nothing returned at all: looks transient
        await RunAsync();
        Assert.DoesNotContain(new HashId(Cv, "1"), new QuickTagBadIds(() => new AppPaths(_dir, _dir).CacheDatabase).Load());
    }

    [Fact]
    public void BadIds_ExpireAfterTtlAndCanBeCleared()
    {
        var now = DateTimeOffset.UtcNow;
        var path = Path.Combine(_dir, "bad.db");
        var store = new QuickTagBadIds(() => path, TimeSpan.FromDays(1), () => now);
        store.Add([new HashId("d", "1")]);
        Assert.Contains(new HashId("d", "1"), store.Load());
        now = now.AddDays(2);
        Assert.DoesNotContain(new HashId("d", "1"), new QuickTagBadIds(() => path, TimeSpan.FromDays(1), () => now).Load());
        store.Add([new HashId("d", "2")]);
        store.Clear();
        Assert.DoesNotContain(new HashId("d", "2"), store.Load());
        Assert.Contains(new HashId(Cv, "737049"), store.Load());
    }

    [Fact]
    public void BadIds_BrokenDatabaseFileNeverThrows()
    {
        var path = Path.Combine(_dir, "broken.db");
        File.WriteAllText(path, "this is not a sqlite database at all, just text");
        var store = new QuickTagBadIds(() => path);
        store.Add([new HashId("d", "1")]);
        Assert.Contains(new HashId(Cv, "390219"), store.Load());
    }

    [Fact]
    public void BadIds_AddingTwiceKeepsOneRow()
    {
        var store = new QuickTagBadIds(() => Path.Combine(_dir, "twice.db"));
        store.Add([new HashId("d", "1"), new HashId("d", "1")]);
        store.Add([new HashId("d", "1")]);
        Assert.Single(store.Load(), id => id.Domain == "d");
    }

    [Fact]
    public async Task ServiceClearBadIds_RemovesStoredEntries()
    {
        _body = Json([.. Three("1", 0), .. Three("2", 1)]);
        Fetch(Md("1", "X", "9"));
        var service = Create();
        await service.IdentifyAsync(_archive, new GenericMetadata { Series = "Batman", Issue = "1" }, _settings, "comicvine", true, default);
        var store = new QuickTagBadIds(() => new AppPaths(_dir, _dir).CacheDatabase);
        Assert.Contains(new HashId(Cv, "2"), store.Load());
        service.ClearBadIds();
        Assert.DoesNotContain(new HashId(Cv, "2"), store.Load());
    }

    // ---- aggregate behaviour of the fixed bugs ----

    [Fact]
    public void Qt1_TwoHashExactScoresAboveOriginalCeiling()
    {
        var h = QuickTagVectorTests.Make("1", (HashKind.PHash, 0), (HashKind.DHash, 0));
        Assert.Equal(94, h.Score); // original 73
    }

    [Fact]
    public void Qt13_FirstEquivalentIdWins()
    {
        var hit = new HashHit(1, HashKind.PHash, new HashId("metron.cloud", "1"), 0, [new HashId(Cv, "10"), new HashId(Cv, "20")]);
        var h = new Hashes([hit], Cv);
        Assert.Equal(new HashId(Cv, "10"), h.Id);
    }

    [Fact]
    public void Qt3_Qt4_FilterDropsGroupsThatAreSubstantiallyWorse()
    {
        var best = QuickTagVectorTests.Uniform("1", 3, 0);
        var worse = QuickTagVectorTests.Uniform("2", 3, 9);
        Assert.Equal(["1"], QuickTagMath.FilterHashResults([best, worse]).Select(h => h.Id.Id));
        var (aggressive, normal) = QuickTagMath.FilterHashes([best, worse], true);
        Assert.Equal(["1"], aggressive.Select(h => h.Id.Id));
        Assert.Equal(["1"], normal.Select(h => h.Id.Id));
    }

    [Fact]
    public void FilterHashes_EmptyInput()
    {
        var (a, n) = QuickTagMath.FilterHashes([], true);
        Assert.Empty(a);
        Assert.Empty(n);
    }

    [Fact]
    public void Hashes_RequiresAtLeastOneHit() => Assert.Throws<ArgumentException>(() => new Hashes([], "d"));

    [Theory]
    [InlineData("Batman", "'Batman'")]
    [InlineData("Ra's", "\"Ra's\"")]
    [InlineData("a\\b", "'a\\\\b'")]
    [InlineData("it's \"x\"", "'it\\'s \"x\"'")]
    public void PyRepr_MatchesPython(string value, string expected) => Assert.Equal(expected, QuickTagMath.PyRepr(value));

    [Fact]
    public void HashId_OrdersByDomainThenIdOrdinal()
    {
        Assert.True(new HashId("a", "2").CompareTo(new HashId("b", "1")) < 0);
        Assert.True(new HashId("a", "10").CompareTo(new HashId("a", "9")) < 0);
        Assert.Equal(0, new HashId("a", "1").CompareTo(new HashId("a", "1")));
    }

    [Fact]
    public void DistanceText_ListsKindsInHashOrder()
    {
        Assert.Equal("phash=0, dhash=1", QuickTagVectorTests.Make("1", (HashKind.DHash, 1), (HashKind.PHash, 0)).DistanceText);
    }
}
