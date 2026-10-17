#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Diagnostics;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Spans of archive open/read/write/verify and 7-Zip calls, privacy of the file tags (plan 10 T2).</summary>
public sealed class ArchiveTelemetryTests : IDisposable
{
    private readonly List<Activity> _stopped = [];
    private readonly ActivityListener _listener;

    public ArchiveTelemetryTests()
    {
        ComicTelemetry.ResetForTests();
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == ComicTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (_stopped)
                {
                    _stopped.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose()
    {
        _listener.Dispose();
        ComicTelemetry.ResetForTests();
    }

    private List<Activity> Of(Activity probe)
    {
        lock (_stopped)
        {
            return [.. _stopped.Where(a => a.TraceId == probe.TraceId && a != probe)];
        }
    }

    private static string Tag(Activity a, string key) => a.GetTagItem(key)?.ToString() ?? "";

    [Fact]
    public async Task OpenReadAndWriteProduceSpansWithVerifyAsChildAndNoAbsolutePath()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2);
        using var probe = ComicTelemetry.Start("probe")!;

        using (var archive = h.Open(path))
        {
            Assert.Equal(2, archive.PageCount);
            var page = await archive.ReadPageAsync(0, CancellationToken.None);
            Assert.NotNull(page.Data);
            await archive.ReadTagsAsync("cr", CancellationToken.None);
            var result = await archive.WriteTagsAsync(new ComicBaeqqer.Core.Metadata.GenericMetadata { Series = "Batman" }, ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false }, CancellationToken.None);
            Assert.Equal(OperationStatus.Success, result.Status);
        }

        var spans = Of(probe);
        var open = Assert.Single(spans, s => s.DisplayName == "archive open");
        Assert.Equal("Zip", Tag(open, "archive.format"));
        Assert.Equal("a.cbz", Tag(open, "comic.file"));
        Assert.Contains(spans, s => s.DisplayName == "archive read page" && Tag(s, "page.index") == "0");
        Assert.Contains(spans, s => s.DisplayName == "archive read tags" && Tag(s, "tags.format") == "cr");
        var write = Assert.Single(spans, s => s.DisplayName == "archive write");
        var verify = Assert.Single(spans, s => s.DisplayName == "archive verify");
        Assert.Equal(write.SpanId, verify.ParentSpanId);
        Assert.Equal("True", Tag(verify, "verify.ok"));
        Assert.Equal(ActivityStatusCode.Unset, verify.Status);

        var everything = spans.SelectMany(s => s.TagObjects.Select(t => t.Value?.ToString() ?? "").Append(s.DisplayName));
        Assert.DoesNotContain(everything, t => t.Contains(h.Root.Root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FileNamesAreHashedWhenExcluded()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("Geheim 001.cbz"), 1);
        ComicTelemetry.IncludeFileNames = false;
        using var probe = ComicTelemetry.Start("probe")!;

        h.Open(path).Dispose();

        var open = Assert.Single(Of(probe), s => s.DisplayName == "archive open");
        Assert.Matches(@"^file-[0-9a-f]{12}$", Tag(open, "comic.file"));
    }

    [Fact]
    public async Task SevenZipCallIsASpanWithCommandExitCodeAndNoFileContent()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("t.7z", "7z", [("001.jpg", Encoding.UTF8.GetBytes("secret-cover-bytes")), ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray())]);
        using var probe = ComicTelemetry.Start("probe")!;

        await h.Runner.ListAsync(archive, CancellationToken.None);

        var call = Assert.Single(Of(probe), s => s.DisplayName == "sevenzip l");
        Assert.Equal("l", Tag(call, "sevenzip.command"));
        Assert.Equal("0", Tag(call, "sevenzip.exit_code"));
        Assert.Equal("t.7z", Tag(call, "comic.file"));
        Assert.DoesNotContain(call.TagObjects, t => (t.Value?.ToString() ?? "").Contains("secret-cover-bytes", StringComparison.Ordinal));
        Assert.DoesNotContain(call.TagObjects, t => (t.Value?.ToString() ?? "").Contains(h.Temp.Path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FailingSevenZipCallMarksTheSpanAsError()
    {
        using var h = new SevenZipHarness();
        var notAnArchive = Path.Combine(h.Temp.Path, "plain.7z");
        await File.WriteAllTextAsync(notAnArchive, "this is not an archive at all");
        using var probe = ComicTelemetry.Start("probe")!;

        await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ListAsync(notAnArchive, CancellationToken.None));

        var call = Assert.Single(Of(probe), s => s.DisplayName == "sevenzip l");
        Assert.Equal(ActivityStatusCode.Error, call.Status);
        Assert.NotEqual("0", Tag(call, "sevenzip.exit_code"));
    }

    [Fact]
    public void DescribePathUsesTheMapperAndHashesStably()
    {
        ComicTelemetry.PathMapper = p => p.StartsWith("/lib/", StringComparison.Ordinal) ? "Comics:" + p[5..] : null;
        Assert.Equal("Comics:Marvel/X.cbz", ComicTelemetry.DescribePath("/lib/Marvel/X.cbz"));
        Assert.Equal("Y.cbz", ComicTelemetry.DescribePath("/other/dir/Y.cbz"));
        Assert.Equal("Y.cbz", ComicTelemetry.DescribePath(@"C:\other\dir\Y.cbz"));

        ComicTelemetry.IncludeFileNames = false;
        var hashed = ComicTelemetry.DescribePath("/lib/Marvel/X.cbz");
        Assert.Matches(@"^file-[0-9a-f]{12}$", hashed);
        Assert.Equal(hashed, ComicTelemetry.DescribePath("/lib/Marvel/X.cbz"));
        Assert.NotEqual(hashed, ComicTelemetry.DescribePath("/lib/Marvel/Z.cbz"));
        Assert.Equal(ComicTelemetry.Hash("a/b"), ComicTelemetry.Hash(@"a\b"));
    }
}
