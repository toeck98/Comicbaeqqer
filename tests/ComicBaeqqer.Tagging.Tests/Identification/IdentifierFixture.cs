#pragma warning disable xUnit1051 // matchers and fakes do not need the test cancellation token
#pragma warning disable CS0618 // SKCanvas.DrawBitmap overload is fine in tests
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SkiaSharp;

namespace ComicBaeqqer.Tagging.Tests.Identification;

/// <summary>In-memory remote image cache.</summary>
internal sealed class FakeImages : IImageCache
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public HashSet<string> Throwing { get; } = new(StringComparer.Ordinal);

    public Task<ImageFetchResult> GetAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(url);
        if (Throwing.Contains(url))
        {
            throw new InvalidOperationException("boom " + url);
        }

        return Task.FromResult(Files.TryGetValue(url, out var data)
            ? new ImageFetchResult(url, data, "image/png", null, null, false)
            : new ImageFetchResult(url, null, null, ImageFetchFailure.NotFound, "404", false));
    }

    public bool IsAllowed(string url) => true;

    public Task<int> EvictAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    public Task ClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Builds identifier, fake source, archive and images for behaviour tests.</summary>
internal sealed class IdentifierFixture
{
    public IdentifierFixture()
    {
        Source = Substitute.For<IMetadataSource>();
        Source.Id.Returns("comicvine");
        Source.Name.Returns("Comic Vine");
        Source.FindSeriesId(Arg.Any<GenericMetadata>()).Returns((string?)null);
        Identifier = new IssueIdentifier(new MetadataSourceRegistry([Source]), Images, new ImageHasher(), NullLogger<IssueIdentifier>.Instance);
    }

    public IMetadataSource Source { get; }

    public FakeImages Images { get; } = new();

    public IssueIdentifier Identifier { get; }

    public static byte[] Png(int seed, int width = 64, int height = 96)
    {
        var rnd = new Random(seed);
        using var bmp = new SKBitmap(width, height);
        var cells = new bool[8, 12];
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 12; y++)
            {
                cells[x, y] = rnd.Next(2) == 1;
            }
        }

        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                bmp.SetPixel(x, y, cells[x * 8 / width, y * 12 / height] ? SKColors.White : SKColors.Black);
            }
        }

        using var image = SKImage.FromBitmap(bmp);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>Archive whose pages are the given images (page index = list index).</summary>
    public static IComicArchive Archive(params byte[][] pages)
    {
        var archive = Substitute.For<IComicArchive>();
        archive.Path.Returns("C:/comics/test.cbz");
        archive.SeemsToBeAComicArchive().Returns(true);
        archive.PageCount.Returns(pages.Length);
        archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var i = call.Arg<int>();
            return Task.FromResult(i >= 0 && i < pages.Length
                ? new PageReadResult(i, "p" + i, pages[i], "image/png", null)
                : new PageReadResult(i, "", null, null, "no such page"));
        });
        return archive;
    }

    public static ComicSeries Series(string id, string name, int? year = 2011, int? count = null) =>
        new() { Id = id, Name = name, StartYear = year, Publisher = "DC", CountOfIssues = count };

    public GenericMetadata Issue(string seriesId, string number, string issueId, string? coverUrl, int? year = 2011)
    {
        var md = new GenericMetadata { SeriesId = seriesId, Series = "S", Issue = number, IssueId = issueId, Title = "T" + issueId, Year = year };
        if (coverUrl is not null)
        {
            md.CoverImage = new ImageHash(0, "", coverUrl);
        }

        return md;
    }

    public static GenericMetadata Local(string series = "Batman", string issue = "1", int? year = 2011) => new() { Series = series, Issue = issue, Year = year };

    public void ReturnsSeries(params ComicSeries[] series) =>
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ComicSeries>>(series));

    public void ReturnsCandidates(params GenericMetadata[] issues) =>
        Source.FetchIssuesBySeriesAndNumberAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<GenericMetadata>>(issues));

    public Task<IdentificationResult> RunAsync(IComicArchive archive, GenericMetadata local, IdentificationHints? hints = null, IdentifierOptions? options = null, CancellationToken ct = default) =>
        Identifier.IdentifyAsync(archive, local, hints ?? new IdentificationHints(), options ?? new IdentifierOptions(), null, null, ct);
}
