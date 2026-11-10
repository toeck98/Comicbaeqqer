using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>Template errors carry a stable code (plan 15): the UI translates the code, the message stays English.</summary>
public sealed class TemplateErrorCodeTests
{
    private static readonly TemplateRenderOptions ValueMode = new() { Mode = TemplateMode.Value };

    private static TemplateException Fail(string template)
    {
        var values = new TemplateValues().Set("series", "Batman").Set("year", 2007);
        return Assert.Throws<TemplateException>(() => TemplateEngine.Render(TemplateEngine.Parse(template), values, ValueMode));
    }

    [Theory]
    [InlineData("{series", TemplateErrorCode.MissingCloseBrace)]
    [InlineData("{", TemplateErrorCode.SingleOpenBrace)]
    [InlineData("a}", TemplateErrorCode.SingleCloseBrace)]
    [InlineData("{ser{ies}}", TemplateErrorCode.UnexpectedOpenBrace)]
    [InlineData("{series!}", TemplateErrorCode.MissingConversion)]
    [InlineData("{series!", TemplateErrorCode.MissingCloseBrace)]
    [InlineData("{series!ux}", TemplateErrorCode.MissingColonAfterConversion)]
    [InlineData("{1}", TemplateErrorCode.NumericFieldName)]
    [InlineData("{nosuchfield}", TemplateErrorCode.UnknownField)]
    [InlineData("{series!y}", TemplateErrorCode.UnknownConversion)]
    [InlineData("{year:Q}", TemplateErrorCode.InvalidFormat)]
    public void ErrorsHaveTheExpectedCode(string template, TemplateErrorCode expected)
    {
        var error = Fail(template);

        Assert.Equal(expected, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void UnknownFieldAndConversionCarryTheirDetail()
    {
        Assert.Equal("nosuchfield", Fail("x {nosuchfield}").Argument);
        Assert.Equal("y", Fail("{series!y}").Argument);
        Assert.Equal(2, Fail("x {nosuchfield}").Position);
    }

    [Fact]
    public void ErrorInfoKeepsCodePositionAndEnglishMessage()
    {
        var error = Fail("ab{");

        var info = TemplateErrorInfo.From(error);

        Assert.Equal(TemplateErrorCode.SingleOpenBrace, info.Code);
        Assert.Equal(error.Message, info.Message);
        Assert.Equal(error.Message, info.ToString());
        Assert.Equal(2, info.Position);
    }

    [Fact]
    public void PlainExceptionsKeepTheOtherCode()
    {
        Assert.Equal(TemplateErrorCode.Other, new TemplateException("x").Code);
    }
}
