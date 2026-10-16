using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Components.Settings;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Pure logic of the settings page (spec 09 §11, vectors gui-dialogs-publisher-filter / gui-dialogs-parser-report-labels).</summary>
public class SettingsLogicTests
{
    private static IFileRenamer RealRenamer() => new FileRenamer(new MetadataTemplateFormatter(), Substitute.For<IFileAccessPolicy>());

    [Fact]
    public void PublisherFilterVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-publisher-filter.json");
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var text = item.GetProperty("textareaText").GetString();
            Assert.Equal(item.GetProperty("savedList").EnumerateArray().Select(e => e.GetString()), PublisherFilterText.Split(text));
            Assert.Equal(item.GetProperty("afterLoadParseFilter").EnumerateArray().Select(e => e.GetString()), PublisherFilterText.Parse(text));
        }
    }

    [Fact]
    public void PublisherFilterHandlesWindowsLineBreaks()
    {
        // GD-35: the browser sends \r\n; one publisher per line.
        Assert.Equal(["Panini Comics", "Abril"], PublisherFilterText.Split("Panini Comics\r\nAbril\r\n"));
        Assert.Equal(["Panini, Abril"], PublisherFilterText.Split("Panini, Abril"));
        Assert.Equal("A\nB", PublisherFilterText.ToText(["A", "B"]));
    }

    [Fact]
    public void ParserReportKeysAndLabelsMatchVector()
    {
        using var doc = TestData.ReadJson("gui-dialogs-parser-report-labels.json");
        var expected = doc.RootElement.EnumerateArray().Select(e => (e.GetProperty("key").GetString()!, e.GetProperty("label").GetString()!)).ToList();
        Assert.Equal(expected.Count, FilenameParserReport.Keys.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Item1, FilenameParserReport.Keys[i].Key);
            // The vector stores labels like "IssueCount"; the report shows them as Title Case words.
            Assert.Equal(expected[i].Item2.Replace(" ", ""), FilenameParserReport.Keys[i].Label.Replace(" ", ""), ignoreCase: false);
        }
    }

    [Fact]
    public void ParserReportFormatsLikeTheOriginal()
    {
        var info = new FilenameInfo { Series = "Batman", Issue = "1", Year = "2020", C2C = true };
        var lines = FilenameParserReport.Build(info);
        Assert.Equal(15, lines.Count);
        Assert.Equal("Series: Batman", lines[0]);
        Assert.Equal("Issue Count: ", lines[2]);
        Assert.Equal("Annual: False", lines[12]);
        Assert.Equal("C2C: True", lines[13]);
        Assert.Equal("Fcbd: False", lines[14]);
    }

    [Fact]
    public void ProtofoliusImpliesAllowLetterAndOnlyMoveImpliesMoveOnLoad()
    {
        // GD-41: the dependency rules also hold for loaded values.
        var settings = new AppSettings();
        settings.FilenameParsing.ProtofoliusIssueNumberScheme = true;
        settings.FileRename.OnlyMove = true;
        SettingsDependencies.Apply(settings);
        Assert.True(settings.FilenameParsing.AllowIssueStartWithLetter);
        Assert.True(settings.FileRename.Move);
    }

    [Fact]
    public void ResetKeepsInternalStateAndClearsKeys()
    {
        // GD-38/GD-39: user-facing groups are reset (API key too); internal state and quick tag settings stay.
        var settings = new AppSettings();
        settings.General.PromptOnSave = false;
        settings.Sources.ComicVine.ApiKey = "secret";
        settings.Sources.ComicVine.ApiUrl = "https://example.org/api/";
        settings.FileRename.Template = "{series}";
        settings.AutoTag.PublisherFilter = ["X"];
        settings.AutoTag.AssumeIssueOne = true;
        settings.Ui.LastOpenedFolder = "Comics/Marvel";
        settings.Ui.ShowDisclaimer = false;
        settings.QuickTag.Max = 3;

        var reset = SettingsDependencies.ResetUserFacing(settings);

        Assert.True(reset.General.PromptOnSave);
        Assert.Null(reset.Sources.ComicVine.ApiKey);
        Assert.Null(reset.Sources.ComicVine.ApiUrl);
        Assert.Equal(new AppSettings().FileRename.Template, reset.FileRename.Template);
        Assert.Equal(new AppSettings().AutoTag.PublisherFilter, reset.AutoTag.PublisherFilter);
        Assert.True(reset.AutoTag.AssumeIssueOne);
        Assert.Equal("Comics/Marvel", reset.Ui.LastOpenedFolder);
        Assert.False(reset.Ui.ShowDisclaimer);
        Assert.Equal(3, reset.QuickTag.Max);
        Assert.NotSame(settings, reset);
        Assert.Equal("secret", settings.Sources.ComicVine.ApiKey); // the original object is untouched
    }

    [Theory]
    [InlineData("Value 150 is out of range (0..100).", "Der Wert 150 liegt außerhalb des erlaubten Bereichs (0 bis 100).")]
    [InlineData("The template must not be empty.", "Die Vorlage darf nicht leer sein.")]
    [InlineData("The template name 'A' is used twice.", "Der Vorlagenname „A“ wird doppelt verwendet.")]
    [InlineData("The template name must not be empty.", "Der Vorlagenname darf nicht leer sein.")]
    [InlineData("The metadata source 'foo' is not registered.", "Die Metadatenquelle „foo“ ist nicht verfügbar.")]
    [InlineData("A metadata source must be selected.", "Es muss eine Metadatenquelle ausgewählt sein.")]
    [InlineData("The target folder must not contain '..'.", "Der Zielordner darf kein „..“ enthalten.")]
    [InlineData("The target folder is not allowed: outside the roots.", "Der Zielordner ist nicht erlaubt: outside the roots")]
    [InlineData("The URL must not be empty.", "Die Adresse darf nicht leer sein.")]
    [InlineData("The value must be an absolute http(s) URL.", "Der Wert muss eine absolute http(s)-Adresse sein.")]
    [InlineData("The settings could not be validated: boom", "Die Einstellungen konnten nicht geprüft werden: boom")]
    [InlineData("Unknown template field {x}", "Unknown template field {x}")]
    public void ValidationMessagesAreTranslated(string english, string german) => Assert.Equal(german, SettingsValidationText.Translate(english));

    [Fact]
    public void ValidationErrorForPath()
    {
        var result = new SettingsValidationResult(new Dictionary<string, string> { ["FileRename.Template"] = "The template must not be empty." });
        Assert.Equal("Die Vorlage darf nicht leer sein.", SettingsValidationText.ErrorFor(result, "FileRename.Template"));
        Assert.Null(SettingsValidationText.ErrorFor(result, "FileRename.Dir"));
        Assert.Null(SettingsValidationText.ErrorFor(null, "FileRename.Template"));
        Assert.Single(SettingsValidationText.All(result));
        Assert.Empty(SettingsValidationText.All(null));
    }

    [Fact]
    public void RenamePreviewUsesACopyAndAlwaysCbz()
    {
        // GD-36: the sample record is never modified (issue stays "1", not "001"); GD-42: the text is returned raw (Blazor encodes it).
        var renamer = RealRenamer();
        var metadata = RenameSettingsPreview.Sample();
        var settings = new FileRenameSettings { Template = "{series} #{issue}", IssueNumberPadding = 3 };
        var result = RenameSettingsPreview.Build(renamer, settings, metadata);

        Assert.Null(result.Error);
        Assert.Equal("Cory Doctorow's Futuristic Tales of the Here and Now #001.cbz", result.Name);
        Assert.Equal("1", metadata.Issue);
    }

    [Fact]
    public void RenamePreviewDoesNotEncodeAndUsesStrictPlatform()
    {
        var renamer = RealRenamer();
        var md = new GenericMetadata { Series = "<b>X</b>: Y", Issue = "2" };
        var plain = RenameSettingsPreview.Build(renamer, new FileRenameSettings { Template = "{series}" }, md);
        Assert.DoesNotContain("&lt;", plain.Name, StringComparison.Ordinal);

        var strict = RenameSettingsPreview.Build(renamer, new FileRenameSettings { Template = "{series}", StrictFilenames = true }, md);
        Assert.DoesNotContain("<", strict.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamePreviewReportsErrorsInsteadOfThrowing()
    {
        var renamer = Substitute.For<IFileRenamer>();
        renamer.DetermineName(Arg.Any<GenericMetadata>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<FileRenamerOptions>()).Returns(_ => throw new FormatException("bad template"));
        var result = RenameSettingsPreview.Build(renamer, new FileRenameSettings());
        Assert.Null(result.Name);
        Assert.Equal("bad template", result.Error);
    }

    [Theory]
    [InlineData(false, false, "", "")]
    [InlineData(true, false, "", "<Ordner des Archivs>")]
    [InlineData(true, false, "Neu\\Ordner", "<Ordner des Archivs>/Neu/Ordner")]
    [InlineData(false, true, "X", "<Ordner des Archivs>/X")]
    public void DirectoryLabel(bool move, bool onlyMove, string dir, string expected) =>
        Assert.Equal(expected, RenameSettingsPreview.DirectoryLabel(new FileRenameSettings { Move = move, OnlyMove = onlyMove, Dir = dir }));

    [Fact]
    public void SevenZipSummaryNamesSupportedAndUnsupportedFormats()
    {
        var status = new SevenZipStatus(true, @"C:\7z\7z.exe", "24.08", SevenZipVariant.Official, null, DateTimeOffset.UtcNow) { Formats = new HashSet<string> { "7z", "zip", "tar" } };
        Assert.Equal("7-Zip 24.08 – kann: 7z, ZIP, TAR – kann nicht: RAR", SevenZipStatusText.Summary(status));
        Assert.Equal(["7z", "ZIP", "TAR"], SevenZipStatusText.Supported(status));
        Assert.Equal(["RAR"], SevenZipStatusText.Unsupported(status));
        Assert.True(SevenZipStatusText.CanWriteSevenZip(status));

        var rar = status with { Version = null } with { Formats = new HashSet<string> { "7z", "zip", "tar", "rar" } };
        Assert.Equal("7-Zip – kann: 7z, ZIP, TAR, RAR", SevenZipStatusText.Summary(rar));

        var none = new SevenZipStatus(false, "", null, SevenZipVariant.None, "nicht gefunden", DateTimeOffset.UtcNow);
        Assert.Equal("7-Zip nicht verfügbar – nicht gefunden", SevenZipStatusText.Summary(none));
        Assert.Empty(SevenZipStatusText.Supported(none));
        Assert.Equal(4, SevenZipStatusText.Unsupported(none).Count);
        Assert.False(SevenZipStatusText.CanWriteSevenZip(none));
        Assert.Equal("p7zip", SevenZipStatusText.Variant(SevenZipVariant.P7Zip));
    }

    [Fact]
    public void TemplateHelpDocumentsOnlyKnownVariablesWithCorrectedNames()
    {
        // GD-44: every documented variable exists in the renamer; {tag_origin} is replaced by {data_origin}.
        var all = TemplateHelpContent.Variables.Concat(TemplateHelpContent.Computed).ToList();
        foreach (var variable in all)
        {
            var name = variable.Name;
            Assert.True(name.StartsWith("credit_", StringComparison.Ordinal) || TemplateEngine.KnownFieldNames.Contains(name), $"{{{name}}} is not a known template variable");
        }

        Assert.Contains(all, v => v.Name == "data_origin");
        Assert.DoesNotContain(all, v => v.Name == "tag_origin");
        Assert.Equal(all.Count, all.Select(v => v.Name).Distinct().Count());
        Assert.Contains("Spider-Geddon #1 - New Players; Check In", TemplateHelpContent.ToPlainText(), StringComparison.Ordinal);
    }
}
