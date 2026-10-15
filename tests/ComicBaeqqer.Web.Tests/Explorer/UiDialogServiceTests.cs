using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Modal queue and answers of UiDialogService (spec 08 §1.7, §2.2, §12, GH #819, GM-02).</summary>
public sealed class UiDialogServiceTests : BunitContext
{
    private readonly UiDialogService _ui;
    private readonly IRenderedComponent<MudDialogProvider> _provider;

    public UiDialogServiceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Render<MudPopoverProvider>();
        _provider = Render<MudDialogProvider>();
        _ui = new UiDialogService(Services.GetRequiredService<IDialogService>(), Services.GetRequiredService<ISnackbar>());
    }

    private void Click(int button)
    {
        var selector = $"[data-testid='ui-dialog-button-{button}']";
        _provider.WaitForAssertion(() => Assert.NotEmpty(_provider.FindAll(selector)));
        _provider.Find(selector).Click();
    }

    private void Closed() => _provider.WaitForAssertion(() => Assert.Empty(_provider.FindAll("[data-testid='ui-dialog-message']")));

    private void Tick()
    {
        _provider.WaitForAssertion(() => Assert.True(_provider.FindAll("input[type='checkbox']").Count > 0, _provider.Markup));
        _provider.Find("input[type='checkbox']").Change(true);
    }

    [Fact]
    public async Task ConfirmReturnsTrueForYesAndFalseForNo()
    {
        var yes = _ui.ConfirmAsync("T", "M", "Ja", "Nein");
        Click(1);
        Assert.True(await yes);
        Closed();

        var no = _ui.ConfirmAsync("T", "M");
        Click(0);
        Assert.False(await no);
    }

    [Fact]
    public async Task ConfirmShowsTitleMessageAndCustomButtonTexts()
    {
        var task = _ui.ConfirmAsync("Titel", "Wirklich löschen?", "Löschen", "Behalten", destructive: true);

        _provider.WaitForAssertion(() => Assert.Contains("Wirklich löschen?", _provider.Find("[data-testid='ui-dialog-message']").TextContent));
        Assert.Contains("Titel", _provider.Markup);
        Assert.Equal("Löschen", _provider.Find("[data-testid='ui-dialog-button-1']").TextContent.Trim());
        Assert.Equal("Behalten", _provider.Find("[data-testid='ui-dialog-button-0']").TextContent.Trim());
        Click(0);
        await task;
    }

    [Fact]
    public async Task TickedDontAskAgainTogetherWithYesIsRemembered_GM02()
    {
        var yes = _ui.ConfirmWithDontAskAgainAsync("T", "M");
        Tick();
        Click(1);

        Assert.Equal((true, true), await yes);
    }

    [Fact]
    public async Task TickedDontAskAgainTogetherWithNoIsNotRemembered_GM02()
    {
        var no = _ui.ConfirmWithDontAskAgainAsync("T", "M");
        Tick();
        Click(0);

        Assert.Equal((false, false), await no);
    }

    [Fact]
    public async Task DontAskAgainWithoutTickingIsFalse()
    {
        var task = _ui.ConfirmWithDontAskAgainAsync("T", "M", "Nie wieder fragen");

        _provider.WaitForAssertion(() => Assert.Contains("Nie wieder fragen", _provider.Markup));
        Click(1);

        Assert.Equal((true, false), await task);
    }

    [Theory]
    [InlineData(0, DirtyDecision.Save)]
    [InlineData(1, DirtyDecision.Discard)]
    [InlineData(2, DirtyDecision.Cancel)]
    public async Task SaveDiscardCancelMapsTheThreeButtons(int button, DirtyDecision expected)
    {
        var task = _ui.AskSaveDiscardCancelAsync("Ungespeichert", "Speichern?");

        _provider.WaitForAssertion(() => Assert.Equal(3, _provider.FindAll("[data-testid^='ui-dialog-button-']").Count));
        Assert.Equal("Speichern", _provider.Find("[data-testid='ui-dialog-button-0']").TextContent.Trim());
        Click(button);

        Assert.Equal(expected, await task);
    }

    [Fact]
    public async Task OnlyOneModalIsOpenAtATimeAndTheNextOneWaits_GH819()
    {
        var first = _ui.ConfirmAsync("Erste", "eins");
        _provider.WaitForAssertion(() => Assert.Contains("eins", _provider.Markup));
        var second = _ui.ConfirmAsync("Zweite", "zwei");
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Single(_provider.FindAll("[data-testid='ui-dialog-message']"));
        Assert.DoesNotContain("zwei", _provider.Markup);

        Click(1);
        Assert.True(await first);
        _provider.WaitForAssertion(() => Assert.Contains("zwei", _provider.Markup));
        Click(0);
        Assert.False(await second);
    }

    [Fact]
    public async Task MessagesAreShownAsPlainTextNeverAsMarkup()
    {
        var task = _ui.ShowMessageAsync("Hinweis", "<img src=x onerror=alert(1)> & <b>fett</b>", Severity.Warning);

        _provider.WaitForAssertion(() => Assert.Contains("&lt;b&gt;fett&lt;/b&gt;", _provider.Markup));
        Assert.Empty(_provider.FindAll("img[src='x']"));
        Click(0);
        await task;
    }

    [Fact]
    public async Task ErrorDetailsAreCollapsedUntilRequested()
    {
        var task = _ui.ShowErrorAsync("Fehler", "Es ging schief", "System.IOException: Stack ...");

        _provider.WaitForAssertion(() => Assert.Contains("Es ging schief", _provider.Markup));
        Assert.Empty(_provider.FindAll("[data-testid='ui-dialog-details']"));
        _provider.Find(".mud-dialog-content button").Click();
        _provider.WaitForAssertion(() => Assert.Contains("System.IOException", _provider.Find("[data-testid='ui-dialog-details']").TextContent));
        Click(0);
        await task;
    }

    [Fact]
    public async Task AFailingDialogCountsAsCancelledAndReleasesTheQueue()
    {
        var dialogs = Substitute.For<IDialogService>();
        dialogs.ShowAsync<ComicBaeqqer.Web.Components.Editor.UiDialog>(Arg.Any<string?>(), Arg.Any<DialogParameters<ComicBaeqqer.Web.Components.Editor.UiDialog>>(), Arg.Any<DialogOptions?>())
            .ThrowsAsync(new InvalidOperationException("provider missing"));
        var ui = new UiDialogService(dialogs, Services.GetRequiredService<ISnackbar>());

        Assert.False(await ui.ConfirmAsync("T", "M"));
        Assert.Equal(DirtyDecision.Cancel, await ui.AskSaveDiscardCancelAsync("T", "M"));
        Assert.Equal((false, false), await ui.ConfirmWithDontAskAgainAsync("T", "M"));
    }

    [Theory]
    [InlineData(0, UiDialogExtensions.ConflictDecision.Reload)]
    [InlineData(1, UiDialogExtensions.ConflictDecision.Overwrite)]
    [InlineData(2, UiDialogExtensions.ConflictDecision.Cancel)]
    public async Task ConflictQuestionOffersReloadOverwriteCancel(int button, UiDialogExtensions.ConflictDecision expected)
    {
        var task = _ui.AskConflictAsync("a.cbz");

        _provider.WaitForAssertion(() => Assert.Contains("a.cbz", _provider.Markup));
        Assert.Equal("Neu laden", _provider.Find("[data-testid='ui-dialog-button-0']").TextContent.Trim());
        Assert.Equal("Trotzdem speichern", _provider.Find("[data-testid='ui-dialog-button-1']").TextContent.Trim());
        Click(button);

        Assert.Equal(expected, await task);
    }

    [Fact]
    public void NotifyShowsAToastWithTheRightSeverity()
    {
        _ui.Notify("fertig", NotificationLevel.Success);

        Assert.Contains(Services.GetRequiredService<ISnackbar>().ShownSnackbars, s => s.Message == "fertig" && s.Severity == Severity.Success);
    }
}
