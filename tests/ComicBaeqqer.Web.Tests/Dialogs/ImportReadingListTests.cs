using Bunit;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Projects;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class ReadingListImportRowTests
{
    private static ReadingListBook Book(string series = "S", string number = "1") => new(series, number, "2015", "2015", []);

    private static IndexEntry Entry(string path) => new() { Location = new FileLocation("Comics", path), Version = new FileVersion(1, DateTime.UnixEpoch), HasTags = true };

    private static ReadingListMatch Match(ReadingListMatchKind kind, params string[] files) =>
        new(Book(), 0, kind, [.. files.Select(Entry)]);

    [Theory]
    [InlineData(ReadingListMatchKind.IssueId)]
    [InlineData(ReadingListMatchKind.SeriesNumberYear)]
    [InlineData(ReadingListMatchKind.Uncertain)]
    public void SingleCandidateIsPreselected(ReadingListMatchKind kind)
    {
        var row = new ReadingListImportRow(Match(kind, "a.cbz"));

        Assert.Equal(ReadingListRowAction.File, row.Action);
        Assert.Equal("a.cbz", row.Chosen!.RelativePath);
        Assert.False(row.NeedsChoice);
        Assert.Equal("a.cbz", row.ToEntry()!.File!.RelativePath);
    }

    [Fact]
    public void MultipleIsNeverChosenAutomatically()
    {
        var row = new ReadingListImportRow(Match(ReadingListMatchKind.Multiple, "a.cbz", "b.cbz"));

        Assert.Equal(ReadingListRowAction.Placeholder, row.Action);
        Assert.Null(row.Chosen);
        Assert.True(row.NeedsChoice);
        Assert.Null(row.ToEntry()!.File);
        Assert.Equal(2, row.Options.Count);
    }

    [Fact]
    public void ChoosingResolvesTheAmbiguity()
    {
        var row = new ReadingListImportRow(Match(ReadingListMatchKind.Multiple, "a.cbz", "b.cbz"));

        row.Choose(new FileLocation("Comics", "b.cbz"));

        Assert.False(row.NeedsChoice);
        Assert.Equal("b.cbz", row.ToEntry()!.File!.RelativePath);
    }

    [Fact]
    public void NotFoundIsPlaceholderAndManualAssignmentWorks()
    {
        var row = new ReadingListImportRow(Match(ReadingListMatchKind.NotFound));
        Assert.Equal(ReadingListRowAction.Placeholder, row.Action);
        Assert.False(row.NeedsChoice);

        row.Choose(new FileLocation("Archiv", "x/y.cbz"));

        Assert.Equal(ReadingListRowAction.File, row.Action);
        Assert.Contains(row.Options, o => o.RelativePath == "x/y.cbz");
        row.UsePlaceholder();
        Assert.Null(row.ToEntry()!.File);
    }

    [Fact]
    public void SkipOmitsTheEntry()
    {
        var row = new ReadingListImportRow(Match(ReadingListMatchKind.NotFound));

        row.Skip();

        Assert.Null(row.ToEntry());
    }

    [Fact]
    public void LabelsAreGerman()
    {
        Assert.Equal("nicht gefunden", ReadingListImportRow.KindLabel(ReadingListMatchKind.NotFound));
        Assert.Equal("ID", ReadingListImportRow.KindLabel(ReadingListMatchKind.IssueId));
        Assert.Equal("Secret Wars #1 (2015)", ReadingListImportRow.BookLabel(new ReadingListBook("Secret Wars", "1", null, "2015", [])));
        Assert.Equal("(ohne Serie) #3", ReadingListImportRow.BookLabel(new ReadingListBook(null, "3", null, null, [])));
    }

    [Fact]
    public void RowsFollowTheListOrder()
    {
        var rows = ReadingListImportRow.From([new ReadingListMatch(Book(), 2, ReadingListMatchKind.NotFound, []), new ReadingListMatch(Book(), 0, ReadingListMatchKind.NotFound, [])]);

        Assert.Equal([0, 2], rows.Select(r => r.Match.Position));
    }
}

public sealed class ImportReadingListDialogTests : ProjectComponentTestBase
{
    private const string Cbl = """
        <ReadingList><Name>Secret Wars (2015)</Name><Books>
          <Book Series="Secret Wars" Number="1" Year="2015"><Database Name="cv" Series="1" Issue="42"/></Book>
          <Book Series="Hawkeye" Number="3" Year="2012"/>
          <Book Series="Missing" Number="9" Year="2000"/>
        </Books></ReadingList>
        """;

    private readonly IReadingListMatcher _matcher = Substitute.For<IReadingListMatcher>();

    public ImportReadingListDialogTests()
    {
        Services.AddSingleton(_matcher);
        Services.AddSingleton(Env.Index);
        Env.Index.CountCoverageAsync(default!, default).ReturnsForAnyArgs((3, 2));
        Env.Store.GetItemsAsync(default, default).ReturnsForAnyArgs(Array.Empty<ProjectItem>());
    }

    private static IndexEntry Entry(string root, string path) => new() { Location = new FileLocation(root, path), Version = new FileVersion(1, DateTime.UnixEpoch), HasTags = true };

    private async Task<(Task<ImportReadingListResult?> Result, IRenderedComponent<MudDialogProvider> Provider)> OpenAsync()
    {
        var provider = Render<MudDialogProvider>();
        Render<MudPopoverProvider>();
        var launcher = new DialogLauncher(Services.GetRequiredService<IDialogService>());
        var task = launcher.ShowImportReadingListAsync(new ImportReadingListRequest(["Comics", "Archiv"]));
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='rl-match']")), 5000);
        return (task, provider);
    }

    private async Task UploadAsync(IRenderedComponent<MudDialogProvider> provider, string xml)
    {
        provider.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(xml, "liste.cbl"));
        await Eventually(() => Assert.True(provider.FindAll("[data-testid='rl-source']").Count > 0 || provider.FindAll("[data-testid='rl-error']").Count > 0), 5000);
    }

    private void SetupMatches()
    {
        _matcher.MatchAsync(default!, default, default).ReturnsForAnyArgs(callInfo =>
        {
            var list = callInfo.Arg<ReadingList>();
            IReadOnlyList<ReadingListMatch> result =
            [
                new(list.Books[0], 0, ReadingListMatchKind.IssueId, [Entry("Comics", "sw/1.cbz")]),
                new(list.Books[1], 1, ReadingListMatchKind.Multiple, [Entry("Comics", "h/a.cbz"), Entry("Archiv", "h/b.cbz")]),
                new(list.Books[2], 2, ReadingListMatchKind.NotFound, []),
            ];
            return Task.FromResult(result);
        });
    }

    [Fact]
    public async Task ShowsCoverageHintAndRootsAndDisablesMatchUntilAListIsLoaded()
    {
        var (_, provider) = await OpenAsync();

        Assert.Contains("Noch nicht indiziert: 3", provider.Find("[data-testid='rl-coverage']").TextContent);
        Assert.Equal(2, provider.FindAll("[data-testid='rl-root']").Count);
        Assert.True(provider.Find("[data-testid='rl-match']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task InvalidFileShowsErrorAndKeepsMatchDisabled()
    {
        var (_, provider) = await OpenAsync();

        await UploadAsync(provider, "<ComicInfo/>");

        Assert.Contains("keine gültige Leseliste", provider.Find("[data-testid='rl-error']").TextContent);
        Assert.True(provider.Find("[data-testid='rl-match']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task UploadMatchPreviewShowsKindsAndAmbiguityIsNotPreselected()
    {
        SetupMatches();
        var (_, provider) = await OpenAsync();

        await UploadAsync(provider, Cbl);
        Assert.Contains("Secret Wars (2015)", provider.Find("[data-testid='rl-source']").TextContent);
        await provider.Find("[data-testid='rl-match']").ClickAsync(new());

        await Eventually(() => Assert.Equal(3, provider.FindAll("[data-testid='rl-row']").Count), 5000);
        Assert.Equal(["ID", "mehrere", "nicht gefunden"], provider.FindAll("[data-testid='rl-kind']").Select(k => k.TextContent.Trim()));
        Assert.Contains("1 zugeordnet", provider.Find("[data-testid='rl-summary']").TextContent);
        Assert.Contains("1 mehrdeutige", provider.Find("[data-testid='rl-summary']").TextContent);
        Assert.Equal("Secret Wars (2015)", Field(provider, "rl-name").GetAttribute("value"));
        await _matcher.Received(1).MatchAsync(Arg.Any<ReadingList>(), Arg.Is<IReadOnlyCollection<string>?>(r => r != null && r.Count == 2), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnlySelectedRootsAreSearched()
    {
        SetupMatches();
        var (_, provider) = await OpenAsync();
        await UploadAsync(provider, Cbl);

        provider.FindAll("[data-testid='rl-root']")[1].Change(false);
        await provider.Find("[data-testid='rl-match']").ClickAsync(new());

        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='rl-row']")), 5000);
        await _matcher.Received().MatchAsync(Arg.Any<ReadingList>(), Arg.Is<IReadOnlyCollection<string>?>(r => r != null && r.Count == 1 && r.Contains("Comics")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateBuildsProjectInListOrderWithPlaceholders()
    {
        SetupMatches();
        var created = Proj("Secret Wars (2015)");
        Env.Store.CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(created);
        var (task, provider) = await OpenAsync();
        await UploadAsync(provider, Cbl);
        await provider.Find("[data-testid='rl-match']").ClickAsync(new());
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='rl-row']")), 5000);

        await provider.Find("[data-testid='rl-create']").ClickAsync(new());

        Assert.Equal(created.Id, (await task)!.ProjectId);
        await Env.Store.Received(1).CreateAsync("Secret Wars (2015)", null, null, false, Arg.Any<CancellationToken>());
        await Env.Store.Received(1).AddFilesAsync(created.Id, Arg.Is<IReadOnlyList<FileLocation>>(f => f.Count == 1 && f[0].RelativePath == "sw/1.cbz"), Arg.Any<CancellationToken>());
        // the unresolved ambiguous entry and the missing one become placeholders, in list order
        await Env.Store.Received(1).AddPlaceholdersAsync(
            created.Id,
            Arg.Is<IReadOnlyList<(ProjectPlaceholder Placeholder, int SortOrder)>>(p => p.Count == 2 && p[0].Placeholder.Series == "Hawkeye" && p[0].SortOrder == 1 && p[1].Placeholder.Series == "Missing" && p[1].SortOrder == 2),
            Arg.Any<CancellationToken>());
        await Env.Store.Received(1).ReorderAsync(created.Id, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateFailureShowsErrorAndKeepsDialogOpen()
    {
        SetupMatches();
        Env.Store.CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<Project>(new IOException("db down")));
        var (task, provider) = await OpenAsync();
        await UploadAsync(provider, Cbl);
        await provider.Find("[data-testid='rl-match']").ClickAsync(new());
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='rl-row']")), 5000);

        await provider.Find("[data-testid='rl-create']").ClickAsync(new());

        Assert.Contains("db down", provider.Find("[data-testid='rl-error']").TextContent);
        Assert.False(task.IsCompleted);
    }

    [Fact]
    public async Task BackReturnsToTheSourceStepAndCancelReturnsNull()
    {
        SetupMatches();
        var (task, provider) = await OpenAsync();
        await UploadAsync(provider, Cbl);
        await provider.Find("[data-testid='rl-match']").ClickAsync(new());
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='rl-row']")), 5000);

        await provider.Find("[data-testid='rl-back']").ClickAsync(new());
        Assert.NotEmpty(provider.FindAll("[data-testid='rl-match']"));
        await provider.Find("[data-testid='rl-cancel']").ClickAsync(new());

        Assert.Null(await task);
    }

    [Fact]
    public async Task ChoosingFromRootListsOnlyCblFiles()
    {
        Env.Touch("Comics", "lists/secret.cbl");
        Env.Touch("Comics", "lists/readme.txt");
        SetupMatches();
        var (_, provider) = await OpenAsync();

        await provider.Find("[data-testid='rl-pick-root']").ClickAsync(new());
        await provider.Find("[data-testid='rl-browser-folder']").ClickAsync(new());   // Comics
        await provider.Find("[data-testid='rl-browser-folder']").ClickAsync(new());   // lists

        var files = provider.FindAll("[data-testid='rl-browser-file']");
        Assert.Single(files);
        Assert.Contains("secret.cbl", files[0].TextContent);
    }
}
