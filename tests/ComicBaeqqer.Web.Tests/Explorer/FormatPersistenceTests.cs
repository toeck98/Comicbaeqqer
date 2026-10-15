using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>The read/write format choice is persisted at once (debounced) instead of only at the end (GM-42).</summary>
public sealed class FormatPersistenceTests
{
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly List<AppSettings> _saved = [];

    public FormatPersistenceTests()
    {
        _settings.Current.Returns(new AppSettings());
        _settings.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            lock (_saved)
            {
                _saved.Add(call.Arg<AppSettings>());
            }

            return Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>()));
        });
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static IMetadataFormat Fake(string id)
    {
        var format = Substitute.For<IMetadataFormat>();
        format.Id.Returns(id);
        format.DisplayName.Returns("Fake " + id);
        format.ShortName.Returns(id.ToUpperInvariant());
        format.Enabled.Returns(true);
        format.SupportedFields.Returns(new HashSet<MetadataField> { MetadataField.Series });
        return format;
    }

    private WorkspaceState Workspace(TimeSpan? delay = null) => new(
        Substitute.For<ITaggingService>(),
        new MetadataFormatRegistry([new ComicInfoFormat(), Fake("x")]),
        _settings,
        logger: NullLogger<WorkspaceState>.Instance)
    { PersistDelay = delay ?? TimeSpan.Zero };

    private async Task<AppSettings> WaitSavedAsync(int count = 1)
    {
        for (var i = 0; i < 200; i++)
        {
            lock (_saved)
            {
                if (_saved.Count >= count)
                {
                    return _saved[^1];
                }
            }

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("nothing was saved");
    }

    [Fact]
    public async Task ChangingTheWriteFormatsIsSavedWithoutWaitingForShutdown()
    {
        await using var workspace = Workspace();

        workspace.SetWriteFormats(["cr", "x"]);

        var saved = await WaitSavedAsync();
        Assert.Equal(["cr", "x"], saved.Ui.WriteTags);
        Assert.Equal(["cr"], saved.Ui.ReadTags); // unchanged
    }

    [Fact]
    public async Task ChangingTheReadFormatsIsSavedAndKeepsTheOrder()
    {
        await using var workspace = Workspace();

        await workspace.SetReadFormatsAsync(["x", "cr"], Ct);

        var saved = await WaitSavedAsync();
        Assert.Equal(["x", "cr"], saved.Ui.ReadTags);
    }

    [Fact]
    public async Task OtherSettingsAreCarriedOverNotReset()
    {
        var current = new AppSettings();
        current.Ui.LastOpenedFolder = "Comics/Marvel";
        current.General.Blur = true;
        _settings.Current.Returns(current);
        await using var workspace = Workspace();

        workspace.SetWriteFormats(["x"]);

        var saved = await WaitSavedAsync();
        Assert.Equal("Comics/Marvel", saved.Ui.LastOpenedFolder);
        Assert.True(saved.General.Blur);
        Assert.NotSame(current, saved); // saved a clone, never mutated the live snapshot
        Assert.Equal(["cr"], current.Ui.WriteTags);
    }

    [Fact]
    public async Task AnUnchangedChoiceIsNotWritten()
    {
        await using var workspace = Workspace();

        workspace.SetWriteFormats(["cr"]);
        await Task.Delay(200, Ct);

        await _settings.DidNotReceiveWithAnyArgs().SaveAsync(default!, Ct);
    }

    [Fact]
    public async Task AnEmptyWriteChoiceIsNotStored()
    {
        await using var workspace = Workspace();

        workspace.SetWriteFormats([]);
        await Task.Delay(200, Ct);

        await _settings.DidNotReceiveWithAnyArgs().SaveAsync(default!, Ct);
    }

    [Fact]
    public async Task RapidChangesAreDebouncedIntoOneWriteWithTheLastChoice()
    {
        await using var workspace = Workspace(TimeSpan.FromMilliseconds(300));

        workspace.SetWriteFormats(["x"]);
        workspace.SetWriteFormats(["cr", "x"]);
        workspace.SetWriteFormats(["x", "cr"]);

        var saved = await WaitSavedAsync();
        await Task.Delay(500, Ct);
        Assert.Equal(["x", "cr"], saved.Ui.WriteTags);
        await _settings.Received(1).SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EndOfTheCircuitFlushesAPendingChoice()
    {
        var workspace = Workspace(TimeSpan.FromMinutes(5));
        workspace.SetWriteFormats(["x"]);
        Assert.Empty(_saved);

        await workspace.DisposeAsync();

        Assert.Equal(["x"], Assert.Single(_saved).Ui.WriteTags);
    }

    [Fact]
    public async Task ASaveFailureNeverBreaksTheUi()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("disk full"));
        var workspace = Workspace();

        workspace.SetWriteFormats(["x"]);
        await Task.Delay(200, Ct);
        await workspace.PersistFormatsNowAsync();
        await workspace.DisposeAsync();

        Assert.Equal(["x"], workspace.WriteFormats);
    }

    [Fact]
    public async Task InvalidSettingsAreReportedNotThrown()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string> { ["Ui.WriteTags"] = "bad" })));
        await using var workspace = Workspace();

        var saved = await UiStatePersistence.SaveAsync(_settings, s => s.General.Blur = true, cancellationToken: Ct);

        Assert.False(saved);
    }

    [Fact]
    public async Task UiStatePersistenceAppliesTheChangeToAClone()
    {
        var current = new AppSettings();
        _settings.Current.Returns(current);

        var saved = await UiStatePersistence.SaveAsync(_settings, s => s.General.Blur = true, cancellationToken: Ct);

        Assert.True(saved);
        Assert.False(current.General.Blur);
        Assert.True(Assert.Single(_saved).General.Blur);
    }

    [Fact]
    public async Task NewWorkspaceStartsWithThePersistedChoice()
    {
        var current = new AppSettings();
        current.Ui.ReadTags = ["x", "cr"];
        current.Ui.WriteTags = ["x"];
        _settings.Current.Returns(current);

        await using var workspace = Workspace();

        Assert.Equal(["x", "cr"], workspace.ReadFormats);
        Assert.Equal(["x"], workspace.WriteFormats);
    }
}
