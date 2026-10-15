using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Tagging.Volumes;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class VolumeAssignmentStoreTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly VolumeAssignmentStore _store;

    public VolumeAssignmentStoreTests()
    {
        _store = new VolumeAssignmentStore(_f.Database, TimeProvider.System);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _f.Dispose();

    private static ComicVineId Vol(string id) => new(ComicVineIdKind.Volume, id);

    [Fact]
    public async Task UnknownKeyReturnsNull()
    {
        Assert.Null(await _store.GetAsync(VolumeAssignmentScope.Folder, "Lib:/x", Ct));
        Assert.Empty(await _store.GetManyAsync(VolumeAssignmentScope.Folder, [], Ct));
        Assert.Empty(await _store.GetManyAsync(VolumeAssignmentScope.Folder, ["Lib:/x"], Ct));
    }

    [Fact]
    public async Task SetGetRoundTripKeepsOrderAndDeduplicates()
    {
        await _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/Marvel/Spidey", [Vol("4605"), Vol("18"), Vol("4605")], Ct);
        var a = await _store.GetAsync(VolumeAssignmentScope.Folder, "Lib:/Marvel/Spidey", Ct);
        Assert.NotNull(a);
        Assert.Equal(VolumeAssignmentScope.Folder, a.Scope);
        Assert.Equal("Lib:/Marvel/Spidey", a.ScopeKey);
        Assert.Equal(["4050-4605", "4050-18"], a.VolumeIds.Select(i => i.ToString()).ToArray());
        Assert.All(a.VolumeIds, i => Assert.Equal(ComicVineIdKind.Volume, i.Kind));
        Assert.True(a.UpdatedUtc > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task SetOverwritesAndEmptyListDeletes()
    {
        await _store.SetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString(), [Vol("1")], Ct);
        await _store.SetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString(), [Vol("2"), Vol("3")], Ct);
        Assert.Equal(["4050-2", "4050-3"], (await _store.GetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString(), Ct))!.VolumeIds.Select(i => i.ToString()).ToArray());
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM volume_assignments"));

        await _store.SetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString(), [], Ct);
        Assert.Null(await _store.GetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString(), Ct));
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM volume_assignments"));
        await _store.SetAsync(VolumeAssignmentScope.Project, "never-existed", [], Ct); // no-op
    }

    [Fact]
    public async Task ScopesAreIndependent()
    {
        var id = Guid.NewGuid().ToString();
        await _store.SetAsync(VolumeAssignmentScope.Folder, id, [Vol("1")], Ct);
        await _store.SetAsync(VolumeAssignmentScope.Project, id, [Vol("2")], Ct);
        Assert.Equal("4050-1", (await _store.GetAsync(VolumeAssignmentScope.Folder, id, Ct))!.VolumeIds.Single().ToString());
        Assert.Equal("4050-2", (await _store.GetAsync(VolumeAssignmentScope.Project, id, Ct))!.VolumeIds.Single().ToString());
    }

    [Fact]
    public async Task FolderKeysAreNormalised()
    {
        await _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/Marvel/Spidey/", [Vol("7")], Ct);
        var back = await _store.GetAsync(VolumeAssignmentScope.Folder, "LIB:\\Marvel\\Spidey", Ct);
        Assert.NotNull(back);
        Assert.Equal("LIB:\\Marvel\\Spidey", back.ScopeKey); // result carries the caller's spelling

        var differentCase = await _store.GetAsync(VolumeAssignmentScope.Folder, "Lib:/marvel/SPIDEY", Ct);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(differentCase);
        }
        else
        {
            Assert.Null(differentCase);
        }
    }

    [Fact]
    public async Task ProjectKeysAcceptAnyGuidFormat()
    {
        var id = Guid.NewGuid();
        await _store.SetAsync(VolumeAssignmentScope.Project, id.ToString("N").ToUpperInvariant(), [Vol("9")], Ct);
        Assert.NotNull(await _store.GetAsync(VolumeAssignmentScope.Project, id.ToString("D"), Ct));
        Assert.NotNull(await _store.GetAsync(VolumeAssignmentScope.Project, "{" + id.ToString("D") + "}", Ct));
    }

    [Fact]
    public async Task GetManyReturnsOnlyExistingAndHandlesManyKeys()
    {
        await _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/a", [Vol("1")], Ct);
        await _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/c", [Vol("3")], Ct);
        var keys = new List<string> { "Lib:/a", "Lib:/b", "Lib:/c", "Lib:/a", " " };
        keys.AddRange(Enumerable.Range(0, 1000).Select(i => "Lib:/none/" + i));

        var result = await _store.GetManyAsync(VolumeAssignmentScope.Folder, keys, Ct);

        Assert.Equal(["Lib:/a", "Lib:/c"], result.Select(r => r.ScopeKey).Order().ToArray());
        Assert.Empty(await _store.GetManyAsync(VolumeAssignmentScope.Project, keys, Ct));
    }

    [Fact]
    public async Task EmptyKeyIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SetAsync(VolumeAssignmentScope.Folder, " ", [Vol("1")], Ct));
    }

    [Fact]
    public async Task ParallelSetsAreSafe()
    {
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(
            () => _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/same", [Vol((i + 1).ToString())], Ct), Ct)));
        Assert.Single((await _store.GetAsync(VolumeAssignmentScope.Folder, "Lib:/same", Ct))!.VolumeIds);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM volume_assignments"));
    }

    [Fact]
    public async Task CorruptRowIsTreatedAsMissing()
    {
        await _store.SetAsync(VolumeAssignmentScope.Folder, "Lib:/x", [Vol("1")], Ct);
        await using (var connection = await _f.Database.OpenConnectionAsync(Ct))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE volume_assignments SET volume_ids = 'not json'";
            await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Null(await _store.GetAsync(VolumeAssignmentScope.Folder, "Lib:/x", Ct));
    }
}
