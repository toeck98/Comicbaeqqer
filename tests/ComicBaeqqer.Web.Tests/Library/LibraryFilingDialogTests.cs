#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// The preview dialog "In Bibliothek verschieben" (plan 09 section 9.1): groups, readiness, conflicts, template, categories.
public sealed class LibraryFilingDialogTests : DialogTestBase
{
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly List<FilingRequest> _requests = [];
    private FilingPreview _next = new([], "t", null);

    public LibraryFilingDialogTests()
    {
        Settings.FileRename.Template = "{series}/{series} #{issue}";
        Settings.Library.RequiredFields = ["series", "issue"];
        Settings.Library.RemoveEmptyFolders = true;
        Settings.Library.TakeCompanionFiles = false;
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

    private static FilingRow Row(string name, string series = "Saga", bool ready = true, FilingConflict conflict = FilingConflict.None, string? error = null, IReadOnlyList<FilingWarning>? warnings = null) => new()
    {
        Source = "/down/" + name,
        Series = series,
        Target = error is null ? "/lib/Comics/" + series + "/" + name : null,
        Ready = ready,
        MissingFields = ready ? [] : ["issue"],
        Conflict = conflict,
        Error = error,
        Warnings = warnings ?? [],
        Selected = ready && error is null,
    };

    private async Task<(IDialogReference Reference, Task<DialogResult?> Result)> OpenAsync(params FilingRow[] rows)
    {
        _next = new FilingPreview(rows, "{series}/{series} #{issue}", null);
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<LibraryFilingDialog>("In Bibliothek verschieben", new DialogParameters { ["Request"] = new LibraryFilingRequest([.. rows.Select(r => r.Source)], "3 Dateien") });
        WaitFor("filing-ok");
        WaitUntil(() => Assert.False(Has("filing-loading")));
        return (reference, reference.Result);
    }

    private static LibraryFilingResult Data(DialogResult? result) => Assert.IsType<LibraryFilingResult>(result!.Data);

    [Fact]
    public async Task ShowsTheRowsGroupedBySeriesWithSourceAndTarget()
    {
        await OpenAsync(Row("a.cbz", "Saga"), Row("b.cbz", "Saga"), Row("c.cbz", "Batman"));

        Assert.Equal(["Batman", "Saga"], All("filing-group-title").Select(e => e.TextContent));
        Assert.Equal(3, All("filing-row").Count);
        Assert.Contains("/down/a.cbz", All("filing-source")[1].TextContent.Replace('\\', '/'));
        Assert.Contains("a.cbz", All("filing-target").First(e => e.TextContent.Contains("Saga", StringComparison.Ordinal)).TextContent);
        Assert.Contains("3 Dateien werden in die Bibliothek verschoben", El("filing-summary").TextContent);
        Assert.Contains("3 Dateien in die Bibliothek verschieben", El("filing-header").TextContent);
    }

    [Fact]
    public async Task TheStatusColumnKeepsAMinimumWidthSoNarrowDialogsDoNotSqueezeIt()
    {
        await OpenAsync(Row("a.cbz", "Saga"));

        Assert.Contains("min-width", All("filing-status")[0].GetAttribute("style") ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotReadyRowsAreDeselectedAndNameTheMissingFields()
    {
        await OpenAsync(Row("a.cbz"), Row("b.cbz", ready: false));

        var rows = All("filing-row");
        Assert.False(rows[1].QuerySelector("[data-testid='filing-include']")!.HasAttribute("checked"));
        Assert.True(rows[0].QuerySelector("[data-testid='filing-include']")!.HasAttribute("checked"));
        Assert.Contains("Nicht bereit: Nummer", rows[1].QuerySelector("[data-testid='filing-not-ready']")!.TextContent);
        Assert.Contains("1 nicht bereit", El("filing-summary").TextContent);
    }

    [Fact]
    public async Task TheUserCanSelectANotReadyRowOnPurpose()
    {
        var (_, result) = await OpenAsync(Row("a.cbz", ready: false));
        Assert.True(El("filing-ok").HasAttribute("disabled")); // nothing selected

        El("filing-include").Change(true);
        El("filing-ok").Click();

        var data = Data(await result);
        Assert.Equal("/down/a.cbz", Assert.Single(data.Preview.Selected).Source);
    }

    [Fact]
    public async Task RowsThatCannotRunAreDisabledAndShowTheirError()
    {
        await OpenAsync(Row("a.cbz", error: "The filing template is invalid: x", warnings: [new FilingWarning(FilingWarnings.ReadOnlyTarget, "ro")]));

        Assert.True(El("filing-include").HasAttribute("disabled"));
        Assert.Contains("Vorlage", El("filing-error").TextContent);
        Assert.Contains("Nur-Lesen", El("filing-warning").TextContent);
        Assert.True(El("filing-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task UncheckingARowUpdatesTheSummaryAndTheResult()
    {
        var (_, result) = await OpenAsync(Row("a.cbz"), Row("b.cbz"));

        All("filing-include")[0].Change(false);
        Assert.Contains("1 Datei wird in die Bibliothek verschoben", El("filing-summary").TextContent);
        El("filing-ok").Click();

        Assert.Equal("/down/b.cbz", Assert.Single(Data(await result).Preview.Selected).Source);
    }

    [Fact]
    public async Task ConflictRowsOfferTheResolutionsOfThePlanAndSkipIsTheDefault()
    {
        var (_, result) = await OpenAsync(Row("a.cbz", conflict: FilingConflict.Different), Row("b.cbz", conflict: FilingConflict.Duplicate));

        var different = All("filing-resolution")[0].QuerySelectorAll("option").Select(o => o.TextContent).ToList();
        var duplicate = All("filing-resolution")[1].QuerySelectorAll("option").Select(o => o.TextContent).ToList();
        Assert.Equal(["Überspringen", "Mit Zusatz (1) ablegen", "Vorhandene Datei in den Papierkorb und ersetzen"], different);
        Assert.Equal(["Überspringen", "Quelle in den Papierkorb"], duplicate);
        Assert.Contains("Dublette", All("filing-conflict")[1].TextContent);

        All("filing-resolution")[0].Change("Replace");
        All("filing-resolution")[1].Change("TrashSource");
        El("filing-ok").Click();

        var rows = Data(await result).Preview.Rows;
        Assert.Equal(FilingResolution.Replace, rows[0].Resolution);
        Assert.Equal(FilingResolution.TrashSource, rows[1].Resolution);
    }

    [Fact]
    public async Task ConflictDefaultIsSkip()
    {
        var (_, result) = await OpenAsync(Row("a.cbz", conflict: FilingConflict.Different));

        El("filing-ok").Click();

        Assert.Equal(FilingResolution.Skip, Data(await result).Preview.Rows[0].Resolution);
    }

    [Fact]
    public async Task ChangingTheTemplateRebuildsThePreviewWithTheNewTemplateAndKeepsTheChoices()
    {
        var (_, result) = await OpenAsync(Row("a.cbz", conflict: FilingConflict.Different), Row("b.cbz"));
        All("filing-include")[1].Change(false);
        All("filing-resolution")[0].Change("KeepBoth");
        Assert.Equal("{series}/{series} #{issue}", _requests[0].Template);

        El("filing-template").Change("Serien/{series}");

        WaitUntil(() => Assert.Equal("Serien/{series}", _requests[^1].Template));
        WaitUntil(() => Assert.False(Has("filing-loading")));
        El("filing-ok").Click();
        var rows = Data(await result).Preview.Rows;
        Assert.Equal(FilingResolution.KeepBoth, rows[0].Resolution);
        Assert.False(rows[1].Selected);
    }

    [Fact]
    public async Task ResetBringsTheDefaultTemplateBack()
    {
        await OpenAsync(Row("a.cbz"));
        El("filing-template").Change("Other");
        WaitUntil(() => Assert.Equal("Other", _requests[^1].Template));

        El("filing-template-reset").Click();

        WaitUntil(() => Assert.Equal("{series}/{series} #{issue}", _requests[^1].Template));
    }

    [Fact]
    public async Task TheTemplateOfTheSettingsIsTheStartValue()
    {
        Settings.Library.FilingTemplate = "Bib/{series}";

        await OpenAsync(Row("a.cbz"));

        Assert.Equal("Bib/{series}", El("filing-template").GetAttribute("value"));
        Assert.Equal("Bib/{series}", _requests[0].Template);
    }

    [Fact]
    public async Task ATemplateErrorIsShownOnceAndBlocksTheRun()
    {
        await OpenAsync(Row("a.cbz"));
        _next = new FilingPreview([Row("a.cbz", error: "The filing template is invalid: x")], "{", "unclosed brace");

        El("filing-template").Change("{series");

        WaitFor("filing-template-error");
        Assert.Contains("unclosed brace", El("filing-template-error").TextContent);
        Assert.True(El("filing-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RequiredFieldsStartFromTheSettingsAndAreSentWithEveryPreview()
    {
        Settings.Library.RequiredFields = ["series", "year"];
        await OpenAsync(Row("a.cbz"));

        Assert.Equal(["series", "year"], _requests[0].RequiredFields);
        Assert.True(El("filing-required-year").HasAttribute("checked"));
        Assert.False(El("filing-required-issue").HasAttribute("checked"));

        El("filing-required-publisher").Change(true);

        WaitUntil(() => Assert.Equal(["series", "year", "publisher"], _requests[^1].RequiredFields));
    }

    [Fact]
    public async Task ASeriesCanBeSwitchedToAnotherCategory()
    {
        await OpenAsync(Row("a.cbz", "Berserk"), Row("b.cbz", "Berserk"));
        Assert.Null(_requests[0].CategoryOverrides);

        El("filing-group-category").Change("manga");

        WaitUntil(() => Assert.NotNull(_requests[^1].CategoryOverrides));
        Assert.Equal(["/down/a.cbz", "/down/b.cbz"], _requests[^1].CategoryOverrides!.Keys.Order());
        Assert.All(_requests[^1].CategoryOverrides!.Values, v => Assert.Equal("manga", v));
    }

    [Fact]
    public async Task TheSwitchesStartFromTheSettingsAndAreReturned()
    {
        Settings.Library.RemoveEmptyFolders = true;
        Settings.Library.TakeCompanionFiles = false;
        var (_, result) = await OpenAsync(Row("a.cbz"));
        Assert.True(El("filing-remove-empty").HasAttribute("checked"));
        Assert.False(El("filing-companions").HasAttribute("checked"));

        El("filing-remove-empty").Change(false);
        El("filing-companions").Change(true);
        El("filing-ok").Click();

        var data = Data(await result);
        Assert.False(data.RemoveEmptyFolders);
        Assert.True(data.TakeCompanionFiles);
    }

    [Fact]
    public async Task CancelReturnsNothing()
    {
        var (_, result) = await OpenAsync(Row("a.cbz"));

        El("filing-cancel").Click();

        Assert.True((await result)!.Canceled);
    }

    [Fact]
    public async Task APreviewFailureIsShown()
    {
        _filing.PreviewAsync(default!, default!, default).ReturnsForAnyArgs<Task<FilingPreview>>(_ => throw new IOException("share gone"));
        var dialogs = Services.GetRequiredService<IDialogService>();

        await dialogs.ShowAsync<LibraryFilingDialog>("x", new DialogParameters { ["Request"] = new LibraryFilingRequest(["/a"], "1 Datei") });

        WaitFor("filing-load-error");
        Assert.Contains("share gone", El("filing-load-error").TextContent);
        Assert.True(El("filing-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AnEmptyPreviewSaysSo()
    {
        await OpenAsync();

        Assert.True(Has("filing-empty"));
    }
}

/// <summary>The filing part of the settings tab "Ablage".</summary>
public sealed class LibraryFilingSettingsTabTests : ComicBaeqqer.Web.Tests.Explorer.ExplorerComponentTestBase
{
    [Fact]
    public void ShowsTheDefaultsAndEditsTheLibrarySettings()
    {
        var settings = new AppSettings();
        var cut = Render<ComicBaeqqer.Web.Components.Settings.LibraryTab>(p => p.Add(c => c.Settings, settings));

        Assert.True(cut.Find("[data-testid='library-required-series']").HasAttribute("checked"));
        Assert.True(cut.Find("[data-testid='library-required-issue']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='library-required-year']").HasAttribute("checked"));
        Assert.True(cut.Find("[data-testid='library-remove-empty']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='library-companions']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='library-move-after-autotag']").HasAttribute("checked"));
        Assert.Equal(settings.FileRename.Template, cut.Find("[data-testid='library-filing-template']").GetAttribute("placeholder"));

        cut.Find("[data-testid='library-filing-template']").Change("{publisher}/{series}");
        cut.Find("[data-testid='library-required-year']").Change(true);
        cut.Find("[data-testid='library-required-series']").Change(false);
        cut.Find("[data-testid='library-remove-empty']").Change(false);
        cut.Find("[data-testid='library-companions']").Change(true);
        cut.Find("[data-testid='library-move-after-autotag']").Change(true);

        Assert.Equal("{publisher}/{series}", settings.Library.FilingTemplate);
        Assert.Equal(["issue", "year"], settings.Library.RequiredFields);
        Assert.False(settings.Library.RemoveEmptyFolders);
        Assert.True(settings.Library.TakeCompanionFiles);
        Assert.True(settings.Library.MoveAfterAutoTag);
    }
}
