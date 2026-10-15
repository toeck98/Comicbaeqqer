using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>PublisherRegistry (core-metadata, P2b). Vectors: utils-publishers.json.</summary>
public sealed class PublisherRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbq-pub-" + Guid.NewGuid().ToString("N"));

    public PublisherRegistryTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private PublisherRegistry Create(string? overrideJson = null)
    {
        var file = Path.Combine(_dir, "publishers.json");
        if (overrideJson is not null)
        {
            File.WriteAllText(file, overrideJson);
        }

        var paths = Substitute.For<IAppPaths>();
        paths.PublishersOverrideFile.Returns(file);
        return new PublisherRegistry(paths, NullLogger<PublisherRegistry>.Instance);
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ToData(JsonElement obj) =>
        obj.EnumerateObject().ToDictionary(
            p => p.Name,
            p => (IReadOnlyDictionary<string, string>)p.Value.EnumerateObject().ToDictionary(a => a.Name, a => a.Value.GetString()!));

    [Fact]
    public void Vectors()
    {
        using var doc = TestData.ReadJson("utils-publishers.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var seed = e.GetProperty("publishersSeed");
            PublisherRegistry registry;
            if (seed.ValueKind == JsonValueKind.Object)
            {
                registry = CreateEmpty();
                registry.Update(ToData(seed));
            }
            else
            {
                registry = Create(); // "publishers.json" = the bundled data
            }

            if (e.TryGetProperty("update", out var update))
            {
                registry.Update(ToData(update));
            }

            var expected = e.TryGetProperty("expectedFixed", out var fixedExpected) ? fixedExpected : e.GetProperty("expected");
            var (imprint, publisher) = registry.GetPublisher(e.GetProperty("input").GetString()!);
            Assert.Equal(expected[0].GetString(), imprint);
            Assert.Equal(expected[1].GetString(), publisher);
            n++;
        }

        Assert.True(n >= 70);
    }

    // A seeded vector ("publishersSeed": {...}) expects ONLY those publishers, so the bundled data must not interfere.
    private static PublisherRegistry CreateEmpty() =>
        new(Substitute.For<IAppPaths>(), NullLogger<PublisherRegistry>.Instance, loadFiles: false);

    [Fact]
    public void Bundled_Fixed_U20_DeadAliasesWork()
    {
        var r = Create();
        Assert.Equal(("", "Image Comics"), r.GetPublisher("Image"));
        Assert.Equal(("Dark Circle Comics", "Archie Comics"), r.GetPublisher("dark circle comics"));
        Assert.Equal(("Mighty Comics Group", "Archie Comics"), r.GetPublisher("Mighty Comics Group"));
    }

    [Fact]
    public void NeverThrows_UnknownAndEmpty()
    {
        var r = Create();
        Assert.Equal(("", ""), r.GetPublisher(""));
        Assert.Equal(("", "nothing"), r.GetPublisher("nothing"));
        Assert.Equal(("", " marvel"), r.GetPublisher(" marvel"));
    }

    [Fact]
    public void PublisherNames_PriorityOrder()
    {
        var names = Create().PublisherNames;
        Assert.Equal(["Marvel", "DC Comics", "Dark Horse Comics", "Archie Comics", "Image Comics", "Fawcett"], names);
    }

    [Fact]
    public void SingleWordKeywords_FoldedNoSpaces()
    {
        var k = Create().SingleWordPublisherKeywords;
        Assert.Contains("marvel", k);
        Assert.Contains("fawcett", k);
        Assert.DoesNotContain("dc comics", k);
    }

    [Fact]
    public void Update_CaseInsensitivePublisherMatch_NoDuplicate_AndRaisesChanged()
    {
        var r = Create();
        var raised = 0;
        r.Changed += (_, _) => raised++;
        r.Update(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["marvel"] = new Dictionary<string, string> { ["Test Alias"] = "Test" },
            ["New Pub"] = new Dictionary<string, string> { ["np"] = "" },
        });
        Assert.Equal(1, raised);
        Assert.Equal(("Test", "Marvel"), r.GetPublisher("TEST alias"));
        Assert.Equal(("", "New Pub"), r.GetPublisher("np"));
        Assert.Equal(7, r.PublisherNames.Count);
        Assert.Equal("New Pub", r.PublisherNames[^1]);
    }

    [Fact]
    public void OverrideFile_IsMerged_BomTolerated()
    {
        var r = Create("﻿{ \"DC Comics\": { \"My Imprint\": \"Mine\" }, \"Zed\": {} }");
        Assert.Equal(("Mine", "DC Comics"), r.GetPublisher("my imprint"));
        Assert.Equal(("", "Zed"), r.GetPublisher("ZED"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2]")]
    [InlineData("{ \"A\": [1] }")]
    [InlineData("{ \"A\": { \"x\": 5 } }")]
    public void InvalidOverrideFile_IsIgnored_RegistryUsable(string json)
    {
        var r = Create(json);
        Assert.Equal(("", "Marvel"), r.GetPublisher("marvel comics"));
        Assert.Equal(6, r.PublisherNames.Count);
    }

    [Fact]
    public void ConcurrentReadsAndUpdates_AreSafe()
    {
        var r = Create();
        Parallel.For(0, 200, i =>
        {
            if (i % 10 == 0)
            {
                r.Update(new Dictionary<string, IReadOnlyDictionary<string, string>> { [$"P{i}"] = new Dictionary<string, string> { [$"a{i}"] = "x" } });
            }

            Assert.Equal("Marvel", r.GetPublisher("marvel").Publisher);
        });
        Assert.Equal(("x", "P50"), r.GetPublisher("a50"));
    }
}
