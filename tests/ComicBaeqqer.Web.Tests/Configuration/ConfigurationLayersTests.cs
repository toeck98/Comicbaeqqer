using ComicBaeqqer.Web.Configuration;

namespace ComicBaeqqer.Web.Tests.Configuration;

/// <summary>Content-root fallback (working directory without appsettings.json -> folder of the program) and the configuration report.</summary>
public sealed class ConfigurationLayersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cbq-cfg-" + Guid.NewGuid().ToString("N"));

    public ConfigurationLayersTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Dir(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string dir, string file) => File.WriteAllText(Path.Combine(dir, file), "{}");

    [Fact]
    public void ContentRoot_IsTheWorkingDirectory_WhenItHasAnAppSettingsFile()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(cwd, "appsettings.json");
        Write(exe, "appsettings.json");
        Assert.Equal(cwd, ConfigurationLayers.ResolveContentRoot(cwd, exe + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ContentRoot_FallsBackToTheProgramFolder_WhenTheWorkingDirectoryHasNone()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(exe, "appsettings.json");
        Assert.Equal(exe, ConfigurationLayers.ResolveContentRoot(cwd, exe + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ContentRoot_TheExampleFileAloneDoesNotCountAsConfiguration()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(cwd, ConfigurationLayers.ExampleFileName);
        Write(exe, "appsettings.json");
        Assert.Equal(exe, ConfigurationLayers.ResolveContentRoot(cwd, exe));
    }

    [Fact]
    public void ContentRoot_StaysTheWorkingDirectory_WhenNothingIsFound()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Assert.Equal(cwd, ConfigurationLayers.ResolveContentRoot(cwd, exe));
    }

    [Fact]
    public void Describe_ListsTheSettingsAndEnvironmentFileWithTheirState()
    {
        var root = Dir("root");
        Write(root, "appsettings.json");
        var report = ConfigurationLayers.Describe(root, root, "Production");

        Assert.Equal(2, report.Files.Count);
        Assert.True(report.Files[0].Exists);
        Assert.Equal(Path.Combine(root, "appsettings.json"), report.Files[0].Path);
        Assert.False(report.Files[1].Exists);
        Assert.EndsWith("appsettings.Production.json", report.Files[1].Path, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(root, "appsettings.json"), report.SuggestedFile);
        Assert.False(report.ContentRootFallback);
    }

    [Fact]
    public void Describe_ReportsTheFallbackWhenContentRootDiffersFromTheWorkingDirectory()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(exe, "appsettings.json");
        var report = ConfigurationLayers.Describe(exe, cwd, "Production");

        Assert.True(report.ContentRootFallback);
        Assert.Equal(exe, report.ContentRoot);
        Assert.Equal(cwd, report.WorkingDirectory);
    }

    [Fact]
    public void Describe_MissingSettingsFileIsReportedAndTheExpectedPathIsSuggested()
    {
        var root = Dir("root");
        var report = ConfigurationLayers.Describe(root, root, "Production");

        Assert.All(report.Files, f => Assert.False(f.Exists));
        Assert.Equal(Path.Combine(root, ConfigurationLayers.SettingsFileName), report.SuggestedFile);
    }
}
