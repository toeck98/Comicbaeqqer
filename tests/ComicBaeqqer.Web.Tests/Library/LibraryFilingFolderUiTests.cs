#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Jobs;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Dialogs;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 11 section 11.3 (package K3), Web side: texts and carry logic.
public sealed class LibraryFilingFolderLogicTests
{
    private static FolderEntry Entry(string relative, FolderEntryKind kind = FolderEntryKind.Other, long size = 10, bool selected = true, bool ready = true, FilingConflict conflict = FilingConflict.None, string? skip = null) => new()
    {
        Source = "/down/Saga/" + relative,
        Relative = relative,
        Kind = kind,
        Size = size,
        Selected = selected,
        Ready = ready,
        Conflict = conflict,
        SkipCode = skip,
        Target = skip is null ? "/lib/Saga/" + relative : null,
    };

    private static FolderPlan Plan(params FolderEntry[] entries) => new() { Source = "/down/Saga", Target = "/lib/Saga", Entries = entries };

    [Fact]
    public void ContentSummaryCountsComicsOtherFilesByTypeSubFoldersAndSize()
    {
        var plan = Plan(
            Entry("1.cbz", FolderEntryKind.Comic, 1024 * 1024),
            Entry("2.cbz", FolderEntryKind.Comic, 1024 * 1024),
            Entry("cover.jpg", FolderEntryKind.Image),
            Entry("series.json", FolderEntryKind.Text),
            Entry("n.txt", FolderEntryKind.Text),
            Entry("x.bin")) with
        {
            SubFolders = ["extras"],
        };

        var text = LibraryFilingLogic.ContentSummary(plan);

        Assert.Equal("2 Comics, 1 Bild, 2 Textdateien, 1 Sonstiges, 1 Unterordner, 2 MB", text);
    }

    [Fact]
    public void ContentSummaryOfASingleComic() =>
        Assert.StartsWith("1 Comic, ", LibraryFilingLogic.ContentSummary(Plan(Entry("1.cbz", FolderEntryKind.Comic))), StringComparison.Ordinal);

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1536L, "1,5 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3 GB")]
    public void BytesAreFormattedInGerman(long bytes, string expected) => Assert.Equal(expected, LibraryFilingLogic.FormatBytes(bytes));

    [Fact]
    public void NotReadyNoteNamesTheComicsThatStayBehind()
    {
        var plan = Plan(
            Entry("1.cbz", FolderEntryKind.Comic),
            Entry("2.cbz", FolderEntryKind.Comic, selected: false, ready: false),
            Entry("3.cbz", FolderEntryKind.Comic, selected: false, ready: false));

        Assert.Equal("2 von 3 Comics nicht bereit, bleiben in Down:/Saga", LibraryFilingLogic.NotReadyNote(plan, "Down:/Saga"));
        Assert.Equal("", LibraryFilingLogic.NotReadyNote(Plan(Entry("1.cbz", FolderEntryKind.Comic)), "x"));
    }

    [Fact]
    public void NotReadyNoteSaysDeselectedWhenTheComicsAreReadyButUnchecked()
    {
        var plan = Plan(Entry("1.cbz", FolderEntryKind.Comic), Entry("2.cbz", FolderEntryKind.Comic, selected: false));

        Assert.Contains("abgewählt", LibraryFilingLogic.NotReadyNote(plan, "x"), StringComparison.Ordinal);
    }

    [Fact]
    public void WholeFolderChoiceNamesTheExtraFilesAndSize()
    {
        Assert.Equal("Ganzen Ordner mitnehmen (5 weitere Dateien, 2 MB)", LibraryFilingLogic.WholeFolderChoiceText(5, 2L * 1024 * 1024));
        Assert.Equal("Ganzen Ordner mitnehmen (1 weitere Datei, 10 B)", LibraryFilingLogic.WholeFolderChoiceText(1, 10));
    }

    [Theory]
    [InlineData("*.nfo, Thumbs.db", new[] { "*.nfo", "Thumbs.db" })]
    [InlineData("*.nfo\nThumbs.db\r\n*.url", new[] { "*.nfo", "Thumbs.db", "*.url" })]
    [InlineData(" ; ,", new string[0])]
    [InlineData("*.NFO, *.nfo", new[] { "*.NFO" })]
    [InlineData(null, new string[0])]
    public void PatternsAreParsedFromTheTextField(string? text, string[] expected) =>
        Assert.Equal(expected, LibraryFilingLogic.ParsePatterns(text));

    [Fact]
    public void SkipAndKindTextsAreGerman()
    {
        Assert.Contains("Dateimuster", LibraryFilingLogic.SkipText(FolderSkipCodes.Excluded));
        Assert.Contains("Verknüpfung", LibraryFilingLogic.SkipText(FolderSkipCodes.Link));
        Assert.Contains("Zugriff verweigert", LibraryFilingLogic.SkipText(FolderSkipCodes.Unreadable));
        Assert.Equal("", LibraryFilingLogic.SkipText(null));
        Assert.Equal("Bild", LibraryFilingLogic.KindName(FolderEntryKind.Image));
        Assert.Equal("Textdatei", LibraryFilingLogic.KindName(FolderEntryKind.Text));
        Assert.Contains("Ähnlicher Ordner", LibraryFilingLogic.WarningText(new FilingWarning(FilingWarnings.SimilarFolder, "A similar folder exists")));
    }

    [Fact]
    public void CarryFoldersKeepsEntryChoicesWhereTheyStillApply()
    {
        var fresh = new FilingPreview([], "t", null)
        {
            FolderPlans =
            [
                Plan(
                    Entry("a.txt", conflict: FilingConflict.Different),
                    Entry("b.txt", conflict: FilingConflict.Duplicate),
                    Entry("c.txt"),
                    Entry("d.txt", skip: FolderSkipCodes.Link, selected: false)),
            ],
        };
        var selection = new Dictionary<string, bool> { ["/down/Saga/c.txt"] = false, ["/down/Saga/d.txt"] = true };
        var resolutions = new Dictionary<string, FilingResolution> { ["/down/Saga/a.txt"] = FilingResolution.KeepBoth, ["/down/Saga/b.txt"] = FilingResolution.KeepBoth };

        var carried = LibraryFilingLogic.CarryFolders(fresh, selection, resolutions, new Dictionary<string, bool>());

        var entries = carried.FolderPlans[0].Entries;
        Assert.Equal(FilingResolution.KeepBoth, entries[0].Resolution);
        Assert.Equal(FilingResolution.Skip, entries[1].Resolution); // KeepBoth does not apply to a duplicate
        Assert.False(entries[2].Selected);
        Assert.False(entries[3].Selected); // cannot run
    }

    [Fact]
    public void CarryFoldersAppliesTheFolderSwitch()
    {
        var fresh = new FilingPreview([], "t", null) { FolderPlans = [Plan(Entry("a.txt"))] };

        var off = LibraryFilingLogic.CarryFolders(fresh, new Dictionary<string, bool>(), new Dictionary<string, FilingResolution>(), new Dictionary<string, bool> { ["/down/Saga"] = false });

        Assert.False(off.FolderPlans[0].Selected);
        Assert.False(off.AnySelected);
        Assert.True(fresh.AnySelected);
    }

    [Fact]
    public void FolderSummaryTellsWhatHappensAndWhatStaysBehind()
    {
        var plan = Plan(Entry("1.cbz", FolderEntryKind.Comic), Entry("2.txt"), Entry("3.txt", selected: false));
        var preview = new FilingPreview([], "t", null) { FolderPlans = [plan] };

        Assert.Equal("2 Dateien aus 1 Ordner werden in die Bibliothek verschoben, 1 bleibt in der Quelle.", LibraryFilingLogic.FolderSummary(preview));
        var copy = preview with { FolderPlans = [plan with { Transfer = FolderTransfer.Copy }] };
        Assert.Contains("in die Bibliothek kopiert", LibraryFilingLogic.FolderSummary(copy), StringComparison.Ordinal);
    }

    [Fact]
    public void FolderResultTextForMoveAndCopy()
    {
        var moved = new FolderRunSummary("/down/Saga", "/lib/Saga", FolderTransfer.Move, 6, 1, 0, 0, true, 100);
        var left = new FolderRunSummary("/down/Saga/", "/lib/Saga", FolderTransfer.Move, 4, 0, 2, 3, false, 100);
        var copied = new FolderRunSummary("/down/Saga", "/lib/Saga", FolderTransfer.Copy, 1, 0, 0, 1, false, 5);

        Assert.Equal("Ordner „Saga“: 6 Dateien verschoben, 1 übersprungen, leerer Quellordner entfernt.", LibraryFilingLogic.FolderResultText(moved));
        Assert.Equal("Ordner „Saga“: 4 Dateien verschoben, 2 fehlgeschlagen, 3 Dateien bleiben im Quellordner.", LibraryFilingLogic.FolderResultText(left));
        Assert.Equal("Ordner „Saga“: 1 Datei kopiert.", LibraryFilingLogic.FolderResultText(copied));
    }
}

// The preview dialog with filing modes (plan 11 11.3).
public sealed class LibraryFilingFolderDialogTests : DialogTestBase
{
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly List<FilingRequest> _requests = [];
    private FilingPreview _next = new([], "t", null);

    public LibraryFilingFolderDialogTests()
    {
        Settings.FileRename.Template = "{series} #{issue}";
        Settings.Library.RequiredFields = ["series", "issue"];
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

    private static FolderEntry Entry(string relative, FolderEntryKind kind = FolderEntryKind.Other, bool selected = true, bool ready = true, FilingConflict conflict = FilingConflict.None, string? skip = null, long size = 100) => new()
    {
        Source = "/down/Saga/" + relative,
        Relative = relative,
        Kind = kind,
        Size = size,
        Selected = selected,
        Ready = ready,
        MissingFields = ready ? [] : ["issue"],
        Conflict = conflict,
        SkipCode = skip,
        Target = skip is null ? "/lib/Comics/Saga/" + relative : null,
    };

    private static FolderPlan Plan(IReadOnlyList<FolderEntry>? entries = null, string? error = null, bool undecided = false, int extraFiles = 0) => new()
    {
        Source = "/down/Saga",
        Target = error is null ? "/lib/Comics/Saga" : null,
        Error = error,
        Undecided = undecided,
        Category = undecided ? "" : "comic",
        Selected = error is null,
        ExtraFiles = extraFiles,
        ExtraBytes = extraFiles * 1000L,
        Entries = entries ?? [Entry("1.cbz", FolderEntryKind.Comic), Entry("cover.jpg", FolderEntryKind.Image), Entry("series.json", FolderEntryKind.Text)],
        SubFolders = ["extras"],
    };

    private async Task<(IDialogReference Reference, Task<DialogResult?> Result)> OpenAsync(FilingPreview preview, LibraryFilingRequest request)
    {
        _next = preview;
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<LibraryFilingDialog>("In Bibliothek verschieben", new DialogParameters { ["Request"] = request });
        WaitFor("filing-mode");
        WaitUntil(() => Assert.False(Has("filing-loading")));
        return (reference, reference.Result);
    }

    private static LibraryFilingResult Data(DialogResult? result) => Assert.IsType<LibraryFilingResult>(result!.Data);

    private static FilingPreview Folders(params FolderPlan[] plans) => new([], "t", null) { FolderPlans = plans };

    [Fact]
    public async Task SelectedFilesStartInTheModeSingleFilesWithTheSeriesFolderSwitchOn()
    {
        await OpenAsync(new FilingPreview([new FilingRow { Source = "/down/a.cbz", Series = "Saga", Target = "/lib/Comics/Saga/a.cbz", Selected = true }], "t", null), new LibraryFilingRequest(["/down/a.cbz"], "1 Datei"));

        Assert.True(El("filing-mode-files").HasAttribute("checked"));
        Assert.False(El("filing-mode-folder").HasAttribute("checked"));
        Assert.True(El("filing-series-folder").HasAttribute("checked"));
        var options = _requests[0].Options;
        Assert.Equal(FilingMode.Files, options.Mode);
        Assert.True(options.CreateSeriesFolder);
        Assert.Equal("{series}", options.SeriesFolderTemplate);
    }

    [Fact]
    public async Task TheFolderActionStartsInTheModeWholeFolderWithMove()
    {
        await OpenAsync(Folders(Plan()), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Der Ordner „Saga“", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.True(El("filing-mode-folder").HasAttribute("checked"));
        Assert.True(El("filing-transfer-move").HasAttribute("checked"));
        Assert.True(El("filing-rename-keep").HasAttribute("checked"));
        var options = _requests[0].Options;
        Assert.Equal(FilingMode.WholeFolder, options.Mode);
        Assert.Equal(FolderTransfer.Move, options.FolderTransfer);
        Assert.False(options.RenameFolderByTemplate);
        Assert.Equal(["/down/Saga"], options.SourceFolders);
        Assert.Empty(options.ExcludePatterns);
        Assert.False(Has("filing-companions")); // only for the mode single files
    }

    [Fact]
    public async Task TheDefaultsOfTheSettingsPickTheModeAndOptions()
    {
        Settings.Library.DefaultModeForFiles = "folder";
        Settings.Library.FolderTransfer = "copy";
        Settings.Library.RenameFolderByTemplate = true;
        Settings.Library.SeriesFolderTemplate = "{series} [DE]";
        Settings.Library.ExcludePatterns = ["*.nfo", "Thumbs.db"];

        await OpenAsync(Folders(Plan()), new LibraryFilingRequest(["/down/Saga/1.cbz"], "1 Datei"));

        var options = _requests[0].Options;
        Assert.Equal(FilingMode.WholeFolder, options.Mode);
        Assert.Equal(FolderTransfer.Copy, options.FolderTransfer);
        Assert.True(options.RenameFolderByTemplate);
        Assert.Equal("{series} [DE]", options.SeriesFolderTemplate);
        Assert.Equal(["*.nfo", "Thumbs.db"], options.ExcludePatterns);
        Assert.Equal("{series} [DE]", El("filing-series-template").GetAttribute("value"));
        Assert.Equal("*.nfo, Thumbs.db", El("filing-exclude").GetAttribute("value"));
        Assert.Contains("Kopieren", El("filing-ok").TextContent);
        // R10: removing emptied source folders is meaningless for copies, the switch is not offered.
        Assert.False(Has("filing-remove-empty"));
        El("filing-transfer-move").Change(true);
        WaitUntil(() => Assert.True(Has("filing-remove-empty")));
    }

    [Fact]
    public async Task SwitchingTheModeRebuildsThePreview()
    {
        await OpenAsync(new FilingPreview([new FilingRow { Source = "/down/Saga/1.cbz", Series = "Saga", Target = "/lib/Comics/Saga/1.cbz", Selected = true }], "t", null), new LibraryFilingRequest(["/down/Saga/1.cbz"], "1 Datei"));
        _next = Folders(Plan());

        El("filing-mode-folder").Change(true);

        WaitUntil(() => Assert.Equal(FilingMode.WholeFolder, _requests[^1].Options.Mode));
        WaitFor("filing-folder");
        WaitUntil(() => Assert.False(Has("filing-loading")));
        Assert.False(Has("filing-series-folder"));
        Assert.True(Has("filing-transfer-move"));
    }

    [Fact]
    public async Task SeriesFolderSwitchAndTemplateGoIntoTheRequest()
    {
        await OpenAsync(new FilingPreview([new FilingRow { Source = "/down/a.cbz", Series = "Saga", Target = "/lib/Comics/a.cbz", Selected = true }], "t", null), new LibraryFilingRequest(["/down/a.cbz"], "1 Datei"));

        El("filing-series-template").Change("{publisher}/{series}");
        WaitUntil(() => Assert.Equal("{publisher}/{series}", _requests[^1].Options.SeriesFolderTemplate));
        El("filing-series-folder").Change(false);

        WaitUntil(() => Assert.False(_requests[^1].Options.CreateSeriesFolder));
        Assert.False(Has("filing-series-template"));
    }

    [Fact]
    public async Task TheFolderPlanShowsTargetContentSummaryAndTheNoteForComicsThatStayBehind()
    {
        var plan = Plan([Entry("1.cbz", FolderEntryKind.Comic), Entry("2.cbz", FolderEntryKind.Comic, selected: false, ready: false), Entry("cover.jpg", FolderEntryKind.Image)]) with { TargetExists = true };
        await OpenAsync(Folders(plan), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.Equal("Saga", El("filing-folder-title").TextContent);
        Assert.Contains("Comics/Saga", El("filing-folder-target").TextContent.Replace('\\', '/'));
        Assert.Contains("2 Comics, 1 Bild, 1 Unterordner", El("filing-folder-summary").TextContent);
        Assert.Contains("Zusammenführen", El("filing-folder-summary").TextContent);
        Assert.Contains("1 von 2 Comics nicht bereit, bleiben in", El("filing-folder-notready").TextContent);
        Assert.Contains("2 Dateien aus 1 Ordner", El("filing-folder-total").TextContent);
    }

    [Fact]
    public async Task EntriesAreListedAndCanBeDeselected()
    {
        var plan = Plan([Entry("1.cbz", FolderEntryKind.Comic), Entry("cover.jpg", FolderEntryKind.Image), Entry("link.txt", skip: FolderSkipCodes.Link, selected: false)]);
        var (_, result) = await OpenAsync(Folders(plan), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.Equal(3, All("filing-entry").Count);
        Assert.Contains("Verknüpfung", All("filing-entry")[2].QuerySelector("[data-testid='filing-entry-skip']")!.TextContent);
        Assert.True(All("filing-entry-include")[2].HasAttribute("disabled"));
        All("filing-entry-include")[1].Change(false);
        WaitUntil(() => Assert.Contains("1 Datei aus 1 Ordner", El("filing-folder-total").TextContent));
        El("filing-ok").Click();

        var entries = Data(await result).Preview.FolderPlans[0].Entries;
        Assert.True(entries[0].Selected);
        Assert.False(entries[1].Selected);
    }

    [Fact]
    public async Task ConflictChoicesPerEntryAreReturned()
    {
        var plan = Plan([Entry("series.json", FolderEntryKind.Text, conflict: FilingConflict.Different), Entry("cover.jpg", FolderEntryKind.Image, conflict: FilingConflict.Duplicate)]);
        var (_, result) = await OpenAsync(Folders(plan), new LibraryFilingRequest(["/down/Saga/x.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        var offered = All("filing-entry-resolution")[0].QuerySelectorAll("option").Select(o => o.TextContent).ToList();
        Assert.Equal(["Überspringen", "Mit Zusatz (1) ablegen", "Vorhandene Datei in den Papierkorb und ersetzen"], offered);
        All("filing-entry-resolution")[0].Change("Replace");
        All("filing-entry-resolution")[1].Change("TrashSource");
        El("filing-ok").Click();

        var entries = Data(await result).Preview.FolderPlans[0].Entries;
        Assert.Equal(FilingResolution.Replace, entries[0].Resolution);
        Assert.Equal(FilingResolution.TrashSource, entries[1].Resolution);
    }

    [Fact]
    public async Task ErrorAndUndecidedFoldersCannotBeRun()
    {
        await OpenAsync(Folders(Plan(error: "A download folder, a target folder or a share root cannot be taken along as a whole")), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.Contains("Unterordner", El("filing-folder-error").TextContent);
        Assert.True(El("filing-folder-include").HasAttribute("disabled"));
        Assert.True(El("filing-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AnUndecidedFolderOffersTheLibraryChoice()
    {
        await OpenAsync(Folders(Plan(undecided: true) with { Target = null, Selected = false }), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));
        _next = Folders(Plan());

        Assert.True(El("filing-folder-category").HasAttribute("data-undecided"));
        El("filing-folder-category").Change("manga");

        WaitUntil(() => Assert.Equal("manga", _requests[^1].CategoryOverrides!["/down/Saga"]));
    }

    [Fact]
    public async Task SkippedFoldersAndWarningsAreShown()
    {
        var plan = Plan() with
        {
            SkippedFolders = [new FolderSkipped("locked", FolderSkipCodes.Unreadable, "denied")],
            Warnings = [new FilingWarning(FilingWarnings.FieldContradictsFolder, "The metadata say manga, the folder is a comic folder.")],
        };
        await OpenAsync(Folders(plan), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.Contains("locked", El("filing-folder-skipped").TextContent);
        Assert.Contains("Zugriff verweigert", El("filing-folder-skipped").TextContent);
        Assert.Contains("Metadaten sagen Manga", El("filing-folder-warning").TextContent);
    }

    [Fact]
    public async Task SelectedFilesOfOneFolderOfferOnlyTheSelectedOrTheWholeFolder()
    {
        await OpenAsync(Folders(Plan(extraFiles: 5)), new LibraryFilingRequest(["/down/Saga/1.cbz"], "1 Datei"));
        Settings.Library.DefaultModeForFiles = "folder";

        // the dialog started in single mode: switch to the whole folder first
        _next = Folders(Plan(extraFiles: 5));
        El("filing-mode-folder").Change(true);
        WaitFor("filing-folder-scope");

        Assert.Contains("Ganzen Ordner mitnehmen (5 weitere Dateien", El("filing-scope-whole").ParentElement!.TextContent);
        Assert.True(El("filing-scope-whole").HasAttribute("checked"));
        _next = new FilingPreview([], "t", null); // only the selected files: no folder plan any more
        El("filing-scope-selected").Change(true);

        WaitUntil(() => Assert.Contains("/down/Saga", _requests[^1].Options.OnlySelectedFolders));

        // the scope choice stays visible and shows the chosen option (R12: a literal checked="false" rendered as checked)
        WaitFor("filing-folder-scope-only");
        Assert.True(El("filing-scope-selected").HasAttribute("checked"));
        Assert.False(El("filing-scope-whole").HasAttribute("checked"));
    }

    [Fact]
    public async Task TheFolderActionDoesNotOfferTheScopeChoice()
    {
        await OpenAsync(Folders(Plan(extraFiles: 5)), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        Assert.False(Has("filing-folder-scope"));
    }

    [Fact]
    public async Task SimilarFolderSuggestionOffersCreateNewOrUseExisting()
    {
        var preview = new FilingPreview([new FilingRow { Source = "/down/a.cbz", Series = "Saga", Target = "/lib/Comics/Saga/a.cbz", Selected = true }], "t", null)
        {
            SimilarFolders = [new SimilarFolderSuggestion("/lib/Comics/Saga", ["/lib/Comics/Saga (2012)"], null, 1)],
        };
        await OpenAsync(preview, new LibraryFilingRequest(["/down/a.cbz"], "1 Datei"));

        Assert.Contains("Ähnlicher Ordner vorhanden: „Saga (2012)“", El("filing-similar-text").TextContent);
        var options = El("filing-similar-choice").QuerySelectorAll("option").Select(o => o.TextContent).ToList();
        Assert.Equal(["Neu anlegen: „Saga“", "In den vorhandenen Ordner: „Saga (2012)“"], options);
        El("filing-similar-choice").Change("/lib/Comics/Saga (2012)");

        WaitUntil(() => Assert.Equal("/lib/Comics/Saga (2012)", _requests[^1].Options.SimilarChoices!["/lib/Comics/Saga"]));
    }

    [Fact]
    public async Task ExcludePatternsGoIntoTheRequest()
    {
        await OpenAsync(Folders(Plan()), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        El("filing-exclude").Change("*.nfo, Thumbs.db");

        WaitUntil(() => Assert.Equal(["*.nfo", "Thumbs.db"], _requests[^1].Options.ExcludePatterns));
    }

    [Fact]
    public async Task TransferAndRenameChoicesGoIntoTheRequest()
    {
        await OpenAsync(Folders(Plan()), new LibraryFilingRequest(["/down/Saga/1.cbz"], "Ordner", FolderEntry: true, SourceFolder: "/down/Saga"));

        El("filing-transfer-copy").Change(true);
        WaitUntil(() => Assert.Equal(FolderTransfer.Copy, _requests[^1].Options.FolderTransfer));
        El("filing-rename-template").Change(true);

        WaitUntil(() => Assert.True(_requests[^1].Options.RenameFolderByTemplate));
        Assert.True(Has("filing-series-template"));
        Assert.Contains("Kopieren", El("filing-ok").TextContent);
    }
}

// The actions with whole folders (plan 11 11.3): the job takes the entries of the folder plans.
public sealed class LibraryFilingFolderActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly AppSettings _settings = new();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public LibraryFilingFolderActionsTests()
    {
        Settings.Current.Returns(_settings);
        _settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "Comics" }];
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_filing);
        services.AddSingleton(_policy);
        services.AddSingleton(Substitute.For<IChangeLog>());
        _actions = new WorkspaceActions(Workspace, _jobs, Substitute.For<IDialogLauncher>(), _ui, services.BuildServiceProvider());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        _actions.LibraryChoiceDialogOverride = _ => Task.FromResult<LibraryChoiceResult?>(new LibraryChoiceResult(GeneralLibraryChoices.ByField, false));
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Allow("/data/down/inbox/Saga", new FileRoot("Down", "/data/down", false)));
        _filing.CollectComicFilesAsync("/data/down/inbox/Saga", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>(["/data/down/inbox/Saga/1.cbz"]));
    }

    private static FolderEntry Entry(string name, bool selected = true) => new() { Source = "/data/down/inbox/Saga/" + name, Relative = name, Target = "/lib/Comics/Saga/" + name, Selected = selected };

    [Fact]
    public async Task TheFolderActionPassesTheFolderAndTheEntryPointToTheDialog()
    {
        LibraryFilingRequest? seen = null;
        _actions.LibraryFilingDialogOverride = request =>
        {
            seen = request;
            return Task.FromResult<LibraryFilingResult?>(null);
        };

        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "inbox/Saga"));

        Assert.True(seen!.FolderEntry);
        Assert.Equal("/data/down/inbox/Saga", seen.SourceFolder);
    }

    [Fact]
    public async Task TheJobCoversTheSelectedEntriesOfTheFolderPlansAndTheMessageNamesTheFolders()
    {
        var plan = new FolderPlan { Source = "/data/down/inbox/Saga", Target = "/lib/Comics/Saga", Entries = [Entry("1.cbz"), Entry("cover.jpg"), Entry("skip.txt", selected: false)] };
        var preview = new FilingPreview([], "t", null) { FolderPlans = [plan] };
        _actions.LibraryFilingDialogOverride = _ => Task.FromResult<LibraryFilingResult?>(new LibraryFilingResult(preview, true, false));
        FilingPreview? ran = null;
        _filing.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            ran = call.Arg<FilingPreview>();
            var batch = new BatchResult
            {
                Kind = BatchKind.MoveToLibrary,
                Files = [FileResult.Ok("/data/down/inbox/Saga/1.cbz") with { NewPath = "/lib/Comics/Saga/1.cbz" }, FileResult.Ok("/data/down/inbox/Saga/cover.jpg") with { NewPath = "/lib/Comics/Saga/cover.jpg" }],
                Outcome = BatchOutcome.Succeeded,
                StartedUtc = DateTimeOffset.UtcNow,
                FinishedUtc = DateTimeOffset.UtcNow,
            };
            return Task.FromResult(new FilingRunResult(batch, call.Arg<FilingRunOptions>().JobId!.Value, ["/data/down/inbox/Saga"], [])
            {
                Folders = [new FolderRunSummary("/data/down/inbox/Saga", "/lib/Comics/Saga", FolderTransfer.Move, 2, 0, 0, 1, false, 20)],
            });
        });

        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "inbox/Saga"));

        Assert.Equal(["/data/down/inbox/Saga/1.cbz", "/data/down/inbox/Saga/cover.jpg"], _enqueued!.Paths);
        Assert.Contains("(2 Dateien)", _enqueued.Title);
        var result = await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        Assert.Single(ran!.FolderPlans);
        Assert.Contains("Ordner „Saga“: 2 Dateien verschoben, 1 Dateien bleiben im Quellordner.", result.Message);
    }

    [Fact]
    public async Task RetryRunsOnlyTheRequestedEntriesOfTheFolder()
    {
        var plan = new FolderPlan { Source = "/data/down/inbox/Saga", Target = "/lib/Comics/Saga", Entries = [Entry("1.cbz"), Entry("cover.jpg")] };
        _actions.LibraryFilingDialogOverride = _ => Task.FromResult<LibraryFilingResult?>(new LibraryFilingResult(new FilingPreview([], "t", null) { FolderPlans = [plan] }, true, false));
        FilingPreview? ran = null;
        _filing.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            ran = call.Arg<FilingPreview>();
            return Task.FromResult(new FilingRunResult(new BatchResult { Kind = BatchKind.MoveToLibrary, Files = [], Outcome = BatchOutcome.Succeeded }, Guid.NewGuid(), [], []));
        });
        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "inbox/Saga"));

        await _enqueued!.Run(["/data/down/inbox/Saga/cover.jpg"], new Progress<BatchProgress>(), Ct);

        Assert.Equal("cover.jpg", Assert.Single(Assert.Single(ran!.FolderPlans).Entries).Relative);
    }
}

/// <summary>The filing mode part of the settings tab "Ablage" (plan 11 11.3).</summary>
public sealed class LibraryFilingModeSettingsTabTests : ComicBaeqqer.Web.Tests.Explorer.ExplorerComponentTestBase
{
    [Fact]
    public void ShowsTheDefaultsAndEditsTheModeSettings()
    {
        var settings = new AppSettings();
        var cut = Render<ComicBaeqqer.Web.Components.Settings.LibraryTab>(p => p.Add(c => c.Settings, settings));

        Assert.Equal("files", cut.Find("[data-testid='library-mode-files']").GetAttribute("value"));
        Assert.Equal("folder", cut.Find("[data-testid='library-mode-folder']").GetAttribute("value"));
        Assert.Equal("move", cut.Find("[data-testid='library-transfer']").GetAttribute("value"));
        Assert.True(cut.Find("[data-testid='library-series-folder']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='library-rename-folder']").HasAttribute("checked"));
        Assert.Equal("{series}", cut.Find("[data-testid='library-series-template']").GetAttribute("placeholder"));
        Assert.Equal("", cut.Find("[data-testid='library-exclude']").GetAttribute("value"));

        cut.Find("[data-testid='library-mode-files']").Change("folder");
        cut.Find("[data-testid='library-mode-folder']").Change("files");
        cut.Find("[data-testid='library-transfer']").Change("copy");
        cut.Find("[data-testid='library-series-folder']").Change(false);
        cut.Find("[data-testid='library-rename-folder']").Change(true);
        cut.Find("[data-testid='library-series-template']").Change("{series} [DE]");
        cut.Find("[data-testid='library-exclude']").Change("*.nfo, Thumbs.db");

        Assert.Equal("folder", settings.Library.DefaultModeForFiles);
        Assert.Equal("files", settings.Library.DefaultModeForFolder);
        Assert.Equal("copy", settings.Library.FolderTransfer);
        Assert.False(settings.Library.CreateSeriesFolder);
        Assert.True(settings.Library.RenameFolderByTemplate);
        Assert.Equal("{series} [DE]", settings.Library.SeriesFolderTemplate);
        Assert.Equal(["*.nfo", "Thumbs.db"], settings.Library.ExcludePatterns);
    }
}
