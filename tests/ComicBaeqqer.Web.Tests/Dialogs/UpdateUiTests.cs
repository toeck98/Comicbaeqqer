using Bunit;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Builders shared by the update user interface tests.</summary>
internal static class UpdateTestData
{
    public static InstalledVersionInfo Installed(string version = "0.1.0", HostingKind hosting = HostingKind.Native) =>
        new(version, null, 1, 1, hosting);

    public static ReleaseInfo Release(string version, bool prerelease = false, string body = "", ReleaseManifest? manifest = null, string? url = null) =>
        new(version, "v" + version, "ComicBäqqer v" + version, new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero), prerelease, body,
            url ?? "https://github.com/toeck98/Comicbaeqqer/releases/tag/v" + version, [], manifest);

    public static UpdateCheckResult Result(ReleaseInfo? latest, bool hasUpdate = true, bool skipped = false, string? error = null) =>
        new(hasUpdate, latest, skipped, latest is null ? null : new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero), error);
}

/// <summary>Pure texts and Markdown rendering of the version area.</summary>
public sealed class UpdateTextTests
{
    [Theory]
    [InlineData(HostingKind.Native, "Nativ")]
    [InlineData(HostingKind.Docker, "Docker")]
    [InlineData(HostingKind.Development, "Entwicklung")]
    public void HostingNamesAreGerman(HostingKind kind, string expected) => Assert.Contains(expected, UpdateText.Hosting(kind), StringComparison.Ordinal);

    [Fact]
    public void DatesAreGermanAndMissingOnesAreADash()
    {
        var date = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(date.ToLocalTime().ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), UpdateText.Date(date));
        Assert.Equal(date.ToLocalTime().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), UpdateText.Timestamp(date));
        Assert.Equal("–", UpdateText.Date(null));
        Assert.Equal("–", UpdateText.Timestamp(null));
    }

    [Fact]
    public void NewerAndInstalledAreComparedAsVersions()
    {
        var installed = UpdateTestData.Installed("0.9.0");

        Assert.True(UpdateText.IsNewer(installed, UpdateTestData.Release("0.10.0")));
        Assert.False(UpdateText.IsNewer(installed, UpdateTestData.Release("0.9.0")));
        Assert.False(UpdateText.IsNewer(installed, UpdateTestData.Release("0.8.0")));
        Assert.True(UpdateText.IsInstalled(installed, UpdateTestData.Release("0.9.0")));
        Assert.False(UpdateText.IsInstalled(installed, UpdateTestData.Release("0.10.0")));
        Assert.False(UpdateText.IsNewer(UpdateTestData.Installed("unbekannt"), UpdateTestData.Release("9.0.0")));
    }

    [Theory]
    [InlineData("0.2.0", "0.2.0", true)]
    [InlineData("v0.2.0", "0.2.0", true)]
    [InlineData("", "0.2.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    public void SkippedMeansExactlyThatVersion(string skipped, string version, bool expected) =>
        Assert.Equal(expected, UpdateText.IsSkipped(skipped, version));

    [Theory]
    [InlineData("toeck98/Comicbaeqqer", "ghcr.io/toeck98/comicbaeqqer")]
    [InlineData("MyOrg/fork", "ghcr.io/myorg/comicbaeqqer")]
    [InlineData("", "ghcr.io/toeck98/comicbaeqqer")]
    public void DockerImageUsesTheLowerCaseOwner(string repository, string expected) => Assert.Equal(expected, UpdateText.DockerImage(repository));

    [Fact]
    public void DockerHintNamesTheTagAndTheCommand()
    {
        var hint = UpdateText.InstallHint(HostingKind.Docker, "toeck98/Comicbaeqqer", UpdateTestData.Release("0.2.0"));

        Assert.Contains("ghcr.io/toeck98/comicbaeqqer:0.2.0", hint, StringComparison.Ordinal);
        Assert.Contains("docker compose pull && docker compose up -d", hint, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeHintSaysThatTheOneClickUpdateDoesNotExistYet()
    {
        var hint = UpdateText.InstallHint(HostingKind.Native, "toeck98/Comicbaeqqer", UpdateTestData.Release("0.2.0"));

        Assert.Contains("noch nicht verfügbar", hint, StringComparison.Ordinal);
        Assert.Contains("releases/v0.2.0", hint, StringComparison.Ordinal);
    }

    [Fact]
    public void DevelopmentHintHasNoInstallSteps()
    {
        var hint = UpdateText.InstallHint(HostingKind.Development, "toeck98/Comicbaeqqer", UpdateTestData.Release("0.2.0"));

        Assert.Contains("Entwicklungsumgebung", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("docker", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlyAbsoluteHttpsLinksAreLinks()
    {
        Assert.True(UpdateText.IsHttps("https://github.com/x/y"));
        Assert.False(UpdateText.IsHttps("http://github.com/x/y"));
        Assert.False(UpdateText.IsHttps("javascript:alert(1)"));
        Assert.False(UpdateText.IsHttps("/relative"));
        Assert.False(UpdateText.IsHttps(null));
        Assert.Equal("https://github.com/toeck98/Comicbaeqqer/blob/main/docs/HOSTING.md", UpdateText.HostingDocumentUrl("toeck98/Comicbaeqqer"));
    }

    [Fact]
    public void MarkdownIsRenderedAsHtml()
    {
        var html = UpdateText.Notes("## Neu\n\n- Erstens\n- **Zweitens**\n\n`code`");

        Assert.Contains("<h2>Neu</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<li>Erstens</li>", html, StringComparison.Ordinal);
        Assert.Contains("<strong>Zweitens</strong>", html, StringComparison.Ordinal);
        Assert.Contains("<code>code</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptsHandlersAndRawHtmlNeverReachThePage()
    {
        var html = UpdateText.Notes("<script>alert(1)</script>\n\n<img src=\"https://evil.example/x.png\" onerror=\"alert(2)\">\n\n[x](javascript:alert(3))\n\n<b onclick=\"alert(4)\">fett</b>");

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImagesAreDroppedAndLinksOpenInANewTab()
    {
        var html = UpdateText.Notes("![Bild](https://example.org/a.png) und [Seite](https://example.org/seite)");

        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://example.org/seite\"", html, StringComparison.Ordinal);
        Assert.Contains("target=\"_blank\"", html, StringComparison.Ordinal);
        Assert.Contains("noopener", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n ")]
    public void NoTextGivesNoHtml(string? markdown) => Assert.Equal("", UpdateText.Notes(markdown));
}

/// <summary>Settings tab "System": version, switches, manual check, list of versions with changelog, skipping (plan 16 16.2, U3).</summary>
public sealed class SystemTabTests : BunitContext
{
    private readonly IUpdateService _updates = Substitute.For<IUpdateService>();
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly AppSettings _saved = new();

    public SystemTabTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        _store.Current.Returns(_ => _saved);
        _store.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(new SettingsValidationResult(new Dictionary<string, string>()));
        Services.AddSingleton(_store);
        Services.AddSingleton(_ui);
        _updates.GetInstalled().Returns(UpdateTestData.Installed());
    }

    private void UseUpdates() => Services.AddSingleton(_updates);

    private void Serve(IReadOnlyList<ReleaseInfo> releases, UpdateCheckResult? result = null)
    {
        var check = result ?? UpdateTestData.Result(releases.Count > 0 ? releases[0] : null, hasUpdate: releases.Count > 0);
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(check);
        _updates.CheckNowAsync(Arg.Any<CancellationToken>()).Returns(check);
        _updates.GetReleasesAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(releases);
    }

    private IRenderedComponent<SystemTab> RenderTab(AppSettings? settings = null, SettingsValidationResult? validation = null) =>
        Render<SystemTab>(p => p.Add(c => c.Settings, settings ?? new AppSettings()).Add(c => c.Validation, validation));

    [Fact]
    public void WithoutAnUpdateServiceTheTabSaysSo()
    {
        var cut = RenderTab();

        Assert.Contains("nicht verfügbar", cut.Find("[data-testid=updates-unavailable]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=check-now]"));
    }

    [Fact]
    public void ShowsTheInstalledVersionHostingAndSchemaVersions()
    {
        UseUpdates();
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.1.0", new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero), 2, 3, HostingKind.Docker));

        var cut = RenderTab();

        Assert.Equal("v0.1.0", cut.Find("[data-testid=installed-version]").TextContent);
        Assert.Contains("Docker", cut.Find("[data-testid=installed-hosting]").TextContent, StringComparison.Ordinal);
        Assert.Equal("2", cut.Find("[data-testid=installed-settings-schema]").TextContent);
        Assert.Equal("3", cut.Find("[data-testid=installed-db-schema]").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-testid=installed-build]"));
    }

    [Fact]
    public void OpeningTheTabWithTheCheckSwitchedOffAsksNothing()
    {
        UseUpdates();
        _saved.General.CheckForNewVersion = false;

        var cut = RenderTab();

        _updates.DidNotReceive().CheckAsync(Arg.Any<CancellationToken>());
        _updates.DidNotReceive().CheckNowAsync(Arg.Any<CancellationToken>());
        _updates.DidNotReceive().GetReleasesAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Assert.Contains("noch nicht nach Updates gesucht", cut.Find("[data-testid=not-checked]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=release-item]"));
    }

    [Fact]
    public void OpeningTheTabWithTheCheckSwitchedOnLoadsTheList()
    {
        UseUpdates();
        _saved.General.CheckForNewVersion = true;
        Serve([UpdateTestData.Release("0.2.0"), UpdateTestData.Release("0.1.0")]);

        var cut = RenderTab();

        Assert.Equal(2, cut.FindAll("[data-testid=release-item]").Count);
        _updates.Received(1).CheckAsync(Arg.Any<CancellationToken>());
        _updates.DidNotReceive().CheckNowAsync(Arg.Any<CancellationToken>());
        Assert.NotEmpty(cut.FindAll("[data-testid=checked-at]"));
    }

    [Fact]
    public void TheManualCheckAsksGitHubAndShowsTheVersionsNewestFirst()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.3.0-beta.1", prerelease: true), UpdateTestData.Release("0.2.0"), UpdateTestData.Release("0.1.0")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        _updates.Received(1).CheckNowAsync(Arg.Any<CancellationToken>());
        var items = cut.FindAll("[data-testid=release-item]");
        Assert.Equal(["0.3.0-beta.1", "0.2.0", "0.1.0"], items.Select(i => i.GetAttribute("data-version")));
        Assert.Equal("v0.3.0-beta.1", items[0].QuerySelector("[data-testid=release-version]")!.TextContent);
        Assert.NotNull(items[0].QuerySelector("[data-testid=release-prerelease]"));
        Assert.Null(items[1].QuerySelector("[data-testid=release-prerelease]"));
        Assert.NotNull(items[0].QuerySelector("[data-testid=release-new]"));
        Assert.NotNull(items[2].QuerySelector("[data-testid=release-installed]"));
        Assert.Null(items[2].QuerySelector("[data-testid=release-new]"));
        Assert.Equal(UpdateText.Date(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)), items[0].QuerySelector("[data-testid=release-date]")!.TextContent);
    }

    [Fact]
    public void TheChangelogIsRenderedMarkdownWithoutScripts()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0", body: "## Neu\n\n- Eine **Funktion**\n\n<script>alert(1)</script>")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        var notes = cut.Find("[data-testid=release-notes]");
        Assert.NotNull(notes.QuerySelector("h2"));
        Assert.Equal("Neu", notes.QuerySelector("h2")!.TextContent);
        Assert.Equal("Funktion", notes.QuerySelector("li strong")!.TextContent);
        Assert.DoesNotContain("<script", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AReleaseWithoutTextHasNoChangelogSection()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0", body: "")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.Empty(cut.FindAll("[data-testid=release-details]"));
    }

    [Fact]
    public void ANewVersionIsAnnouncedWithTheNativeInstallHint()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.Contains("v0.2.0", cut.Find("[data-testid=update-available-title]").TextContent, StringComparison.Ordinal);
        Assert.Contains("noch nicht verfügbar", cut.Find("[data-testid=install-hint]").TextContent, StringComparison.Ordinal);
        Assert.Equal("https://github.com/toeck98/Comicbaeqqer/releases/tag/v0.2.0", cut.Find("[data-testid=update-release-link]").GetAttribute("href"));
        Assert.Contains("HOSTING.md", cut.Find("[data-testid=hosting-doc-link]").GetAttribute("href"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=up-to-date]"));
    }

    [Fact]
    public void WithDockerHostingTheHintIsTheTagSwitch()
    {
        UseUpdates();
        _updates.GetInstalled().Returns(UpdateTestData.Installed("0.1.0", HostingKind.Docker));
        Serve([UpdateTestData.Release("0.2.0")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        var hint = cut.Find("[data-testid=install-hint]").TextContent;
        Assert.Contains("ghcr.io/toeck98/comicbaeqqer:0.2.0", hint, StringComparison.Ordinal);
        Assert.Contains("docker compose pull", hint, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTheInstalledVersionIsTheNewestTheTabSaysSoAndOffersNoSkip()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.1.0")], UpdateTestData.Result(UpdateTestData.Release("0.1.0"), hasUpdate: false));
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.NotEmpty(cut.FindAll("[data-testid=up-to-date]"));
        Assert.Empty(cut.FindAll("[data-testid=update-available]"));
        Assert.Empty(cut.FindAll("[data-testid=skip-version]"));
    }

    [Fact]
    public void ANetworkProblemIsShownAsAMessage()
    {
        UseUpdates();
        Serve([], UpdateTestData.Result(null, hasUpdate: false, error: "GitHub ist nicht erreichbar."));
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.Equal("GitHub ist nicht erreichbar.", cut.Find("[data-testid=check-error]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=release-item]"));
        Assert.Empty(cut.FindAll("[data-testid=no-releases]"));
    }

    [Fact]
    public void NoPublishedVersionsIsSaidPlainly()
    {
        UseUpdates();
        Serve([], UpdateTestData.Result(null, hasUpdate: false));
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.NotEmpty(cut.FindAll("[data-testid=no-releases]"));
    }

    [Fact]
    public void AnUnexpectedFailureIsShownNotThrown()
    {
        UseUpdates();
        _updates.CheckNowAsync(Arg.Any<CancellationToken>()).Returns<Task<UpdateCheckResult>>(_ => throw new InvalidOperationException("bug"));
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.Contains("fehlgeschlagen", cut.Find("[data-testid=check-error]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void ASchemaUpgradeIsFlaggedOnTheNewerVersionOnly()
    {
        UseUpdates();
        var manifest = new ReleaseManifest("0.3.0", null, 1, 1, 2, 1, []);
        Serve([UpdateTestData.Release("0.3.0", manifest: manifest), UpdateTestData.Release("0.2.0")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        var items = cut.FindAll("[data-testid=release-item]");
        Assert.NotNull(items[0].QuerySelector("[data-testid=release-schema-upgrade]"));
        Assert.Null(items[1].QuerySelector("[data-testid=release-schema-upgrade]"));
    }

    [Fact]
    public void SkippingSavesTheVersionAndMirrorsItIntoThePageSettings()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0")]);
        var pageSettings = new AppSettings();
        var cut = RenderTab(pageSettings);
        cut.Find("[data-testid=check-now]").Click();

        cut.Find("[data-testid=skip-version]").Click();

        _store.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.Ui.DontNotifyAboutThisVersion == "0.2.0"), Arg.Any<CancellationToken>());
        Assert.Equal("0.2.0", pageSettings.Ui.DontNotifyAboutThisVersion);
        _ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("v0.2.0", StringComparison.Ordinal)), Arg.Any<NotificationLevel>());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=skip-version]")));
        Assert.Contains("übersprungen", cut.Find("[data-testid=update-available-title]").TextContent, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("[data-testid=release-item]").QuerySelector("[data-testid=release-skipped]"));
    }

    [Fact]
    public void ASkippedVersionIsMarkedFromTheStart()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0")]);
        var settings = new AppSettings();
        settings.Ui.DontNotifyAboutThisVersion = "0.2.0";
        var cut = RenderTab(settings);

        cut.Find("[data-testid=check-now]").Click();

        Assert.Empty(cut.FindAll("[data-testid=skip-version]"));
        Assert.Contains("übersprungen", cut.Find("[data-testid=update-available-title]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedSkipShowsAMessageAndKeepsThePageSettings()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0")]);
        _store.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(new SettingsValidationResult(new Dictionary<string, string> { ["General.UpdateRepository"] = "The update repository must have the form 'owner/name'." }));
        var pageSettings = new AppSettings();
        var cut = RenderTab(pageSettings);
        cut.Find("[data-testid=check-now]").Click();

        cut.Find("[data-testid=skip-version]").Click();

        Assert.Contains("nicht gespeichert", cut.Find("[data-testid=skip-message]").TextContent, StringComparison.Ordinal);
        Assert.Equal("", pageSettings.Ui.DontNotifyAboutThisVersion);
        Assert.NotEmpty(cut.FindAll("[data-testid=skip-version]"));
    }

    [Fact]
    public void OnlyTenVersionsAreListedAndTheRestIsReferredToGitHub()
    {
        UseUpdates();
        Serve([.. Enumerable.Range(1, 12).Select(i => UpdateTestData.Release($"0.{20 - i}.0"))]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        Assert.Equal(10, cut.FindAll("[data-testid=release-item]").Count);
        Assert.NotEmpty(cut.FindAll("[data-testid=more-releases]"));
    }

    [Fact]
    public void ReleaseLinksAreOnlyRenderedForHttpsAddresses()
    {
        UseUpdates();
        Serve([UpdateTestData.Release("0.2.0", url: "javascript:alert(1)"), UpdateTestData.Release("0.1.5", url: "https://github.com/x/y/releases/tag/v0.1.5")]);
        var cut = RenderTab();

        cut.Find("[data-testid=check-now]").Click();

        var items = cut.FindAll("[data-testid=release-item]");
        Assert.Null(items[0].QuerySelector("[data-testid=release-link]"));
        Assert.Equal("https://github.com/x/y/releases/tag/v0.1.5", items[1].QuerySelector("[data-testid=release-link]")!.GetAttribute("href"));
        Assert.Empty(cut.FindAll("[data-testid=update-release-link]"));
        Assert.DoesNotContain("javascript:", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheSwitchesAndTheRepositoryEditThePageSettings()
    {
        UseUpdates();
        var settings = new AppSettings();
        var cut = RenderTab(settings);

        cut.Find("[data-testid=check-version]").Change(true);
        cut.Find("[data-testid=include-prereleases]").Change(true);
        cut.Find("[data-testid=update-repository-input]").Change("someone/fork");

        Assert.True(settings.General.CheckForNewVersion);
        Assert.True(settings.General.IncludePrereleases);
        Assert.Equal("someone/fork", settings.General.UpdateRepository);
    }

    [Fact]
    public void TheCheckboxesShowTheCurrentValues()
    {
        UseUpdates();
        var settings = new AppSettings();
        settings.General.CheckForNewVersion = true;
        settings.General.IncludePrereleases = true;

        var cut = RenderTab(settings);

        Assert.NotNull(cut.Find("[data-testid=check-version]").GetAttribute("checked"));
        Assert.NotNull(cut.Find("[data-testid=include-prereleases]").GetAttribute("checked"));
        Assert.Equal("toeck98/Comicbaeqqer", cut.Find("[data-testid=update-repository-input]").GetAttribute("value"));
    }

    [Fact]
    public void AValidationErrorOfTheRepositoryIsShownInGerman()
    {
        UseUpdates();
        var validation = new SettingsValidationResult(new Dictionary<string, string> { ["General.UpdateRepository"] = "The update repository must have the form 'owner/name'." });

        var cut = RenderTab(validation: validation);

        Assert.Contains("Eigentümer/Name", cut.Find("[data-testid=update-repository-error]").TextContent, StringComparison.Ordinal);
    }
}

/// <summary>The header notice "Neue Version vX.Y.Z" (plan 16 16.2, U3).</summary>
public sealed class UpdateNoticeTests : BunitContext
{
    private readonly IUpdateService _updates = Substitute.For<IUpdateService>();
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly AppSettings _settings = new() { General = { CheckForNewVersion = true } };

    public UpdateNoticeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        _store.Current.Returns(_ => _settings);
        Services.AddSingleton(_store);
    }

    private IRenderedComponent<UpdateNotice> RenderNotice(UpdateCheckResult result)
    {
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(result);
        Services.AddSingleton(_updates);
        return Render<UpdateNotice>();
    }

    [Fact]
    public void ShowsTheNewVersionWithALinkToTheSystemTab()
    {
        var cut = RenderNotice(UpdateTestData.Result(UpdateTestData.Release("0.2.0")));

        var notice = cut.Find("[data-testid=update-notice]");
        Assert.Contains("Neue Version v0.2.0", notice.TextContent, StringComparison.Ordinal);
        Assert.Equal("/settings?tab=system", notice.GetAttribute("href"));
    }

    [Fact]
    public void IsHiddenWhenThereIsNoUpdate()
    {
        var cut = RenderNotice(UpdateTestData.Result(UpdateTestData.Release("0.1.0"), hasUpdate: false));

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void IsHiddenWhenTheVersionWasSkipped()
    {
        var cut = RenderNotice(UpdateTestData.Result(UpdateTestData.Release("0.2.0"), skipped: true));

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void IsHiddenWhenTheCheckIsSwitchedOff()
    {
        var cut = RenderNotice(UpdateCheckResult.Disabled);

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void IsHiddenAfterAFailedCheck()
    {
        var cut = RenderNotice(UpdateTestData.Result(null, hasUpdate: false, error: "offline"));

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void IsHiddenWithoutAnUpdateService()
    {
        var cut = Render<UpdateNotice>();

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void IsHiddenWhenTheServiceFails()
    {
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns<Task<UpdateCheckResult>>(_ => throw new InvalidOperationException("bug"));
        Services.AddSingleton(_updates);

        var cut = Render<UpdateNotice>();

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void ANewResultOfAQueryAppearsWithoutReloading()
    {
        var cut = RenderNotice(UpdateCheckResult.Disabled);
        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));

        _updates.Checked += Raise.Event<EventHandler<UpdateCheckResult>>(_updates, UpdateTestData.Result(UpdateTestData.Release("0.3.0")));

        cut.WaitForAssertion(() => Assert.Contains("v0.3.0", cut.Find("[data-testid=update-notice]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void AQueryResultIsIgnoredWhileTheSwitchIsOff()
    {
        _settings.General.CheckForNewVersion = false;
        var cut = RenderNotice(UpdateCheckResult.Disabled);

        _updates.Checked += Raise.Event<EventHandler<UpdateCheckResult>>(_updates, UpdateTestData.Result(UpdateTestData.Release("0.3.0")));

        Assert.Empty(cut.FindAll("[data-testid=update-notice]"));
    }

    [Fact]
    public void SkippingTheVersionHidesTheNoticeAtOnce()
    {
        var cut = RenderNotice(UpdateTestData.Result(UpdateTestData.Release("0.2.0")));
        Assert.NotEmpty(cut.FindAll("[data-testid=update-notice]"));
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(UpdateTestData.Result(UpdateTestData.Release("0.2.0"), skipped: true));

        _store.Changed += Raise.Event<EventHandler<AppSettings>>(_store, _settings);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=update-notice]")));
    }

    [Fact]
    public async Task TheHandlersAreRemovedWhenTheComponentIsDisposed()
    {
        _ = RenderNotice(UpdateTestData.Result(UpdateTestData.Release("0.2.0")));

        await DisposeComponentsAsync();

        // after disposing, events must not touch the component any more (no exception)
        _updates.Checked += Raise.Event<EventHandler<UpdateCheckResult>>(_updates, UpdateTestData.Result(UpdateTestData.Release("0.3.0")));
        _store.Changed += Raise.Event<EventHandler<AppSettings>>(_store, _settings);
    }
}
