using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services.Covers;
using ComicBaeqqer.Web.Tests.Explorer;
using ComicBaeqqer.Web.Tests.History;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SkiaSharp;

namespace ComicBaeqqer.Web.Tests.Covers;

internal static class CoverTestImages
{
    public static byte[] Png(int width, int height, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color ?? SKColors.Crimson);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    public static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.DodgerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();
    }
}

/// <summary>Plan 07 7.9 (E4): cover replacement over the page operations with real archives and the real change log.</summary>
public sealed class CoverReplaceServiceTests : HistoryHostBase
{
    private CoverReplaceService Covers => CoverReplaceService.Create(Factory.Services);

    private static PreparedCover Prepared(byte[]? data = null, string name = "cover.png") =>
        new(data ?? CoverTestImages.Png(40, 60), name, 40, 60, "image/png", false);

    private string Cbz(int pages, string name = "a.cbz") => TestArchives.CreateCbz(Path.Combine(RootDirectory, name), pages);

    private async Task<byte[]> PageAsync(string path, int index)
    {
        using var archive = Archives.Open(path);
        var read = await archive.ReadPageAsync(index, Ct);
        Assert.True(read.Success, read.Error);
        return read.Data!;
    }

    private async Task TagAsync(string path, Action<GenericMetadata>? change = null)
    {
        int count;
        using (var archive = Archives.Open(path))
        {
            count = archive.PageCount;
        }

        await SaveAsync(path, m =>
        {
            m.Series = "Saga";
            m.Pages = [.. Enumerable.Range(0, count).Select(i => new PageInfo { ArchiveIndex = i, DisplayIndex = i, Type = i == 0 ? PageType.FrontCover : PageType.Story })];
            change?.Invoke(m);
        });
    }

    [Fact]
    public async Task ReplaceRemovingTheOldCoverPutsItIntoTheTrash()
    {
        var path = Cbz(4);
        await TagAsync(path);
        var old = await PageAsync(path, 0);
        var data = CoverTestImages.Png(50, 70);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared(data) }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(data, await PageAsync(path, 0));
        using (var archive = Archives.Open(path))
        {
            Assert.Equal(4, archive.PageCount);
        }

        var md = await ReadAsync(path);
        Assert.Equal(PageType.FrontCover, md.Pages[0].Type);
        Assert.Equal(50, md.Pages[0].Width);
        var entry = (await EntriesAsync(path)).Last();
        Assert.Equal(ChangeAction.ReplaceImage, entry.Action);
        var trash = Assert.Single(await Log.GetBlobsAsync(entry.Id, Ct), b => b.Kind == ChangeBlobKind.TrashImage);
        Assert.Equal(old, await Log.ReadBlobAsync(trash.Id, Ct));
    }

    [Fact]
    public async Task ReplaceKeepingTheOldCoverAsInnerCoverAddsAPageAndRetypesBoth()
    {
        var path = Cbz(3);
        await TagAsync(path);
        var old = await PageAsync(path, 0);
        var data = CoverTestImages.Png(50, 70);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared(data), OldCover = OldCoverHandling.InnerCover }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        using (var archive = Archives.Open(path))
        {
            Assert.Equal(4, archive.PageCount);
        }

        Assert.Equal(data, await PageAsync(path, 0));
        Assert.Equal(old, await PageAsync(path, 1));
        var md = await ReadAsync(path);
        Assert.Equal([PageType.FrontCover, PageType.InnerCover, PageType.Story, PageType.Story], md.Pages.OrderBy(p => p.ArchiveIndex).Select(p => p.Type));
        Assert.Equal(1, md.Pages.Count(p => p.Type == PageType.FrontCover));
        Assert.Equal([0, 1, 2, 3], md.Pages.OrderBy(p => p.DisplayIndex).Select(p => p.ArchiveIndex));
    }

    [Fact]
    public async Task AddMakesTheNewImageTheCoverAndTheOldCoverAStoryPage()
    {
        var path = Cbz(3);
        await TagAsync(path);
        var old = await PageAsync(path, 0);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Mode = CoverMode.Add, Image = Prepared() }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(old, await PageAsync(path, 1));
        var md = await ReadAsync(path);
        Assert.Equal(PageType.FrontCover, md.Pages.Single(p => p.ArchiveIndex == 0).Type);
        Assert.Equal(PageType.Story, md.Pages.Single(p => p.ArchiveIndex == 1).Type);
        var actions = (await EntriesAsync(path)).Select(e => e.Action).ToList();
        Assert.Contains(ChangeAction.AddImage, actions);
        Assert.Equal(ChangeAction.ReplaceCover, actions.Last());
    }

    [Fact]
    public async Task AddWithoutTagsAddsThePageAndCreatesNoTagFile()
    {
        var path = Cbz(3);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Mode = CoverMode.Add, Image = Prepared() }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        using var archive = Archives.Open(path);
        Assert.Equal(4, archive.PageCount);
        Assert.Empty(archive.GetPresentFormats());
    }

    [Fact]
    public async Task AnotherPageBecomesTheCoverAndTheOldCoverIsRemoved()
    {
        var path = Cbz(5);
        await TagAsync(path);
        var old = await PageAsync(path, 0);
        var page = await PageAsync(path, 3);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, SourcePage = 3 }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        using (var archive = Archives.Open(path))
        {
            Assert.Equal(4, archive.PageCount);
        }

        Assert.Equal(page, await PageAsync(path, 0));
        var md = await ReadAsync(path);
        Assert.Equal(PageType.FrontCover, md.Pages.OrderBy(p => p.DisplayIndex).First().Type);
        Assert.Equal(1, md.Pages.Count(p => p.Type == PageType.FrontCover));
        var trashed = new List<byte[]>();
        foreach (var entry in await EntriesAsync(path))
        {
            foreach (var blob in await Log.GetBlobsAsync(entry.Id, Ct))
            {
                if (blob.Kind == ChangeBlobKind.TrashImage)
                {
                    trashed.Add((await Log.ReadBlobAsync(blob.Id, Ct))!);
                }
            }
        }

        Assert.Contains(trashed, t => t.SequenceEqual(old));
    }

    [Fact]
    public async Task AnotherPageCanBecomeTheCoverWhileTheOldCoverIsKept()
    {
        var path = Cbz(4);
        await TagAsync(path);
        var old = await PageAsync(path, 0);
        var page = await PageAsync(path, 2);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Mode = CoverMode.Add, SourcePage = 2 }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(page, await PageAsync(path, 0));
        Assert.Equal(old, await PageAsync(path, 1));
        var md = await ReadAsync(path);
        Assert.Equal(PageType.FrontCover, md.Pages.Single(p => p.ArchiveIndex == 0).Type);
        Assert.Equal(PageType.Story, md.Pages.Single(p => p.ArchiveIndex == 1).Type);
        Assert.Equal(1, md.Pages.Count(p => p.Type == PageType.FrontCover));
    }

    [Fact]
    public async Task TheCoverPageItselfAndOutOfRangePagesAreRejected()
    {
        var path = Cbz(4);
        await TagAsync(path);
        var before = File.ReadAllBytes(path);

        var same = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, SourcePage = 0 }, Ct);
        var outside = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, SourcePage = 9 }, Ct);

        Assert.Equal("rejected", same.Detail);
        Assert.Equal("rejected", outside.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task UsingAPageAndRemovingTheOldCoverRespectsTheMinimumPageCount()
    {
        var path = Cbz(3);
        var before = File.ReadAllBytes(path);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, SourcePage = 1 }, Ct);

        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("rejected", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(await EntriesAsync(path));
    }

    [Fact]
    public async Task ExactlyOneSourceIsRequired()
    {
        var path = Cbz(4);

        var none = await Covers.ApplyAsync(new CoverApplyRequest { Path = path }, Ct);
        var both = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared(), SourcePage = 2 }, Ct);

        Assert.Equal("rejected", none.Detail);
        Assert.Equal("rejected", both.Detail);
    }

    [Fact]
    public async Task TheCoverIsFoundByThePageListNotByTheFirstFile()
    {
        var path = Cbz(4);
        await TagAsync(path, m =>
        {
            m.Pages[0].Type = PageType.Story;
            m.Pages[2].Type = PageType.FrontCover;
        });

        Assert.Equal(2, await Covers.FindCoverIndexAsync(path, Ct));

        var data = CoverTestImages.Png(30, 30);
        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared(data) }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(data, await PageAsync(path, 2));
    }

    [Fact]
    public async Task ACoverWithoutATagIsPageOne()
    {
        var path = Cbz(4);
        Assert.Equal(0, await Covers.FindCoverIndexAsync(path, Ct));
    }

    [Fact]
    public async Task ReplaceKeepingAsStoryUsesTheStoryType()
    {
        var path = Cbz(3);
        await TagAsync(path);

        var result = await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared(), OldCover = OldCoverHandling.Story }, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        var md = await ReadAsync(path);
        Assert.Equal(PageType.Story, md.Pages.Single(p => p.ArchiveIndex == 1).Type);
    }

    [Fact]
    public async Task ReadOnlyOrMissingFilesAreReportedWithoutThrowing()
    {
        var missing = await Covers.ApplyAsync(new CoverApplyRequest { Path = Path.Combine(RootDirectory, "missing.cbz"), Image = Prepared() }, Ct);

        Assert.NotEqual(OperationStatus.Success, missing.Status);
        Assert.Contains("missing.cbz", missing.Message);
    }

    [Fact]
    public async Task ARestorableTrashImageExistsForTheReplacedCover()
    {
        var path = Cbz(4);
        await TagAsync(path);
        var old = await PageAsync(path, 0);
        await Covers.ApplyAsync(new CoverApplyRequest { Path = path, Image = Prepared() }, Ct);
        var entry = (await EntriesAsync(path)).Last();
        var blob = Assert.Single(await Log.GetBlobsAsync(entry.Id, Ct), b => b.Kind == ChangeBlobKind.TrashImage);

        var restore = await Factory.Services.GetRequiredService<ComicBaeqqer.Web.Services.HistoryRestoreService>().RestoreTrashAsync(blob, Ct);

        Assert.Equal(OperationStatus.Success, restore.Status);
        Assert.Equal(old, await PageAsync(path, 0)); // plan 15 H1: the old cover is put back in place of the new one
        using var archive = Archives.Open(path);
        Assert.Equal(4, archive.PageCount);
        Assert.Equal("trash-page", restore.Detail);
    }
}

/// <summary>Online covers: lookup, download through the image cache, bulk plan/apply (plan 07 7.9).</summary>
public sealed class CoverOnlineTests : HistoryHostBase
{
    private readonly IImageCache _images = Substitute.For<IImageCache>();
    private readonly IMetadataSource _source = Substitute.For<IMetadataSource>();
    private readonly IMetadataSourceRegistry _registry = Substitute.For<IMetadataSourceRegistry>();

    public CoverOnlineTests()
    {
        _source.Id.Returns("comicvine");
        _registry.Find("comicvine").Returns(_source);
        _source.FindIssueId(Arg.Any<GenericMetadata>()).Returns(ci =>
        {
            var match = System.Text.RegularExpressions.Regex.Match(ci.Arg<GenericMetadata>().Notes ?? "", @"\[Issue ID ([^\]]+)\]");
            return match.Success ? match.Groups[1].Value : null;
        });
    }

    private CoverReplaceService Covers => new(
        Archives,
        Factory.Services.GetRequiredService<IPageOperationService>(),
        Log,
        _images,
        _registry,
        Factory.Services.GetRequiredService<ComicBaeqqer.Core.Tags.IMetadataFormatRegistry>(),
        Factory.Services.GetRequiredService<IArchiveConverter>(),
        Factory.Services.GetRequiredService<ISettingsStore>());

    private string Tagged(string name, string? issueId = "4000-1", int pages = 4)
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, name), pages);
        SaveAsync(path, m =>
        {
            m.Series = "Saga";
            m.Notes = issueId is null ? null : $"[Issue ID {issueId}]";
            m.Pages = [.. Enumerable.Range(0, pages).Select(i => new PageInfo { ArchiveIndex = i, DisplayIndex = i, Type = i == 0 ? PageType.FrontCover : PageType.Story })];
        }).GetAwaiter().GetResult();
        return path;
    }

    private void IssueWithCovers(string issueId, string cover, params string[] alternates)
    {
        var issue = new GenericMetadata { IssueId = issueId, CoverImage = new ImageHash(0, "url", cover) };
        issue.AlternateImages = [.. alternates.Select(a => new ImageHash(0, "url", a))];
        _source.FetchIssueAsync(issueId, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(issue);
    }

    private static ImageFetchResult Fetched(string url, byte[] data) => new(url, data, "image/png", null, null, false);

    [Fact]
    public async Task CoverUrlsListTheMainCoverFirstThenTheAlternatesWithoutDuplicates()
    {
        var path = Tagged("a.cbz");
        IssueWithCovers("4000-1", "http://x/c.jpg", "http://x/a1.jpg", "http://x/c.jpg", "http://x/a2.jpg");

        var info = await Covers.FindOnlineCoversAsync(path, null, false, Ct);

        Assert.Null(info.Problem);
        Assert.Equal("comicvine", info.SourceId);
        Assert.Equal("4000-1", info.IssueId);
        Assert.Equal(["http://x/c.jpg", "http://x/a1.jpg", "http://x/a2.jpg"], info.Urls);
    }

    [Fact]
    public async Task KnownMetadataWithCoversNeedsNoRequest()
    {
        var path = Tagged("a.cbz");
        var known = new GenericMetadata { IssueId = "4000-1", CoverImage = new ImageHash(0, "url", "http://x/known.jpg") };

        var info = await Covers.FindOnlineCoversAsync(path, known, false, Ct);

        Assert.Equal(["http://x/known.jpg"], info.Urls);
        await _source.DidNotReceiveWithAnyArgs().FetchIssueAsync(default!, default!, Xunit.TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AFileWithoutAnIssueIdHasNoOnlineCover()
    {
        var path = Tagged("a.cbz", issueId: null);

        var info = await Covers.FindOnlineCoversAsync(path, null, false, Ct);

        Assert.Empty(info.Urls);
        Assert.Contains("issue id", info.Problem);
    }

    [Fact]
    public async Task AnUnknownSourceAndSourceErrorsAreReportedAsProblems()
    {
        var path = Tagged("a.cbz");
        _registry.Find("comicvine").Returns((IMetadataSource?)null);
        var unknown = await Covers.FindOnlineCoversAsync(path, null, false, Ct);
        Assert.Contains("not available", unknown.Problem);

        _registry.Find("comicvine").Returns(_source);
        _source.FetchIssueAsync("4000-1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "down"));
        var failed = await Covers.FindOnlineCoversAsync(path, null, false, Ct);
        Assert.Contains("4000-1", failed.Problem);
        Assert.Empty(failed.Urls);

        _source.FetchIssueAsync("4000-1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns((GenericMetadata?)null);
        var none = await Covers.FindOnlineCoversAsync(path, null, false, Ct);
        Assert.Contains("not found", none.Problem);
    }

    [Fact]
    public async Task ACoverlessIssueIsAProblem()
    {
        var path = Tagged("a.cbz");
        _source.FetchIssueAsync("4000-1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new GenericMetadata { IssueId = "4000-1" });

        var info = await Covers.FindOnlineCoversAsync(path, null, false, Ct);

        Assert.Contains("no cover", info.Problem);
    }

    [Fact]
    public async Task DownloadsGoThroughTheImageCacheAndAreValidated()
    {
        var png = CoverTestImages.Png(20, 30);
        _images.GetAsync("http://x/ok.png", Arg.Any<CancellationToken>()).Returns(Fetched("http://x/ok.png", png));
        _images.GetAsync("http://x/bad.png", Arg.Any<CancellationToken>()).Returns(new ImageFetchResult("http://x/bad.png", null, null, ImageFetchFailure.NotFound, "HTTP 404", false));
        _images.GetAsync("http://x/junk.png", Arg.Any<CancellationToken>()).Returns(Fetched("http://x/junk.png", [1, 2, 3, 4]));

        var ok = await Covers.FetchCoverAsync("http://x/ok.png", new CoverImageOptions(), Ct);
        var bad = await Covers.FetchCoverAsync("http://x/bad.png", new CoverImageOptions(), Ct);
        var junk = await Covers.FetchCoverAsync("http://x/junk.png", new CoverImageOptions(), Ct);

        Assert.True(ok.Success);
        Assert.Equal(png, ok.Cover!.Data);
        Assert.Contains("404", bad.Error);
        Assert.False(junk.Success);
    }

    [Fact]
    public async Task ThePlanListsEveryFileWithItsCoverOrProblem()
    {
        var a = Tagged("a.cbz", "4000-1");
        var b = Tagged("b.cbz", null);
        IssueWithCovers("4000-1", "http://x/c.png");

        var plan = await Covers.PlanOnlineAsync([a, b], null, Ct);

        Assert.Equal(2, plan.Count);
        Assert.True(plan[0].CanApply);
        Assert.False(plan[1].CanApply);
    }

    [Fact]
    public async Task BulkReplaceUsesTheOnlineCoverKeepsOrRemovesTheOldOneAndReportsPerFile()
    {
        var a = Tagged("a.cbz", "4000-1");
        var b = Tagged("b.cbz", null);
        var c = Tagged("c.cbz", "4000-2");
        IssueWithCovers("4000-1", "http://x/a.png");
        IssueWithCovers("4000-2", "http://x/missing.png");
        var png = CoverTestImages.Png(33, 44);
        _images.GetAsync("http://x/a.png", Arg.Any<CancellationToken>()).Returns(Fetched("http://x/a.png", png));
        _images.GetAsync("http://x/missing.png", Arg.Any<CancellationToken>()).Returns(new ImageFetchResult("http://x/missing.png", null, null, ImageFetchFailure.Network, "boom", false));
        var service = Covers;
        var plan = await service.PlanOnlineAsync([a, b, c], null, Ct);
        var reports = new List<BatchProgress>();

        var result = await service.ApplyOnlineAsync(plan, new CoverBatchOptions { OldCover = OldCoverHandling.InnerCover }, new Progress<BatchProgress>(reports.Add), Ct);

        Assert.Equal(BatchKind.ReplaceCovers, result.Kind);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
        Assert.Equal([OperationStatus.Success, OperationStatus.Skipped, OperationStatus.FetchFailed], result.Files.Select(f => f.Status));
        using (var archive = Archives.Open(a))
        {
            Assert.Equal(5, archive.PageCount);
        }

        Assert.Equal(PageType.InnerCover, (await ReadAsync(a)).Pages.Single(p => p.ArchiveIndex == 1).Type);
        Assert.Equal(png, (await Task.Run(async () => { using var ar = Archives.Open(a); return (await ar.ReadPageAsync(0, Ct)).Data; }, Ct)));
        using (var untouched = Archives.Open(c))
        {
            Assert.Equal(4, untouched.PageCount);
        }
    }

    [Fact]
    public async Task BulkReplaceStopsOnCancellationAndMarksTheRest()
    {
        var a = Tagged("a.cbz", "4000-1");
        var b = Tagged("b.cbz", "4000-1");
        IssueWithCovers("4000-1", "http://x/a.png");
        using var cts = new CancellationTokenSource();
        _images.GetAsync("http://x/a.png", Arg.Any<CancellationToken>()).Returns<Task<ImageFetchResult>>(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var plan = await Covers.PlanOnlineAsync([a, b], null, Ct);

        var result = await Covers.ApplyOnlineAsync(plan, new CoverBatchOptions(), null, cts.Token);

        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
        Assert.All(result.Files, f => Assert.Equal(OperationStatus.Cancelled, f.Status));
    }

    [Fact]
    public async Task AfterTaggingOnlyTaggedFilesGetACoverAndProblemsAreCountedNotFatal()
    {
        var a = Tagged("a.cbz", "4000-1");
        var b = Tagged("b.cbz", "4000-2");
        IssueWithCovers("4000-1", "http://x/a.png");
        _source.FetchIssueAsync("4000-2", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns((GenericMetadata?)null);
        _images.GetAsync("http://x/a.png", Arg.Any<CancellationToken>()).Returns(Fetched("http://x/a.png", CoverTestImages.Png(20, 20)));
        var tagged = new BatchResult
        {
            Kind = BatchKind.AutoTag,
            Files = [FileResult.Ok(a), FileResult.Ok(b), FileResult.Fail(a + "x", OperationStatus.NoMatch, "none")],
            Outcome = BatchOutcome.CompletedWithErrors,
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
        };

        var (result, problems) = await Covers.ApplyAfterTaggingAsync(tagged, new CoverBatchOptions(), Ct);

        Assert.Equal(1, problems);
        Assert.Equal(BatchKind.AutoTag, result.Kind);
        Assert.Equal(3, result.Files.Count);
        Assert.Contains(result.Files[0].Warnings, w => w.Contains("Cover", StringComparison.Ordinal));
        Assert.Contains(result.Files[1].Warnings, w => w.StartsWith("Cover not changed", StringComparison.Ordinal));
        Assert.Empty(result.Files[2].Warnings);
        using var archive = Archives.Open(a);
        Assert.Equal(4, archive.PageCount);
    }
}
