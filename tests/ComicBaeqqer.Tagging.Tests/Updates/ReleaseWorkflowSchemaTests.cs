using System.Globalization;
using System.Text.RegularExpressions;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>
/// U9 (plan 16 16.3): the schema numbers that the release workflow writes into <c>release-manifest.json</c> are the numbers of the code. If a schema
/// changes, the workflow and the code are changed in the same commit; forgetting one of them makes this test fail, because a wrong manifest would let
/// the update check approve (or block) an update or rollback wrongly.
/// </summary>
public sealed class ReleaseWorkflowSchemaTests
{
    private static readonly string[] Keys = ["settingsSchemaVersion", "minSettingsSchemaVersion", "dbSchemaVersion", "minDbSchemaVersion"];

    /// <summary>
    /// Walks up from the test output folder (and, when the build output lies outside the repository, e.g. with <c>--artifacts-path</c>, from the working
    /// directory) to the repository root, the folder with <c>ComicBaeqqer.slnx</c>. Plain <see cref="Path"/> operations: the same on Linux and Windows.
    /// </summary>
    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ComicBaeqqer.slnx")))
                {
                    return directory.FullName;
                }
            }
        }

        throw new InvalidOperationException("The repository root (ComicBaeqqer.slnx) was not found above " + AppContext.BaseDirectory + " or " + Directory.GetCurrentDirectory());
    }

    private static string WorkflowText() =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "release.yml"));

    /// <summary>All values written for a key (the workflow must write each exactly once, in the jq filter of the manifest).</summary>
    private static List<int> Values(string workflow, string key) =>
        [.. new Regex(@"(?<![A-Za-z])" + key + @"\s*:\s*(\d+)", RegexOptions.CultureInvariant).Matches(workflow).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];

    private static int Value(string key)
    {
        var values = Values(WorkflowText(), key);
        Assert.True(values.Count == 1, $"release.yml must contain '{key}: <number>' exactly once, found {values.Count}.");
        return values[0];
    }

    [Fact]
    public void TheRepositoryRootAndTheWorkflowAreFound() =>
        Assert.True(File.Exists(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "release.yml")));

    [Fact]
    public void SettingsSchemaVersionInTheWorkflowIsTheOneOfTheCode()
    {
        Assert.Equal(AppSettings.CurrentSchemaVersion, Value("settingsSchemaVersion"));
        Assert.Equal(new AppSettings().SchemaVersion, Value("settingsSchemaVersion"));
    }

    [Fact]
    public void DbSchemaVersionInTheWorkflowIsTheOneOfTheCode() =>
        Assert.Equal(AppDatabaseSchema.CurrentVersion, Value("dbSchemaVersion"));

    [Fact]
    public void TheMinimumVersionsAreSaneAndNotAboveWhatIsWritten()
    {
        Assert.InRange(Value("minSettingsSchemaVersion"), 1, AppSettings.CurrentSchemaVersion);
        Assert.InRange(Value("minDbSchemaVersion"), 1, AppDatabaseSchema.CurrentVersion);
    }

    [Fact]
    public void TheWorkflowWritesAllFourSchemaKeysIntoTheManifest()
    {
        var workflow = WorkflowText();
        foreach (var key in Keys)
        {
            Assert.Single(Values(workflow, key));
        }

        Assert.Contains("release-manifest.json", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSchemaVersionsOfTheCodeAreValid()
    {
        Assert.True(AppSettings.CurrentSchemaVersion >= 1);
        Assert.True(AppDatabaseSchema.CurrentVersion >= 1);
    }

    [Theory]
    [InlineData("settingsSchemaVersion: 1, minSettingsSchemaVersion: 1", "settingsSchemaVersion", new[] { 1 })]
    [InlineData("settingsSchemaVersion: 2, minSettingsSchemaVersion: 1", "minSettingsSchemaVersion", new[] { 1 })]
    [InlineData("dbSchemaVersion:3", "dbSchemaVersion", new[] { 3 })]
    [InlineData("nothing here", "dbSchemaVersion", new int[0])]
    public void TheParserDistinguishesTheMinimumKeys(string text, string key, int[] expected) =>
        Assert.Equal(expected, Values(text, key));
}
