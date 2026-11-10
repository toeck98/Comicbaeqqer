#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 15 15.5 (package B1), Web side: per row "Zusatz" and "Digital", the bulk selection, the settings and the series addition field.
public sealed class LibraryFormatSuffixLogicTests
{
    [Fact]
    public void FormatChoiceTextsAreGerman()
    {
        var tpb = new FormatDetection(FormatKind.Tpb, FormatSource.FormatField, false);

        Assert.Equal("automatisch (erkannt: TPB)", LibraryFilingLogic.AutoFormatText(tpb));
        Assert.Equal("automatisch (erkannt: keiner)", LibraryFilingLogic.AutoFormatText(FormatDetection.Empty));
        Assert.Equal("keiner", LibraryFilingLogic.FormatChoiceText(FormatChoiceKind.None, tpb));
        Assert.Equal("One-Shot", LibraryFilingLogic.FormatChoiceText(FormatChoiceKind.OneShot, tpb));
        Assert.Equal([FormatChoiceKind.Auto, FormatChoiceKind.None, FormatChoiceKind.Tpb, FormatChoiceKind.OneShot, FormatChoiceKind.Annual], LibraryFilingLogic.FormatChoices);
        Assert.Equal(FormatChoiceKind.Annual, LibraryFilingLogic.ParseFormatChoice("Annual"));
        Assert.Equal(FormatChoiceKind.Auto, LibraryFilingLogic.ParseFormatChoice("nonsense"));
    }

    [Fact]
    public void WithFormatSetsKeepsAndDropsChoices()
    {
        var start = new Dictionary<string, FormatChoice>();

        var tpb = LibraryFilingLogic.WithFormat(start, ["/a", "/b"], FormatChoiceKind.Tpb, null);
        var digital = LibraryFilingLogic.WithFormat(tpb, ["/a"], null, true);
        var back = LibraryFilingLogic.WithFormat(digital, ["/b"], FormatChoiceKind.Auto, null);

        Assert.Equal(new FormatChoice(FormatChoiceKind.Tpb, null), tpb["/a"]);
        Assert.Equal(new FormatChoice(FormatChoiceKind.Tpb, true), digital["/a"]);
        Assert.Equal(new FormatChoice(FormatChoiceKind.Tpb, true), back["/a"]);
        Assert.False(back.ContainsKey("/b")); // automatic and no Digital choice = the default again
        Assert.Empty(start);
    }

    [Fact]
    public void MarkedPathsAreTheSelectedRunnableRows()
    {
        FilingRow Row(string path, bool selected, string? error = null) => new() { Source = path, Target = error is null ? "/t/" + path : null, Error = error, Selected = selected };
        var preview = new FilingPreview([Row("/a", true), Row("/b", false), Row("/c", true, "boom")], "t", null);

        Assert.Equal(["/a"], LibraryFilingLogic.MarkedPaths(preview));
    }

    [Fact]
    public void NewSeriesTextShowsTheChange()
    {
        Assert.Equal("Serie: Saga → Saga (TPB)", LibraryFilingLogic.NewSeriesText(new FilingRow { Source = "/a", Series = "Saga", NewSeries = "Saga (TPB)" }));
        Assert.Equal("", LibraryFilingLogic.NewSeriesText(new FilingRow { Source = "/a", Series = "Saga" }));
        Assert.Contains("Format-Zusatz", LibraryFilingLogic.WarningText(new FilingWarning(FilingWarnings.FormatSuffixNotWritable, "English")));
    }
}

/// <summary>The filing dialog with the format suffix controls.</summary>
public sealed class LibraryFormatSuffixDialogTests : DialogTestBase
{
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly List<FilingRequest> _requests = [];
    private FilingPreview _next = new([], "t", null);

    public LibraryFormatSuffixDialogTests()
    {
        Settings.FileRename.Template = "{series}/{series} #{issue}";
        _filing.PreviewAsync(default!, default!, default).ReturnsForAnyArgs(call =>
        {
            _requests.Add(call.Arg<FilingRequest>());
            return Task.FromResult(_next);
        });
    }

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_filing);
    }

    private static FilingRow Row(string name, FormatKind detected = FormatKind.None, bool selected = true) => new()
    {
        Source = "/down/" + name,
        Series = "Saga",
        Target = "/lib/Comics/Saga/" + name,
        Selected = selected,
        Detected = new FormatDetection(detected, detected == FormatKind.None ? FormatSource.None : FormatSource.FormatField, false),
        AppliedFormat = detected,
        NewSeries = detected == FormatKind.None ? null : "Saga (" + FormatSuffix.DisplayName(detected) + ")",
    };

    private async Task<Task<DialogResult?>> OpenAsync(params FilingRow[] rows)
    {
        _next = new FilingPreview(rows, "{series}/{series} #{issue}", null);
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<LibraryFilingDialog>("In Bibliothek verschieben", new DialogParameters { ["Request"] = new LibraryFilingRequest([.. rows.Select(r => r.Source)], "Dateien") });
        WaitFor("filing-ok");
        WaitUntil(() => Assert.False(Has("filing-loading")));
        return reference.Result;
    }

    [Fact]
    public async Task EachRowOffersAutomaticWithTheDetectionAndTheManualChoices()
    {
        await OpenAsync(Row("a.cbz", FormatKind.Tpb), Row("b.cbz"));

        var selects = All("filing-row-format");
        Assert.Equal(2, selects.Count);
        var options = selects[0].QuerySelectorAll("option").Select(o => o.TextContent).ToList();
        Assert.Equal(["automatisch (erkannt: TPB)", "keiner", "TPB", "One-Shot", "Annual"], options);
        Assert.Equal("automatisch (erkannt: keiner)", selects[1].QuerySelectorAll("option").First().TextContent);
        Assert.Contains("Saga → Saga (TPB)", All("filing-new-series").Single().TextContent);
        Assert.Equal(2, All("filing-row-digital").Count);
    }

    [Fact]
    public async Task ChoosingAFormatBuildsTheSuffixPreviewAgainWithTheChoice()
    {
        await OpenAsync(Row("a.cbz"), Row("b.cbz"));
        _requests.Clear();

        All("filing-row-format")[1].Change("Annual");

        WaitUntil(() => Assert.NotEmpty(_requests));
        var choices = _requests[^1].FormatChoices;
        Assert.NotNull(choices);
        var only = Assert.Single(choices);
        Assert.Equal("/down/b.cbz", only.Key);
        Assert.Equal(new FormatChoice(FormatChoiceKind.Annual, null), only.Value);
    }

    [Fact]
    public async Task TheDigitalBoxSetsTheDigitalChoiceOfThatRow()
    {
        await OpenAsync(Row("a.cbz"));
        _requests.Clear();

        El("filing-row-digital").Change(true);

        WaitUntil(() => Assert.NotEmpty(_requests));
        Assert.Equal(new FormatChoice(FormatChoiceKind.Auto, true), _requests[^1].FormatChoices!["/down/a.cbz"]);
    }

    [Fact]
    public async Task TheBulkSelectionAppliesToTheMarkedRowsOnly()
    {
        await OpenAsync(Row("a.cbz"), Row("b.cbz"), Row("c.cbz", selected: false));
        _requests.Clear();

        El("filing-format-bulk-choice").Change("Tpb");

        WaitUntil(() => Assert.NotEmpty(_requests));
        var choices = _requests[^1].FormatChoices!;
        Assert.Equal(["/down/a.cbz", "/down/b.cbz"], choices.Keys.Order());
        Assert.All(choices.Values, c => Assert.Equal(FormatChoiceKind.Tpb, c.Kind));
        _requests.Clear();

        El("filing-digital-bulk-choice").Change("on");

        WaitUntil(() => Assert.NotEmpty(_requests));
        Assert.All(_requests[^1].FormatChoices!.Values, c => Assert.Equal(new FormatChoice(FormatChoiceKind.Tpb, true), c));
        _requests.Clear();

        El("filing-digital-bulk-choice").Change("auto");

        WaitUntil(() => Assert.NotEmpty(_requests));
        Assert.All(_requests[^1].FormatChoices!.Values, c => Assert.Equal(new FormatChoice(FormatChoiceKind.Tpb, null), c));
    }

    [Fact]
    public async Task TheApprovedPreviewCarriesTheNewSeriesToTheRun()
    {
        var result = await OpenAsync(Row("a.cbz", FormatKind.OneShot));

        El("filing-ok").Click();

        var data = Assert.IsType<LibraryFilingResult>((await result)!.Data);
        Assert.Equal("Saga (One-Shot)", Assert.Single(data.Preview.Selected).NewSeries);
    }
}

/// <summary>Settings tab "Ablage": the format suffix settings.</summary>
public sealed class LibraryFormatSuffixSettingsTabTests : ComicBaeqqer.Web.Tests.Explorer.ExplorerComponentTestBase
{
    [Fact]
    public void ShowsTheDefaultsAndEditsTheFormatSuffixSettings()
    {
        var settings = new AppSettings();
        var cut = Render<ComicBaeqqer.Web.Components.Settings.LibraryTab>(p => p.Add(c => c.Settings, settings));

        Assert.True(cut.Find("[data-testid='library-format-suffix']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='library-detect-digital']").HasAttribute("checked"));
        Assert.Equal("(TPB)", cut.Find("[data-testid='library-suffix-tpb']").GetAttribute("value"));
        Assert.Equal("(One-Shot)", cut.Find("[data-testid='library-suffix-oneshot']").GetAttribute("value"));
        Assert.Equal("(Annual)", cut.Find("[data-testid='library-suffix-annual']").GetAttribute("value"));
        Assert.Equal("(Digital)", cut.Find("[data-testid='library-suffix-digital']").GetAttribute("value"));

        cut.Find("[data-testid='library-format-suffix']").Change(false);
        cut.Find("[data-testid='library-detect-digital']").Change(true);
        cut.Find("[data-testid='library-suffix-tpb']").Change("[Sammelband]");
        cut.Find("[data-testid='library-suffix-oneshot']").Change("(Einzelheft)");
        cut.Find("[data-testid='library-suffix-annual']").Change("(Jahresband)");
        cut.Find("[data-testid='library-suffix-digital']").Change("[Digital]");

        Assert.False(settings.Library.AppendFormatSuffix);
        Assert.True(settings.Library.DetectDigital);
        Assert.Equal("[Sammelband]", settings.Library.SuffixTpb);
        Assert.Equal("(Einzelheft)", settings.Library.SuffixOneShot);
        Assert.Equal("(Jahresband)", settings.Library.SuffixAnnual);
        Assert.Equal("[Digital]", settings.Library.SuffixDigital);
    }
}

/// <summary>Auto-tag start dialog, field "Seriennamen-Zusatz" (plan 15, item 22): the short form with brackets is an addition.</summary>
public sealed class SeriesAdditionFieldTests : DialogTestBase
{
    private Task<AutoTagStartResult?> Open()
    {
        var task = RealLauncher.ShowAutoTagStartAsync(new AutoTagStartRequest(3, "ComicRack", [new FileLocation("Comics", "X-Men")], null, null));
        WaitUntil(() => Assert.True(Has("start-ok")));
        return task;
    }

    [Theory]
    [InlineData("(Digital)", "Serienname (Digital)")]
    [InlineData("[DE]", "Serienname [DE]")]
    [InlineData(" (DE)", "Serienname (DE)")]
    public async Task ShortFormWithBracketsIsShownAndPassedOnAsAnAddition(string typed, string shown)
    {
        var task = Open();

        El("opt-series-template").Input(typed);

        Assert.Contains(shown, El("series-template-short").TextContent);
        Assert.False(Has("series-template-invalid"));
        Assert.False(El("start-ok").HasAttribute("disabled"));
        El("start-ok").Click();
        var result = await task;
        Assert.Equal(typed, result!.Options.SeriesNameTemplate);
    }

    [Fact]
    public async Task AFullTemplateIsNotShownAsAShortForm()
    {
        var task = Open();

        El("opt-series-template").Input("{series} [{publisher}]");

        Assert.False(Has("series-template-short"));
        Assert.False(Has("series-template-invalid"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task AnInvalidTemplateIsReportedAndBlocksTheStart()
    {
        var task = Open();

        El("opt-series-template").Input("{series");

        Assert.True(Has("series-template-invalid"));
        Assert.False(Has("series-template-short"));
        Assert.True(El("start-ok").HasAttribute("disabled"));
        El("opt-series-template").Input("");
        Assert.False(Has("series-template-invalid"));
        Assert.False(Has("series-template-short"));
        Assert.False(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task ATemplateWithoutSeriesIsRejected()
    {
        var task = Open();

        El("opt-series-template").Input("{publisher}");

        Assert.True(Has("series-template-invalid"));
        Assert.True(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }
}
