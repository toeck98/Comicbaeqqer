#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>German texts of template errors (plan 15): the parser reports a code, the UI translates it.</summary>
public sealed class TemplateErrorTextTests
{
    [Theory]
    [InlineData(TemplateErrorCode.SingleOpenBrace, null, null, "Einzelne öffnende Klammer")]
    [InlineData(TemplateErrorCode.MissingCloseBrace, null, null, "schließende Klammer „}“ fehlt")]
    [InlineData(TemplateErrorCode.SingleCloseBrace, null, null, "Einzelne schließende Klammer")]
    [InlineData(TemplateErrorCode.UnexpectedOpenBrace, null, null, "Unerwartete Klammer")]
    [InlineData(TemplateErrorCode.MissingConversion, null, null, "fehlt die Umwandlung")]
    [InlineData(TemplateErrorCode.MissingColonAfterConversion, null, null, "muss „:“ oder „}“ folgen")]
    [InlineData(TemplateErrorCode.NumericFieldName, null, null, "Zahl ist als Feldname nicht erlaubt")]
    [InlineData(TemplateErrorCode.RecursionTooDeep, null, null, "zu tief verschachtelt")]
    [InlineData(TemplateErrorCode.UnknownField, "nosuch", null, "Unbekanntes Feld „{nosuch}“")]
    [InlineData(TemplateErrorCode.CannotResolveField, "series.x", null, "Das Feld „series.x“ kann nicht aufgelöst werden")]
    [InlineData(TemplateErrorCode.UnknownConversion, "y", null, "Unbekannte Umwandlung „y“")]
    [InlineData(TemplateErrorCode.InvalidFormat, "Unknown format code 'Q'", null, "Ungültige Formatangabe")]
    [InlineData(TemplateErrorCode.Other, null, null, "Die Vorlage ist fehlerhaft")]
    public void EveryCodeHasAGermanText(TemplateErrorCode code, string? argument, int? position, string expected)
    {
        var text = TemplateErrorText.German(new TemplateErrorInfo(code, "english detail", position, argument));

        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    [Fact]
    public void KnownCodesDoNotShowTheEnglishMessage()
    {
        var text = TemplateErrorText.German(new TemplateErrorInfo(TemplateErrorCode.SingleOpenBrace, "Single '{' encountered in format string", 3));

        Assert.DoesNotContain("encountered", text, StringComparison.Ordinal);
        Assert.EndsWith("(an Zeichen 4)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryDefinedCodeIsTranslated()
    {
        foreach (var code in Enum.GetValues<TemplateErrorCode>())
        {
            var text = TemplateErrorText.German(new TemplateErrorInfo(code, "english detail", null, "arg"));
            Assert.False(string.IsNullOrWhiteSpace(text), code.ToString());
            if (code != TemplateErrorCode.Other && code != TemplateErrorCode.InvalidFormat)
            {
                Assert.DoesNotContain("english detail", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void TheRealParserErrorsAreTranslated()
    {
        var error = Assert.Throws<TemplateException>(() => TemplateEngine.Parse("{series"));

        Assert.Contains("fehlt vor dem Ende", TemplateErrorText.German(TemplateErrorInfo.From(error)), StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutADetailTheMessageIsShownUnchanged()
    {
        Assert.Equal("unclosed brace", TemplateErrorText.German(null, "unclosed brace"));
        Assert.Equal("", TemplateErrorText.German(null, null));
    }
}

/// <summary>The rename dialog shows template errors in German (plan 15).</summary>
public sealed class RenameDialogTemplateErrorTests : DialogTestBase
{
    private readonly IRenameOperation _rename = Substitute.For<IRenameOperation>();

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_rename);
    }

    [Fact]
    public async Task ATemplateErrorOfTheParserIsShownInGerman()
    {
        var detail = new TemplateErrorInfo(TemplateErrorCode.UnknownField, "Unknown field '{nosuch}'", 2, "nosuch");
        _rename.PreviewAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<RenameBatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(new RenamePreview([], detail.Message) { TemplateErrorDetail = detail });
        var dialogs = Services.GetRequiredService<IDialogService>();

        _ = await dialogs.ShowAsync<ComicBaeqqer.Web.Components.Dialogs.RenamePreviewDialog>("Umbenennen", new DialogParameters { ["Request"] = new RenamePreviewRequest(["/x/a.cbz"]) });

        WaitFor("rename-template-error");
        var text = El("rename-template-error").TextContent;
        Assert.Contains("Unbekanntes Feld „{nosuch}“", text, StringComparison.Ordinal);
        Assert.Contains("(an Zeichen 3)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Unknown field", text, StringComparison.Ordinal);
    }
}
