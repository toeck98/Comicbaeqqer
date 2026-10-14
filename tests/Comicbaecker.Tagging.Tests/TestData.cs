using System.Text.Json;

namespace Comicbaecker.Tagging.Tests;

/// <summary>
/// Access to the files in the TestData folder (copied to the output directory). FROZEN shared helper of this test project.
/// Test vectors come from docs/spec/testdata (see the spec section "Test data"/"Test vectors" of each area).
/// </summary>
internal static class TestData
{
    /// <summary>Absolute path of a test data file.</summary>
    public static string PathOf(string fileName) => System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", fileName);

    /// <summary>Reads a JSON test vector file as a <see cref="JsonDocument"/> (dispose it).</summary>
    public static JsonDocument ReadJson(string fileName) =>
        JsonDocument.Parse(File.ReadAllBytes(PathOf(fileName)), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
}
