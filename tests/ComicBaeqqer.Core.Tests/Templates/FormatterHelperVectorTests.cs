using System.Text.Json;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>Spec vectors cli-formatter-helpers.json (rstrip, strip_internal, split_replacement, is_strict, handle_replacements, convert_field).</summary>
public sealed class FormatterHelperVectorTests
{
    private static List<JsonElement> Cases(params string[] functions)
    {
        using var doc = TestData.ReadJson("cli-formatter-helpers.json");
        return [.. doc.RootElement.EnumerateArray().Where(e => functions.Contains(e.GetProperty("function").GetString())).Select(e => e.Clone())];
    }

    public static TheoryData<int> RStripCases() => Indexes("rstrip");

    public static TheoryData<int> StripInternalCases() => Indexes("strip_internal");

    public static TheoryData<int> SplitCases() => Indexes("split_replacement");

    public static TheoryData<int> StrictCases() => Indexes("is_strict");

    public static TheoryData<int> ReplacementCases() => Indexes("handle_replacements(format_value)", "handle_replacements(literal_text)");

    public static TheoryData<int> ConvertCases() => Indexes("convert_field");

    private static TheoryData<int> Indexes(params string[] functions)
    {
        var data = new TheoryData<int>();
        var count = Cases(functions).Count;
        for (var i = 0; i < count; i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RStripCases))]
    public void RStrip(int i)
    {
        var c = Cases("rstrip")[i];
        Assert.Equal(c.GetProperty("expected").GetString(), PyText.RStripPunctuation(c.GetProperty("input").GetString()!));
    }

    [Theory]
    [MemberData(nameof(StripInternalCases))]
    public void StripInternal(int i)
    {
        var c = Cases("strip_internal")[i];
        Assert.Equal(c.GetProperty("expected").GetString(), PyText.StripInternal(c.GetProperty("input").GetString()!));
    }

    [Theory]
    [MemberData(nameof(SplitCases))]
    public void SplitReplacement(int i)
    {
        var c = Cases("split_replacement")[i];
        var expected = c.GetProperty("expected").EnumerateArray().Select(x => x.GetString()!).ToArray();
        var (name, op, replacement) = TemplateParser.SplitReplacement(c.GetProperty("input").GetString()!);
        Assert.Equal(expected, new[] { name, op, replacement });
    }

    [Theory]
    [MemberData(nameof(StrictCases))]
    public void IsStrict(int i)
    {
        var c = Cases("is_strict")[i];
        Assert.Equal(c.GetProperty("expected").GetBoolean(), FileNameSanitizer.IsStrict(RenameVectorTests.Platform(c.GetProperty("input").GetString()!)));
    }

    [Theory]
    [MemberData(nameof(ReplacementCases))]
    public void HandleReplacements(int i)
    {
        var c = Cases("handle_replacements(format_value)", "handle_replacements(literal_text)")[i];
        var table = c.GetProperty("function").GetString()!.Contains("literal", StringComparison.Ordinal) ? Replacements.Default.LiteralText : Replacements.Default.FormatValue;
        var strict = FileNameSanitizer.IsStrict(RenameVectorTests.Platform(c.GetProperty("platform").GetString()!));
        Assert.Equal(c.GetProperty("expected").GetString(), TemplateRenderer.ApplyReplacements(c.GetProperty("input").GetString()!, table, strict));
    }

    [Theory]
    [MemberData(nameof(ConvertCases))]
    public void ConvertField(int i)
    {
        var c = Cases("convert_field")[i];
        var input = c.GetProperty("input");
        var type = c.GetProperty("input_type").GetString();
        if (type == "tuple")
        {
            return; // Python tuple repr "('T', 'U')" has no .NET counterpart (records are scalar values here)
        }

        object? value = input.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => input.GetString(),
            JsonValueKind.Array when type == "set" => new ComicBaeqqer.Core.Metadata.OrderedStringSet(input.EnumerateArray().Select(x => x.GetString()!)),
            JsonValueKind.Array => input.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? (object)x.GetInt32() : x.GetString()!).ToList(),
            _ => throw new InvalidOperationException(),
        };
        var conversion = c.GetProperty("conversion").ValueKind == JsonValueKind.Null ? null : c.GetProperty("conversion").GetString();
        Assert.Equal(c.GetProperty("expected").GetString(), PyFormatText(TemplateConversions.Convert(value, conversion)));
    }

    private static string PyFormatText(object? o) => PyFormat.Str(o);
}
