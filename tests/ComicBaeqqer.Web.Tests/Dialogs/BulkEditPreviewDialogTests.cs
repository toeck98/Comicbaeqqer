using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Bulk edit preview (plan 04 "Vorschau": alt -> neu, live {n}, exclusion, validation, blocked files).</summary>
public sealed class BulkEditPreviewDialogTests : DialogTestBase
{
    private readonly IBulkEditService _bulk = Substitute.For<IBulkEditService>();
    private readonly Dictionary<string, GenericMetadata> _files = [];
    private readonly Dictionary<string, string> _blocked = [];

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_bulk);
        _bulk.PreviewAsync(Arg.Any<IReadOnlyList<BulkEditTarget>>(), Arg.Any<BulkEditSpec>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var targets = call.ArgAt<IReadOnlyList<BulkEditTarget>>(0);
                var spec = call.ArgAt<BulkEditSpec>(1);
                var inputs = targets.Select((t, i) => new BulkEditFile(t.Path, null, _files[t.Path].Clone(), null, i, t.ProjectOrder)).ToList();
                return Task.FromResult(new BulkEditPreview(BulkEditEvaluator.Evaluate(inputs, spec), BulkEditEvaluator.Validate(spec), new Dictionary<string, string>(_blocked), inputs));
            });
    }

    private static string P(string name) => Path.Combine(Path.GetTempPath(), "bulk", name);

    private BulkEditPreviewRequest Request(BulkEditSpec spec, params string[] names)
    {
        foreach (var name in names)
        {
            _files.TryAdd(P(name), new GenericMetadata { Series = "S", Issue = name, Year = 2020 });
        }

        return new BulkEditPreviewRequest([.. names.Select(n => new BulkEditTarget(P(n)))], spec, TaggingContext.FromSettings(Settings));
    }

    private static BulkEditSpec Title(string value, CounterOptions? counter = null) => new()
    {
        Counter = counter ?? new CounterOptions(),
        Edits = [new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = value }],
    };

    private Task<BulkEditPreviewResult?> Open(BulkEditPreviewRequest request)
    {
        var task = new DialogLauncher(Services.GetRequiredService<MudBlazor.IDialogService>()).ShowBulkEditPreviewAsync(request);
        WaitFor("bulkprev-row");
        return task;
    }

    private string Column(string testId) => string.Join("|", All("bulkprev-row").Select(r => r.QuerySelector($"[data-testid='{testId}']")!.TextContent.Trim()));

    private string NewValues() => string.Join("|", All("bulkprev-row").Select(r => r.QuerySelector(".cb-bulk-new")?.TextContent.Trim()));

    [Fact]
    public async Task ShowsOneRowPerFileWithOldAndNewValue()
    {
        var task = Open(Request(Title("Band {n}"), "a.cbz", "b.cbz", "c.cbz"));

        Assert.Equal("1|2|3", Column("bulkprev-pos"));
        Assert.Equal("Band 1|Band 2|Band 3", NewValues());
        Assert.Contains("(leer)", All("bulkprev-row")[0].QuerySelector(".cb-bulk-old")!.TextContent);
        Assert.Contains("a.cbz", All("bulkprev-row")[0].TextContent);
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task ApplyReturnsTheSpecAndAllFiles()
    {
        var request = Request(Title("T"), "a.cbz", "b.cbz");
        var task = Open(request);

        WaitUntil(() => Assert.False(El("bulkprev-apply").HasAttribute("disabled")));
        El("bulkprev-apply").Click();

        var result = await task;
        Assert.NotNull(result);
        Assert.Equal([P("a.cbz"), P("b.cbz")], result.Files.Select(f => f.Path));
        Assert.Empty(result.ExcludedPaths);
        Assert.Equal("T", result.Spec.Edits[0].Value);
    }

    [Fact]
    public async Task ExcludedFilesAreReturnedAndCounted()
    {
        var task = Open(Request(Title("T"), "a.cbz", "b.cbz", "c.cbz"));
        Assert.Contains("Anwenden (3)", El("bulkprev-apply").TextContent);

        All("bulkprev-include")[1].Change(false);

        WaitUntil(() => Assert.Contains("Anwenden (2)", El("bulkprev-apply").TextContent));
        El("bulkprev-apply").Click();
        var result = await task;
        Assert.Equal([P("b.cbz")], result!.ExcludedPaths);
    }

    [Fact]
    public async Task ChangingTheOrderRecalculatesNLive()
    {
        _files[P("10.cbz")] = new GenericMetadata { Series = "S", Issue = "10" };
        _files[P("2.cbz")] = new GenericMetadata { Series = "S", Issue = "2" };
        var task = Open(Request(Title("{n}"), "10.cbz", "2.cbz"));
        Assert.Equal("1|2", NewValues());
        var callsBefore = _bulk.ReceivedCalls().Count();

        All("bulkprev-up")[1].Click();

        WaitUntil(() => Assert.Equal("2.cbz", Path.GetFileName(All("bulkprev-row")[0].GetAttribute("data-path"))));
        Assert.Equal("1|2", NewValues());
        Assert.Equal(callsBefore, _bulk.ReceivedCalls().Count()); // recalculated over the inputs, no re-read
        El("bulkprev-apply").Click();
        var result = await task;
        Assert.Equal([P("2.cbz"), P("10.cbz")], result!.Files.Select(f => f.Path));
        Assert.Equal(CounterOrder.ListOrder, result.Spec.Counter.Order);
    }

    [Fact]
    public async Task StartAndStepRecalculateTheNumbers()
    {
        var task = Open(Request(Title("{n:03}"), "a.cbz", "b.cbz", "c.cbz"));
        Assert.Equal("001|002|003", NewValues());

        El("bulkprev-start").Change("25");
        WaitUntil(() => Assert.Equal("025|026|027", NewValues()));
        El("bulkprev-step").Change("5");

        WaitUntil(() => Assert.Equal("025|030|035", NewValues()));
        El("bulkprev-apply").Click();
        var result = await task;
        Assert.Equal((25, 5), (result!.Spec.Counter.Start, result.Spec.Counter.Step));
    }

    [Fact]
    public async Task InvalidRowsAreRedAndNotIncluded()
    {
        var spec = new BulkEditSpec { Edits = [new FieldEdit { Field = MetadataField.Year, Mode = FieldEditMode.Set, Value = "{fn.issue}" }] };
        var task = Open(Request(spec, "a.cbz", "b.cbz"));

        var row = All("bulkprev-row")[0];
        Assert.Equal("invalid", row.GetAttribute("data-state"));
        Assert.Contains("error", row.GetAttribute("style"));
        Assert.True(row.QuerySelector("[data-testid='bulkprev-include'] input")!.HasAttribute("disabled"));
        Assert.NotEmpty(row.QuerySelectorAll("[data-testid='bulkprev-row-error']"));
        Assert.True(El("bulkprev-apply").HasAttribute("disabled"));
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task ValidFilesStayApplicableNextToInvalidOnes()
    {
        _files[P("good.cbz")] = new GenericMetadata { Series = "S", Issue = "x" };
        _files[P("bad.cbz")] = new GenericMetadata { Series = "S", Issue = "abc" };
        var spec = new BulkEditSpec { Edits = [new FieldEdit { Field = MetadataField.Year, Mode = FieldEditMode.Set, Value = "{issue}" }] };
        _files[P("good.cbz")].Issue = "1999";
        var task = Open(Request(spec, "good.cbz", "bad.cbz"));

        Assert.Equal("ok", All("bulkprev-row").Single(r => r.GetAttribute("data-path")!.EndsWith("good.cbz", StringComparison.Ordinal)).GetAttribute("data-state"));
        Assert.Equal("invalid", All("bulkprev-row").Single(r => r.GetAttribute("data-path")!.EndsWith("bad.cbz", StringComparison.Ordinal)).GetAttribute("data-state"));
        Assert.Contains("Anwenden (1)", El("bulkprev-apply").TextContent);
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task BlockedFilesAreMarkedWithTheirReasonAndNotWritable()
    {
        _blocked[P("cbr.cbr")] = "'cbr.cbr' must be converted to CBZ before tags can be written.";
        var task = Open(Request(Title("T"), "a.cbz", "cbr.cbr"));

        var row = All("bulkprev-row").Single(r => r.GetAttribute("data-path")!.EndsWith("cbr.cbr", StringComparison.Ordinal));
        Assert.Equal("blocked", row.GetAttribute("data-state"));
        Assert.Contains("must be converted", row.QuerySelector("[data-testid='bulkprev-blocked']")!.TextContent);
        Assert.Contains("Anwenden (1)", El("bulkprev-apply").TextContent);
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task UnchangedValuesAreGreyedAndNotWritten()
    {
        _files[P("same.cbz")] = new GenericMetadata { Series = "S", Title = "T" };
        var task = Open(Request(Title("T"), "same.cbz"));

        Assert.Equal("unchanged", All("bulkprev-row")[0].GetAttribute("data-state"));
        Assert.NotEmpty(All("bulkprev-row")[0].QuerySelectorAll("[data-testid='bulkprev-same-Title']"));
        Assert.True(El("bulkprev-apply").HasAttribute("disabled"));
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task ASpecErrorIsShownAndBlocksApply()
    {
        var task = Open(Request(Title("{serie}"), "a.cbz"));

        Assert.NotEmpty(All("bulkprev-spec-error"));
        Assert.True(El("bulkprev-apply").HasAttribute("disabled"));
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task TheRequestSpecIsNeverMutated()
    {
        var spec = Title("{n}");
        var task = Open(Request(spec, "a.cbz", "b.cbz"));

        El("bulkprev-start").Change("7");
        WaitUntil(() => Assert.Equal("7|8", NewValues()));
        El("bulkprev-cancel").Click();
        await task;

        Assert.Equal(1, spec.Counter.Start);
    }

    [Fact]
    public async Task PreviewFailureIsShown()
    {
        _bulk.PreviewAsync(Arg.Any<IReadOnlyList<BulkEditTarget>>(), Arg.Any<BulkEditSpec>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>())
            .Returns<Task<BulkEditPreview>>(_ => throw new IOException("kaputt"));
        var task = new DialogLauncher(Services.GetRequiredService<MudBlazor.IDialogService>()).ShowBulkEditPreviewAsync(Request(Title("T"), "a.cbz"));

        WaitFor("bulkprev-error");
        Assert.Contains("kaputt", El("bulkprev-error").TextContent);
        El("bulkprev-cancel").Click();
        Assert.Null(await task);
    }
}
