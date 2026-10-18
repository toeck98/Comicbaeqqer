using ComicBaeqqer.Web.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace ComicBaeqqer.Web.Tests.Configuration;

/// <summary>Layering of appsettings.json, appsettings.Local.json (program folder / content root), COMICBAEQQER_CONFIG and the content-root fallback.</summary>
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

    private static string Write(string dir, string file, string json)
    {
        var path = Path.Combine(dir, file);
        File.WriteAllText(path, json);
        return path;
    }

    private static ConfigurationManager BaseConfig(string contentRoot)
    {
        var cfg = new ConfigurationManager();
        cfg.AddJsonFile(new PhysicalFileProvider(contentRoot), "appsettings.json", optional: true, reloadOnChange: false);
        return cfg;
    }

    [Fact]
    public void ContentRoot_IsTheWorkingDirectory_WhenItHasAConfiguration()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(cwd, "appsettings.json", "{}");
        Write(exe, "appsettings.json", "{}");
        Assert.Equal(cwd, ConfigurationLayers.ResolveContentRoot(cwd, exe + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ContentRoot_FallsBackToTheProgramFolder_WhenTheWorkingDirectoryHasNone()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(exe, "appsettings.json", "{}");
        Assert.Equal(exe, ConfigurationLayers.ResolveContentRoot(cwd, exe + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ContentRoot_AWorkingDirectoryWithOnlyALocalFileCounts()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(cwd, ConfigurationLayers.LocalFileName, "{}");
        Write(exe, "appsettings.json", "{}");
        Assert.Equal(cwd, ConfigurationLayers.ResolveContentRoot(cwd, exe));
    }

    [Fact]
    public void ContentRoot_StaysTheWorkingDirectory_WhenNothingIsFound()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Assert.Equal(cwd, ConfigurationLayers.ResolveContentRoot(cwd, exe));
    }

    [Fact]
    public void LocalCandidates_AreDeduplicated_WhenProgramAndContentRootAreTheSameFolder()
    {
        var dir = Dir("same");
        var list = ConfigurationLayers.LocalCandidates(dir, dir + Path.DirectorySeparatorChar, null);
        Assert.Single(list);
    }

    [Fact]
    public void LocalCandidates_OrderIsProgramFolderThenContentRootThenEnvironmentFile()
    {
        var exe = Dir("exe");
        var root = Dir("root");
        var env = Path.Combine(Dir("elsewhere"), "my.json");
        var list = ConfigurationLayers.LocalCandidates(root, exe, env);
        Assert.Equal(
            [Path.Combine(exe, ConfigurationLayers.LocalFileName), Path.Combine(root, ConfigurationLayers.LocalFileName), env],
            list.Select(x => x.Path).ToArray());
    }

    [Fact]
    public void Apply_LocalFilesOverrideTheDefaults_AndLaterFilesWin()
    {
        var exe = Dir("exe");
        var root = Dir("root");
        var elsewhere = Dir("elsewhere");
        Write(root, "appsettings.json", """{"A":"default","B":"default","C":"default","D":"default"}""");
        Write(exe, ConfigurationLayers.LocalFileName, """{"B":"exe","C":"exe","D":"exe"}""");
        Write(root, ConfigurationLayers.LocalFileName, """{"C":"root","D":"root"}""");
        var env = Write(elsewhere, "mine.json", """{"D":"env-file"}""");

        var cfg = BaseConfig(root);
        var report = ConfigurationLayers.Apply(cfg, root, root, exe, env, "Production");

        Assert.Equal("default", cfg["A"]);
        Assert.Equal("exe", cfg["B"]);
        Assert.Equal("root", cfg["C"]);
        Assert.Equal("env-file", cfg["D"]);
        Assert.Contains(report.Files, f => f.Role.StartsWith("Persönliche", StringComparison.Ordinal) && f.Exists && f.Error is null);
    }

    [Fact]
    public void Apply_EnvironmentVariablesAndCommandLineStayAboveLocalFiles()
    {
        var root = Dir("root");
        Write(root, "appsettings.json", """{"B":"default"}""");
        Write(root, ConfigurationLayers.LocalFileName, """{"B":"local"}""");
        var cfg = BaseConfig(root);
        // sources added later (environment variables, command line in the real host) must win
        cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["B"] = "env" });

        ConfigurationLayers.Apply(cfg, root, root, root, null, "Production");

        Assert.Equal("env", cfg["B"]);
    }

    [Fact]
    public void Apply_MissingFilesAreReportedNotLoaded_AndNothingThrows()
    {
        var root = Dir("root");
        var cfg = BaseConfig(root);
        var report = ConfigurationLayers.Apply(cfg, root, root, root, Path.Combine(root, "nope", "x.json"), "Production");

        Assert.All(report.Files, f => Assert.False(f.Exists));
        Assert.Equal(Path.Combine(root, ConfigurationLayers.LocalFileName), report.SuggestedLocalFile);
    }

    [Fact]
    public void Apply_InvalidJsonInALocalFileIsSkippedWithAnError_NotAStartupCrash()
    {
        var root = Dir("root");
        Write(root, "appsettings.json", """{"A":"default"}""");
        Write(root, ConfigurationLayers.LocalFileName, "{ this is not json");
        var cfg = BaseConfig(root);

        var report = ConfigurationLayers.Apply(cfg, root, root, root, null, "Production");

        Assert.Equal("default", cfg["A"]);
        var broken = Assert.Single(report.Files, f => f.Error is not null);
        Assert.True(broken.Exists);
    }

    [Fact]
    public void Apply_ReportsTheFallbackWhenContentRootDiffersFromTheWorkingDirectory()
    {
        var cwd = Dir("cwd");
        var exe = Dir("exe");
        Write(exe, "appsettings.json", "{}");
        var cfg = BaseConfig(exe);
        var report = ConfigurationLayers.Apply(cfg, exe, cwd, exe, null, "Production");
        Assert.True(report.ContentRootFallback);
        Assert.Equal(exe, report.ContentRoot);
    }
}
