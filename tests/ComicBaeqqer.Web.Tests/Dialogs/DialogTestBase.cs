using AngleSharp.Dom;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Base of the dialog component tests: MudBlazor providers, substituted services, real <see cref="DialogLauncher"/> to open dialogs.</summary>
public abstract class DialogTestBase : BunitContext
{
    protected DialogTestBase()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        SettingsStore.Current.Returns(Settings);
        ConfigureOnline();
        Services.AddSingleton(SettingsStore);
        Services.AddSingleton(Ui);
        Services.AddSingleton(Identifier);
        Services.AddSingleton(ArchiveFactory);
        Services.AddSingleton(Assignments);
        Services.AddSingleton(Policy);
        Services.AddSingleton(Tagging);
        Services.AddSingleton(Workspace);
        Services.AddSingleton(Jobs);
        Services.AddSingleton<IImageHasher>(Hasher);
        Services.AddSingleton(ImageCache);
        Services.AddSingleton(Thumbnails);
        Services.AddSingleton(SevenZip);
        Workspace.CreateContext(Arg.Any<bool>(), Arg.Any<ConversionConfirmResult?>()).Returns(_ => TaggingContext.FromSettings(Settings));
        Services.AddSingleton<IImageUrlBuilder>(new ImageUrlBuilder());
        Provider = Render<MudDialogProvider>();
        Render<MudPopoverProvider>();
    }

    protected IRenderedComponent<MudDialogProvider> Provider { get; }

    /// <summary>Registers the metadata source registry and the dialog launcher; end-to-end tests replace both with real ones.</summary>
    protected virtual void ConfigureOnline()
    {
        Source.Id.Returns("comicvine");
        Source.AttributionHtml.Returns("Daten von <a href=\"https://comicvine.gamespot.com\">Comic Vine</a>");
        Registry.Find("comicvine").Returns(Source);
        Registry.All.Returns([Source]);
        Services.AddSingleton(Registry);
        Services.AddSingleton(Launcher);
    }

    protected IMetadataSource Source { get; } = Substitute.For<IMetadataSource>();

    protected IMetadataSourceRegistry Registry { get; } = Substitute.For<IMetadataSourceRegistry>();

    protected ISettingsStore SettingsStore { get; } = Substitute.For<ISettingsStore>();

    protected AppSettings Settings { get; } = new();

    protected IDialogLauncher Launcher { get; } = Substitute.For<IDialogLauncher>();

    protected IUiDialogService Ui { get; } = Substitute.For<IUiDialogService>();

    protected IIssueIdentifier Identifier { get; } = Substitute.For<IIssueIdentifier>();

    protected IComicArchiveFactory ArchiveFactory { get; } = Substitute.For<IComicArchiveFactory>();

    protected IVolumeAssignmentStore Assignments { get; } = Substitute.For<IVolumeAssignmentStore>();

    protected IFileAccessPolicy Policy { get; } = Substitute.For<IFileAccessPolicy>();

    protected ITaggingService Tagging { get; } = Substitute.For<ITaggingService>();

    protected IWorkspace Workspace { get; } = Substitute.For<IWorkspace>();

    protected FakeImageHasher Hasher { get; } = new();

    protected ComicBaeqqer.Online.Images.IImageCache ImageCache { get; } = Substitute.For<ComicBaeqqer.Online.Images.IImageCache>();

    protected IThumbnailService Thumbnails { get; } = Substitute.For<IThumbnailService>();

    protected IJobService Jobs { get; } = Substitute.For<IJobService>();

    protected ComicBaeqqer.Core.Archives.SevenZip.ISevenZipRunner SevenZip { get; } = Substitute.For<ComicBaeqqer.Core.Archives.SevenZip.ISevenZipRunner>();

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    /// <summary>The real launcher that opens the dialog components under test.</summary>
    protected DialogLauncher RealLauncher => new(Services.GetRequiredService<IDialogService>());

    protected IElement El(string testId) => Provider.Find($"[data-testid='{testId}']");

    protected IReadOnlyList<IElement> All(string testId) => Provider.FindAll($"[data-testid='{testId}']");

    protected bool Has(string testId) => Provider.FindAll($"[data-testid='{testId}']").Count > 0;

    protected void WaitFor(string testId) => Provider.WaitForAssertion(() => Assert.NotEmpty(Provider.FindAll($"[data-testid='{testId}']")), TimeSpan.FromSeconds(10));

    protected void WaitUntil(Action assertion) => Provider.WaitForAssertion(assertion, TimeSpan.FromSeconds(10));

    protected static ComicSeries Series(string id, string name, int? year = null, int? count = null, string publisher = "DC Comics", string? description = "<p>Beschreibung</p>", string image = "https://img.example/s.jpg") => new()
    {
        Id = id,
        Name = name,
        StartYear = year,
        CountOfIssues = count,
        Publisher = publisher,
        Description = description,
        ImageUrl = image,
    };

    protected static GenericMetadata Issue(string id, string number, int? year = 2020, int? month = 3, string title = "Titel", string seriesId = "s1") => new()
    {
        IssueId = id,
        SeriesId = seriesId,
        Issue = number,
        Year = year,
        Month = month,
        Title = title,
        Description = "<p>Heft</p>",
        CoverImage = new ImageHash(0, "cover", "https://img.example/c" + id + ".jpg"),
    };

    protected string SeriesIds() => string.Join(",", All("series-row").Select(r => r.GetAttribute("data-series-id")));
}
