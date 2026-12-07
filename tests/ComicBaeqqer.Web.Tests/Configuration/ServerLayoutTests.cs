using ComicBaeqqer.Web.Configuration;
using Microsoft.Extensions.Configuration;

namespace ComicBaeqqer.Web.Tests.Configuration;

/// <summary>
/// Server installation (docs/HOSTING.md): <c>&lt;base&gt;/appsettings.Production.json</c> next to <c>&lt;base&gt;/releases</c> belongs to the program in
/// <c>&lt;base&gt;/current</c> and survives updates. Works with plain folders, so it runs the same on Linux and Windows.
/// </summary>
public sealed class ServerLayoutTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "cbq-srv-" + Guid.NewGuid().ToString("N"));

    public ServerLayoutTests() => Directory.CreateDirectory(_base);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Current()
    {
        var path = Path.Combine(_base, "current");
        Directory.CreateDirectory(path);
        return path;
    }

    private void Releases() => Directory.CreateDirectory(Path.Combine(_base, "releases", "v0.2.0"));

    [Fact]
    public void WithoutAReleasesFolderThereIsNoServerLayout()
    {
        Assert.Null(ConfigurationLayers.ServerConfigFile(Current(), "Production"));
    }

    [Fact]
    public void NextToAReleasesFolderTheServerFileIsTheOneInTheBaseFolder()
    {
        Releases();

        var file = ConfigurationLayers.ServerConfigFile(Current(), "Production");

        Assert.Equal(Path.Combine(_base, "appsettings.Production.json"), file);
    }

    [Fact]
    public void RunningFromAReleaseFolderFindsTheSameServerFile()
    {
        // The working directory of a service started in <base>/current is the resolved folder <base>/releases/vX.Y.Z.
        Releases();

        var file = ConfigurationLayers.ServerConfigFile(Path.Combine(_base, "releases", "v0.2.0"), "Production");

        Assert.Equal(Path.Combine(_base, "appsettings.Production.json"), file);
    }

    [Fact]
    public void ARandomFolderNextToNothingIsNoServerLayout()
    {
        var folder = Path.Combine(_base, "somewhere", "app");
        Directory.CreateDirectory(folder);

        Assert.Null(ConfigurationLayers.ServerConfigFile(folder, "Production"));
    }

    [Fact]
    public void ATrailingSeparatorOfTheContentRootDoesNotMatter()
    {
        Releases();

        var file = ConfigurationLayers.ServerConfigFile(Current() + Path.DirectorySeparatorChar, "Staging");

        Assert.Equal(Path.Combine(_base, "appsettings.Staging.json"), file);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankContentRootIsNoServerLayout(string contentRoot) => Assert.Null(ConfigurationLayers.ServerConfigFile(contentRoot, "Production"));

    [Fact]
    public void TheServerFileSitsAboveTheProgramFilesAndBelowEnvironmentVariablesAndTheCommandLine()
    {
        Releases();
        var current = Current();
        File.WriteAllText(Path.Combine(current, "appsettings.json"), """{"A":"program","B":"program","C":"program"}""");
        File.WriteAllText(Path.Combine(_base, "appsettings.Production.json"), """{"B":"server","C":"server","D":"server"}""");
        var builder = new ConfigurationBuilder();
        builder.AddJsonFile(Path.Combine(current, "appsettings.json"), optional: true);
        builder.AddInMemoryCollection(new Dictionary<string, string?> { ["C"] = "environment" }); // stands for environment variables and the command line

        var added = ConfigurationLayers.AddServerConfigFile(builder, current, "Production");
        var configuration = builder.Build();

        Assert.Equal(Path.Combine(_base, "appsettings.Production.json"), added);
        Assert.Equal("program", configuration["A"]);
        Assert.Equal("server", configuration["B"]);
        Assert.Equal("environment", configuration["C"]);
        Assert.Equal("server", configuration["D"]);
    }

    [Fact]
    public void AMissingServerFileIsNotAnError()
    {
        Releases();
        var builder = new ConfigurationBuilder();

        var added = ConfigurationLayers.AddServerConfigFile(builder, Current(), "Production");

        Assert.NotNull(added);
        Assert.Null(builder.Build()["Anything"]);
    }

    [Fact]
    public void WithoutServerLayoutNothingIsAdded()
    {
        var builder = new ConfigurationBuilder();

        Assert.Null(ConfigurationLayers.AddServerConfigFile(builder, Current(), "Production"));
        Assert.Empty(builder.Sources);
    }

    [Fact]
    public void TheReportListsTheServerFileAndSuggestsIt()
    {
        Releases();
        var current = Current();
        File.WriteAllText(Path.Combine(_base, "appsettings.Production.json"), "{}");

        var report = ConfigurationLayers.Describe(current, current, "Production");

        Assert.Equal(3, report.Files.Count);
        var server = report.Files[2];
        Assert.Equal(Path.Combine(_base, "appsettings.Production.json"), server.Path);
        Assert.True(server.Exists);
        Assert.Equal(server.Path, report.SuggestedFile);
    }

    [Fact]
    public void WithoutServerLayoutTheReportIsUnchanged()
    {
        var current = Current();

        var report = ConfigurationLayers.Describe(current, current, "Production");

        Assert.Equal(2, report.Files.Count);
        Assert.Equal(Path.Combine(current, ConfigurationLayers.SettingsFileName), report.SuggestedFile);
    }
}
