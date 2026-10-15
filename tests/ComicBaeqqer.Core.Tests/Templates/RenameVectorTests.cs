using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Core.Tests.Metadata;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>Spec vectors cli-rename-templates.json and cli-rename-extra.json executed through <see cref="FileRenamer.DetermineName"/>.</summary>
public sealed class RenameVectorTests
{
    private static readonly FileRenamer Renamer = new(new MetadataTemplateFormatter(), Substitute.For<ComicBaeqqer.Core.FileSystem.IFileAccessPolicy>());

    public static TheoryData<string> TemplateIds() => Ids("cli-rename-templates.json");

    public static TheoryData<string> ExtraIds() => Ids("cli-rename-extra.json");

    private static TheoryData<string> Ids(string file)
    {
        using var doc = TestData.ReadJson(file);
        var data = new TheoryData<string>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("id", out var id))
            {
                data.Add(id.GetString()!);
            }
        }

        return data;
    }

    internal static RenamePlatform Platform(string name) => name.ToLowerInvariant() switch
    {
        "universal" => RenamePlatform.Universal,
        "windows" => RenamePlatform.Windows,
        "linux" or "posix" => RenamePlatform.Linux,
        "macos" => RenamePlatform.MacOS,
        _ => RenamePlatform.Auto,
    };

    private static (JsonElement Case, GenericMetadata Metadata) Load(string file, string id)
    {
        using var doc = TestData.ReadJson(file);
        JsonElement? definitions = null;
        JsonElement? found = null;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("metadata_definitions", out var d))
            {
                definitions = d.Clone();
            }
            else if (e.GetProperty("id").GetString() == id)
            {
                found = e.Clone();
            }
        }

        var c = found!.Value;
        var name = c.GetProperty("metadata").GetString()!;
        var md = name == "md_test" || definitions is null || !definitions.Value.TryGetProperty(name, out var def)
            ? MetadataJson.MdTest()
            : MetadataJson.Load(def);
        return (c, md);
    }

    private static string Norm(string s) => s.Replace('\\', '/');

    private static (RenameNameResult? Result, TemplateException? Error) Run(JsonElement c, GenericMetadata md)
    {
        var options = new FileRenamerOptions
        {
            Template = c.GetProperty("template").GetString()!,
            Move = c.GetProperty("move").GetBoolean(),
            MoveOnly = c.GetProperty("move_only").GetBoolean(),
            SmartCleanup = c.GetProperty("smart_cleanup").GetBoolean(),
            Platform = Platform(c.GetProperty("platform").GetString()!),
            IssueZeroPadding = c.GetProperty("issue_zero_padding").GetInt32(),
        };
        try
        {
            return (Renamer.DetermineName(md, c.GetProperty("original_name").GetString()!, c.GetProperty("ext").GetString()!, options), null);
        }
        catch (TemplateException ex)
        {
            return (null, ex);
        }
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public void UpstreamTemplateVectors(string id)
    {
        var (c, md) = Load("cli-rename-templates.json", id);
        var (result, error) = Run(c, md);
        if (c.GetProperty("expected_exception").ValueKind != JsonValueKind.Null)
        {
            Assert.NotNull(error);
            return;
        }

        Assert.Null(error);
        Assert.Equal(Norm(c.GetProperty("expected").GetString()!), Norm(result!.RelativePath));
        Assert.Equal(c.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).Distinct().Order(), result.Warnings.Order());
    }

    /// <summary>Vectors whose Python result is a known bug; the port expectation (R-ids) replaces the Python value.</summary>
    private static readonly Dictionary<string, string?> PortExpected = new()
    {
        ["extra-10"] = "2007-10.cbz", // R-10: '/' inside a format spec is not a path separator
        ["extra-11"] = "Cory Doctorow's Futuristic Tales of the Here and Now.cbz", // R-2: invalid date -> empty {date}
        ["extra-34"] = "0001.cbz", // R-7: numeric looking issue pads with zeros on the left
        ["extra-35"] = "001.cbz", // R-7
    };

    [Theory]
    [MemberData(nameof(ExtraIds))]
    public void ExtraVectors(string id)
    {
        var (c, md) = Load("cli-rename-extra.json", id);
        var before = md.Clone();
        var (result, error) = Run(c, md);
        Assert.True(md.ValueEquals(before), "R-1: metadata must not be mutated");
        Assert.Equal(before.Issue, md.Issue);

        if (PortExpected.TryGetValue(id, out var port))
        {
            Assert.Null(error);
            Assert.Equal(port, result!.RelativePath);
            return;
        }

        if (c.GetProperty("expected_exception").ValueKind != JsonValueKind.Null)
        {
            Assert.NotNull(error);
            Assert.Contains(c.GetProperty("expected_exception").GetString()!.Split(": ", 2)[1], error.Message);
            return;
        }

        Assert.Null(error);
        var expected = Norm(c.GetProperty("expected").GetString()!);
        if (id == "extra-76")
        {
            // R-8: the budget includes the extension (255 units for stem + ".cbz").
            expected = expected[..^4][..251].TrimEnd(' ', '.') + ".cbz";
        }

        Assert.Equal(expected, Norm(result!.RelativePath));
        var warnings = c.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).Distinct().Order().ToList();
        Assert.Equal(warnings, result.Warnings.Order().ToList()); // R-9: distinct
    }
}
