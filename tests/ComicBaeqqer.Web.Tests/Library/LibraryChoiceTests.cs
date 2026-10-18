#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 11 section 11.1 (package K2): the question "In welche Bibliothek?" and the new parts of the filing preview.
public sealed class LibraryChoiceDialogTests : DialogTestBase
{
    private async Task<Task<DialogResult?>> OpenAsync(LibraryChoiceRequest request)
    {
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<LibraryChoiceDialog>("In welche Bibliothek?", new DialogParameters { ["Request"] = request });
        WaitFor("choice-ok");
        return reference.Result!;
    }

    [Fact]
    public async Task NothingIsPreselectedWithoutAMemoryAndOkWaitsForAChoice()
    {
        await OpenAsync(new LibraryChoiceRequest(2, 2));

        Assert.True(El("choice-ok").HasAttribute("disabled"));
        Assert.False(El("choice-comic").HasAttribute("checked"));
        Assert.False(El("choice-manga").HasAttribute("checked"));
        Assert.False(El("choice-field").HasAttribute("checked"));
        Assert.False(El("choice-remember").HasAttribute("checked"));
    }

    [Theory]
    [InlineData("choice-comic", "comic")]
    [InlineData("choice-manga", "manga")]
    [InlineData("choice-field", "field")]
    public async Task TheChosenLibraryIsReturned(string testId, string expected)
    {
        var result = await OpenAsync(new LibraryChoiceRequest(2, 2));

        El(testId).Change(true);
        El("choice-ok").Click();

        var data = Assert.IsType<LibraryChoiceResult>((await result)!.Data);
        Assert.Equal(expected, data.Choice);
        Assert.False(data.Remember);
    }

    [Fact]
    public async Task RememberIsReturnedWithTheChoice()
    {
        var result = await OpenAsync(new LibraryChoiceRequest(1, 1));

        El("choice-manga").Change(true);
        El("choice-remember").Change(true);
        El("choice-ok").Click();

        var data = Assert.IsType<LibraryChoiceResult>((await result)!.Data);
        Assert.Equal("manga", data.Choice);
        Assert.True(data.Remember);
    }

    [Fact]
    public async Task ARememberedChoicePreselectsTheQuestionButOkStillNeedsNoExtraStep()
    {
        var result = await OpenAsync(new LibraryChoiceRequest(1, 1, "field", true));

        Assert.True(El("choice-field").HasAttribute("checked"));
        Assert.True(El("choice-remember").HasAttribute("checked"));
        Assert.False(El("choice-ok").HasAttribute("disabled"));
        El("choice-ok").Click();

        var data = Assert.IsType<LibraryChoiceResult>((await result)!.Data);
        Assert.Equal("field", data.Choice);
        Assert.True(data.Remember);
    }

    [Fact]
    public async Task CancelReturnsNothing()
    {
        var result = await OpenAsync(new LibraryChoiceRequest(1, 1));

        El("choice-cancel").Click();

        Assert.True((await result)!.Canceled);
    }

    [Fact]
    public async Task HeaderMentionsTheOtherFilesInAMixedSelection()
    {
        await OpenAsync(new LibraryChoiceRequest(2, 5));

        Assert.Contains("2 Dateien", El("choice-header").TextContent);
        Assert.Contains("Kategorie ihres Download-Ordners", El("choice-header").TextContent);
    }

    [Fact]
    public void HeaderIsShortWhenAllFilesAreGeneral()
    {
        Assert.DoesNotContain("Kategorie ihres", LibraryChoiceLogic.Header(new LibraryChoiceRequest(1, 1)), StringComparison.Ordinal);
        Assert.StartsWith("1 Datei ", LibraryChoiceLogic.Header(new LibraryChoiceRequest(1, 1)), StringComparison.Ordinal);
        Assert.StartsWith("1 Datei liegt ", LibraryChoiceLogic.Header(new LibraryChoiceRequest(1, 1)), StringComparison.Ordinal);
        Assert.StartsWith("2 Dateien liegen ", LibraryChoiceLogic.Header(new LibraryChoiceRequest(2, 2)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("comic", "Comic")]
    [InlineData("manga", "Manga")]
    [InlineData("field", "Nach Feld „Manga“")]
    [InlineData("", "Nicht verschieben")]
    public void ChoiceTextsAreGerman(string choice, string expected) => Assert.Equal(expected, LibraryChoiceLogic.ChoiceText(choice));
}

/// <summary>The preview of the filing dialog with undecided rows, the contradiction warning and the passed choice.</summary>
public sealed class LibraryFilingPreviewPlan11Tests : DialogTestBase
{
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly List<FilingRequest> _requests = [];
    private FilingPreview _next = new([], "t", null);

    public LibraryFilingPreviewPlan11Tests()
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

    private static FilingRow Row(string name, string category = "comic", bool undecided = false, IReadOnlyList<FilingWarning>? warnings = null) => new()
    {
        Source = "/down/" + name,
        Series = "Saga",
        Category = category,
        Undecided = undecided,
        Target = undecided ? null : "/lib/Comics/Saga/" + name,
        Warnings = warnings ?? [],
        Selected = !undecided,
    };

    private async Task OpenAsync(string generalChoice, params FilingRow[] rows)
    {
        _next = new FilingPreview(rows, "{series}", null);
        var dialogs = Services.GetRequiredService<IDialogService>();
        await dialogs.ShowAsync<LibraryFilingDialog>("In Bibliothek verschieben", new DialogParameters { ["Request"] = new LibraryFilingRequest([.. rows.Select(r => r.Source)], "2 Dateien", generalChoice) });
        WaitFor("filing-ok");
        WaitUntil(() => Assert.False(Has("filing-loading")));
    }

    [Fact]
    public async Task TheAnswerForGeneralFilesGoesIntoThePreviewRequest()
    {
        await OpenAsync("manga", Row("a.cbz"));

        Assert.Equal("manga", _requests[0].GeneralChoice);
    }

    [Fact]
    public async Task AnUndecidedRowOffersAMandatoryChoiceAndIsNotSelected()
    {
        await OpenAsync("", Row("a.cbz", category: "", undecided: true), Row("b.cbz"));

        var selects = All("filing-row-category");
        Assert.True(selects[0].HasAttribute("data-undecided"));
        Assert.False(selects[1].HasAttribute("data-undecided"));
        Assert.Contains("Bitte wählen", selects[0].TextContent);
        Assert.DoesNotContain("Bitte wählen", selects[1].TextContent);
        Assert.False(All("filing-include")[0].HasAttribute("checked"));
        Assert.True(All("filing-include")[0].HasAttribute("disabled"));
        Assert.Contains("1 ohne Bibliothek", El("filing-summary").TextContent);
        Assert.Contains("1 Datei wird", El("filing-summary").TextContent);
    }

    [Fact]
    public async Task ChoosingALibraryForOneFileSendsAnOverrideForThatFileOnly()
    {
        await OpenAsync("", Row("a.cbz", category: "", undecided: true), Row("b.cbz"));

        All("filing-row-category")[0].Change("manga");

        WaitUntil(() => Assert.NotNull(_requests[^1].CategoryOverrides));
        var overrides = _requests[^1].CategoryOverrides!;
        Assert.Equal("manga", Assert.Single(overrides).Value);
        Assert.Equal("/down/a.cbz", overrides.Keys.Single());
    }

    [Fact]
    public async Task EveryRowOffersTheLibraryToChangeIt()
    {
        await OpenAsync("field", Row("a.cbz"), Row("b.cbz", category: "manga"));

        var selects = All("filing-row-category");
        Assert.Equal(2, selects.Count);
        Assert.False(selects[0].HasAttribute("data-undecided"));

        selects[1].Change("comic");

        WaitUntil(() => Assert.Equal("comic", _requests[^1].CategoryOverrides!["/down/b.cbz"]));
    }

    [Theory]
    [InlineData("The metadata say manga, the folder is a comic folder.", "Metadaten sagen Manga, Ordner ist Comic")]
    [InlineData("The metadata say comic, the folder is a manga folder.", "Metadaten sagen Comic, Ordner ist Manga")]
    public async Task ContradictionWarningIsShownInGermanAndDoesNotBlock(string message, string expected)
    {
        await OpenAsync("", Row("a.cbz", warnings: [new FilingWarning(FilingWarnings.FieldContradictsFolder, message)]));

        var warning = El("filing-warning");
        Assert.Equal(expected, warning.TextContent.Trim());
        Assert.Equal(FilingWarnings.FieldContradictsFolder, warning.GetAttribute("data-code"));
        Assert.False(El("filing-ok").HasAttribute("disabled"));
    }
}
