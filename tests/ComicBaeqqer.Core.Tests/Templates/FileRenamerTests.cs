using System.Text;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Core.Tests.FileSystem;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>MetadataTemplateFormatter, FileNameSanitizer, FileRenamer.DetermineName/ResolveTarget (R-3, R-4, R-6, R-8, R-9, R-10, KI-REQ-07).</summary>
public sealed class FileRenamerTests
{
    private static readonly MetadataTemplateFormatter Formatter = new();

    private static GenericMetadata Md(Action<GenericMetadata>? configure = null)
    {
        var md = new GenericMetadata { Series = "Batman", Issue = "1", Title = "Who Am I?", Year = 2007, Month = 10, Day = 1, Volume = 2 };
        configure?.Invoke(md);
        return md;
    }

    private static FileRenamerOptions Opt(string template, RenamePlatform platform = RenamePlatform.Linux) =>
        new() { Template = template, Platform = platform };

    private static FileRenamer Renamer(TempRoot? root = null) => new(Formatter, root?.Policy ?? Substitute.For<ComicBaeqqer.Core.FileSystem.IFileAccessPolicy>());

    // ---- sanitizer ----

    [Theory]
    [InlineData("a/b", RenamePlatform.Linux, "ab")]
    [InlineData("a:b*c?d\"e<f>g|h\\i", RenamePlatform.Linux, "a:b*c?d\"e<f>g|h\\i")]
    [InlineData("a:b*c?d\"e<f>g|h\\i", RenamePlatform.Universal, "abcdefghi")]
    [InlineData("a:b*c?d\"e<f>g|h\\i", RenamePlatform.Windows, "abcdefghi")]
    [InlineData("a\u0001b\tc", RenamePlatform.Linux, "abc")]
    [InlineData("CON", RenamePlatform.Universal, "CON_")]
    [InlineData("con", RenamePlatform.Windows, "con_")]
    [InlineData("NUL.txt", RenamePlatform.Universal, "NUL.txt_")]
    [InlineData("COM1", RenamePlatform.Universal, "COM1_")]
    [InlineData("LPT²", RenamePlatform.Universal, "LPT²_")]
    [InlineData("COM10", RenamePlatform.Universal, "COM10")]
    [InlineData("CON", RenamePlatform.Linux, "CON")]
    [InlineData("name. ", RenamePlatform.Universal, "name")]
    [InlineData("  name.", RenamePlatform.Universal, "name")]
    [InlineData("name.", RenamePlatform.Linux, "name.")]
    [InlineData(".", RenamePlatform.Universal, ".")]
    [InlineData("..", RenamePlatform.Linux, "..")]
    [InlineData("", RenamePlatform.Universal, "")]
    [InlineData("  keep  inner", RenamePlatform.Universal, "  keep  inner")]
    [InlineData("a:b", RenamePlatform.MacOS, "a:b")]
    public void Sanitize(string input, RenamePlatform platform, string expected) => Assert.Equal(expected, FileNameSanitizer.Sanitize(input, platform));

    [Fact]
    public void AutoFollowsTheServerOs() => Assert.Equal(OperatingSystem.IsWindows(), FileNameSanitizer.IsStrict(RenamePlatform.Auto));

    // ---- formatter ----

    [Fact]
    public void PreviousFieldValuesAreNeverCleaned_R6()
    {
        // Python stripped the "?" of the value because the next field was empty.
        Assert.Equal("Who Am I next", Formatter.Render("{title}{price} next", Md(), Opt("", RenamePlatform.Universal)).Text); // "?" removed by the sanitiser only
        Assert.Equal("Who Am I? next", Formatter.Render("{title}{price} next", Md(), Opt("", RenamePlatform.Linux)).Text);
        // literal text is still cleaned
        Assert.Equal("Batman", Formatter.Render("{series} - {price}", Md(), Opt("")).Text);
        Assert.Equal("Batman 2007", Formatter.Render("{series} ({price}) {year}", Md(), Opt("")).Text);
        Assert.Equal("Batman (2007)", Formatter.Render("{series} ({year})", Md(), Opt("")).Text);
    }

    [Fact]
    public void PathSeparatorsOnlySplitLiteralText_R10()
    {
        var text = Formatter.Render("{date:%Y/%m}/{series}", Md(), Opt("")).Text;
        Assert.Equal("2007-10/Batman", text);
        Assert.Equal("a/b/c", Formatter.Render("a\\b/c", Md(), Opt("")).Text);
        Assert.Equal("a/b", Formatter.Render("/a//b/", Md(), Opt("")).Text);
        Assert.Equal("b", Formatter.Render("./b", Md(), Opt("")).Text);
        Assert.Equal("", Formatter.Render("", Md(), Opt("")).Text);
    }

    [Fact]
    public void WarningsAreDistinctAcrossComponents_R9()
    {
        var md = Md(m => m.AddCredit("W", "Writer"));
        var result = Formatter.Render("{writer}/{writer}/{writer}", md, Opt(""));
        Assert.Equal(["Please use {credit_writer} instead of {writer}"], result.Warnings);
        var list = Formatter.Render("{title[0]}/{country[0]}", md, Opt(""));
        Assert.Single(list.Warnings);
    }

    [Fact]
    public void RenderingTwiceGivesTheSameResultAndLeavesMetadataAlone_R1()
    {
        var md = Md();
        var first = Formatter.Render("{series} #{issue}", md, new FileRenamerOptions { Template = "", Platform = RenamePlatform.Linux });
        var second = Formatter.Render("{series} #{issue}", md, new FileRenamerOptions { Template = "", Platform = RenamePlatform.Linux });
        Assert.Equal("Batman #001", first.Text);
        Assert.Equal(first.Text, second.Text);
        Assert.Equal("1", md.Issue);
    }

    [Fact]
    public void SyntaxErrorsAreTemplateExceptions()
    {
        Assert.Throws<TemplateException>(() => Formatter.Render("{series", Md(), Opt("")));
        Assert.Throws<TemplateException>(() => Formatter.Render("{1}", Md(), Opt("")));
        Assert.Throws<TemplateException>(() => Formatter.Render("{series!x}", Md(), Opt("")));
        Assert.Throws<TemplateException>(() => Formatter.Render("{series:d}", Md(), Opt("")));
    }

    [Theory]
    [InlineData("{series} #{issue} ({year})")]
    [InlineData("{publisher}/{series}/{series} v{volume:02} #{issue} (of {issue_count}) ({year})")]
    [InlineData("{comments} {tag_origin} {credit_writer} {credit_Cover Artist} {writer!u} {date:%Y} {story_arcs!0}")]
    [InlineData("{series-Unknown} {title+ - }{title}")]
    [InlineData("{{literal}} {series}")]
    [InlineData("")]
    public void ValidateAcceptsGoodTemplates(string template) => Assert.Empty(Formatter.Validate(template));

    [Theory]
    [InlineData("{series", "expected '}'")]
    [InlineData("{series}}", "Single '}'")]
    [InlineData("{1}", "number")]
    [InlineData("{serie}", "Unknown field '{serie}'")]
    [InlineData("{series!x}", "Unknown conversion specifier x")]
    [InlineData("{series:d}", "Unknown format code")]
    [InlineData("{series} {nope:>{alsonope}}", "Unknown field")]
    public void ValidateReportsErrorsWithPositions(string template, string fragment)
    {
        var errors = Formatter.Validate(template);
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Contains(fragment, StringComparison.Ordinal));
    }

    // ---- DetermineName ----

    [Fact]
    public void DetermineNameBasics()
    {
        var r = Renamer();
        var name = r.DetermineName(Md(), "orig.cbz", ".cbz", Opt("{series} #{issue} ({year})"));
        Assert.Equal("Batman #001 (2007).cbz", name.RelativePath);
        Assert.Equal("Batman.cbr", r.DetermineName(Md(), "x", ".cbr", Opt("{series}")).RelativePath);
        Assert.Equal("Batman", r.DetermineName(Md(), "x", "", Opt("{series}")).RelativePath);
    }

    [Fact]
    public void MoveKeepsDirectoriesAndMoveOnlyKeepsTheOriginalStem()
    {
        var r = Renamer();
        var md = Md(m => m.Publisher = "DC");
        Assert.Equal("Batman.cbz", r.DetermineName(md, "o.cbz", ".cbz", Opt("{publisher}/{series}")).RelativePath);
        var move = new FileRenamerOptions { Template = "{publisher}/{series}/{issue}", Platform = RenamePlatform.Linux, Move = true };
        Assert.Equal("DC/Batman/001.cbz", r.DetermineName(md, "o.cbz", ".cbz", move).RelativePath);
        var moveOnly = move with { MoveOnly = true };
        Assert.Equal("DC/Batman/001/My File.v2.cbz", r.DetermineName(md, "My File.v2.cbz", ".cbz", moveOnly).RelativePath);
        Assert.Equal("DC/Batman/001/.hidden.cbz", r.DetermineName(md, ".hidden", ".cbz", moveOnly).RelativePath);
    }

    [Fact]
    public void EmptyComponentsFollowPythonJoinSemantics()
    {
        var r = Renamer();
        var move = new FileRenamerOptions { Template = "{publisher}/{series}", Platform = RenamePlatform.Linux, Move = true };
        Assert.Equal("Batman.cbz", r.DetermineName(Md(), "o.cbz", ".cbz", move).RelativePath);
        var emptyLast = move with { Template = "{series}/{publisher}" };
        Assert.Equal("Batman/.cbz", r.DetermineName(Md(), "o.cbz", ".cbz", emptyLast).RelativePath);
        Assert.Equal(".cbz", r.DetermineName(Md(), "o.cbz", ".cbz", Opt("{publisher}")).RelativePath);
    }

    [Fact]
    public void BackslashesInValuesNeverBecomePathSeparators()
    {
        var md = Md(m => m.Series = "AC\\DC");
        var name = Renamer().DetermineName(md, "o.cbz", ".cbz", new FileRenamerOptions { Template = "{series}", Platform = RenamePlatform.Linux, SmartCleanup = false });
        Assert.Equal("AC-DC.cbz", name.RelativePath);
    }

    [Fact]
    public void TemplateErrorsPropagateAsTemplateException()
    {
        Assert.Throws<TemplateException>(() => Renamer().DetermineName(Md(), "o.cbz", ".cbz", Opt("{series")));
    }

    // ---- length budget R-8 ----

    [Fact]
    public void LongNamesFitInto255BytesIncludingTheExtensionOnPosix()
    {
        var md = Md(m => m.Title = new string('ä', 300));
        var name = Renamer().DetermineName(md, "o.cbz", ".cbz", Opt("{title}", RenamePlatform.Linux)).RelativePath;
        Assert.True(Encoding.UTF8.GetByteCount(name) <= 255);
        Assert.EndsWith(".cbz", name, StringComparison.Ordinal);
        Assert.Equal((255 - 4) / 2, name.Length - 4);
    }

    [Fact]
    public void LongNamesCountUtf16UnitsOnWindowsRules()
    {
        var md = Md(m => m.Title = new string('ä', 300));
        var name = Renamer().DetermineName(md, "o.cbz", ".cbz", Opt("{title}", RenamePlatform.Windows)).RelativePath;
        Assert.Equal(255, name.Length);
    }

    [Fact]
    public void TruncationKeepsGraphemesTogether()
    {
        var family = "\U0001F468‍\U0001F469‍\U0001F467";
        var md = Md(m => m.Title = new string('a', 230) + family + family);
        var stem = Renamer().DetermineName(md, "o.cbz", ".cbz", Opt("{title}", RenamePlatform.Linux)).RelativePath[..^4];
        Assert.Equal(new string('a', 230) + family, stem); // 230 + 18 = 248 <= 251, the second family would exceed
    }

    [Fact]
    public void TruncationDoesNotLeaveTrailingSpacesOrPeriodsOnStrictPlatforms()
    {
        var md = Md(m => m.Title = new string('a', 249) + ". b");
        var stem = Renamer().DetermineName(md, "o.cbz", ".cbz", Opt("{title}", RenamePlatform.Universal)).RelativePath[..^4];
        Assert.Equal(new string('a', 249), stem);
    }

    [Fact]
    public void DirectoriesAndTheOriginalStemAreBudgetedToo()
    {
        var md = Md(m => m.Publisher = new string('p', 300));
        var move = new FileRenamerOptions { Template = "{publisher}/{series}", Platform = RenamePlatform.Linux, Move = true };
        var parts = Renamer().DetermineName(md, "o.cbz", ".cbz", move).RelativePath.Split('/');
        Assert.Equal(255, parts[0].Length);
        var moveOnly = move with { MoveOnly = true };
        var longOriginal = new string('o', 400) + ".cbz";
        var only = Renamer().DetermineName(md, longOriginal, ".cbz", moveOnly).RelativePath.Split('/');
        Assert.Equal(255, only[^1].Length);
    }

    [Fact]
    public void ShortNamesAreNotTouched()
    {
        var name = Renamer().DetermineName(Md(), "o.cbz", ".cbz", Opt("{title}", RenamePlatform.Linux)).RelativePath;
        Assert.Equal("Who Am I?.cbz", name);
    }

    // ---- ResolveTarget ----

    [Fact]
    public void ResolveTargetInSameFolderAndUnchanged()
    {
        using var root = NewRoot();
        var source = root.Touch("a/Batman #001.cbz");
        var r = Renamer(root);
        var same = r.ResolveTarget(source, new RenameNameResult("Batman #001.cbz", []), null, false);
        Assert.Null(same.Error);
        Assert.True(same.Unchanged);
        Assert.False(same.CaseOnly);
        Assert.False(same.Conflict);
        Assert.Equal(source, same.TargetPath);

        var other = r.ResolveTarget(source, new RenameNameResult("New.cbz", ["w"]), null, false);
        Assert.Null(other.Error);
        Assert.False(other.Unchanged);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(source)!, "New.cbz"), other.TargetPath);
        Assert.Equal(["w"], other.Warnings);
    }

    [Fact]
    public void ResolveTargetDetectsConflicts()
    {
        using var root = NewRoot();
        var source = root.Touch("a/one.cbz");
        root.Touch("a/two.cbz");
        var target = Renamer(root).ResolveTarget(source, new RenameNameResult("two.cbz", []), null, false);
        Assert.True(target.Conflict);
        Assert.Null(target.Error);
    }

    [Fact]
    public void ResolveTargetFlagsCaseOnlyRenames()
    {
        using var root = NewRoot();
        var source = root.Touch("a/batman.cbz");
        var target = Renamer(root).ResolveTarget(source, new RenameNameResult("Batman.cbz", []), null, false);
        Assert.Null(target.Error);
        Assert.True(target.CaseOnly);
        Assert.False(target.Unchanged);
        Assert.False(target.Conflict); // the "existing" target is the source itself on case-insensitive file systems
    }

    [Fact]
    public void RelativeRenameDirectoryIsResolvedAgainstTheArchiveFolder_R3()
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var r = Renamer(root);
        var sub = r.ResolveTarget(source, new RenameNameResult("x.cbz", []), "sorted", true);
        Assert.Equal(root.P("a/sorted/x.cbz"), sub.TargetPath);
        foreach (var empty in new[] { "", "   ", null })
        {
            var t = r.ResolveTarget(source, new RenameNameResult("y.cbz", []), empty, true);
            Assert.Equal(root.P("a/y.cbz"), t.TargetPath);
        }

        var absolute = r.ResolveTarget(source, new RenameNameResult("y.cbz", []), root.P("b"), true);
        Assert.Equal(root.P("b/y.cbz"), absolute.TargetPath);
        var ignored = r.ResolveTarget(source, new RenameNameResult("y.cbz", []), "sorted", false);
        Assert.Equal(root.P("a/y.cbz"), ignored.TargetPath);
    }

    [Fact]
    public void ResolveTargetKeepsSubDirectoriesFromTheTemplate()
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult("DC/Batman/x.cbz", []), null, true);
        Assert.Null(t.Error);
        Assert.Equal(root.P("a/DC/Batman/x.cbz"), t.TargetPath);
    }

    [Theory]
    [InlineData("../x.cbz")]
    [InlineData("a/../../x.cbz")]
    [InlineData("a/./x.cbz")]
    [InlineData("../")]
    [InlineData("./x.cbz")]
    public void DotComponentsAreRejected_R4(string relative)
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult(relative, []), null, true);
        Assert.NotNull(t.Error);
        Assert.Null(t.TargetPath);
    }

    [Fact]
    public void SeriesNamedDotDotCannotLeaveTheFolder_R4()
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var renamer = Renamer(root);
        var name = renamer.DetermineName(Md(m => m.Series = ".."), "x.cbz", ".cbz", new FileRenamerOptions { Template = "{series}/{issue}", Platform = RenamePlatform.Universal, Move = true });
        Assert.Equal("../001.cbz", name.RelativePath);
        Assert.NotNull(renamer.ResolveTarget(source, name, null, true).Error);
    }

    [Fact]
    public void DestinationOutsideTheRootsIsAnError_KIREQ07()
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var r = Renamer(root);
        var outside = r.ResolveTarget(source, new RenameNameResult("x.cbz", []), root.Outside, true);
        Assert.Equal("Destination outside allowed folders", outside.Error);
        Assert.Null(outside.TargetPath);
        var escaped = r.ResolveTarget(source, new RenameNameResult("x.cbz", []), "../../outside", true);
        Assert.Equal("Destination outside allowed folders", escaped.Error);
    }

    [Theory]
    [InlineData(".cbz")]
    [InlineData("dir/.cbz")]
    [InlineData("")]
    [InlineData("dir/")]
    [InlineData("   .cbz")]
    public void EmptyFileNamesAreErrors(string relative)
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult(relative, []), null, true);
        Assert.NotNull(t.Error);
    }

    [Fact]
    public void OverlongComponentsAreErrorsAndNeverThrow()
    {
        using var root = NewRoot();
        var source = root.Touch("a/x.cbz");
        var t = Renamer(root).ResolveTarget(source, new RenameNameResult(new string('x', 300) + ".cbz", []), null, false);
        Assert.Contains("too long", t.Error);
        Assert.NotNull(Renamer(root).ResolveTarget("", new RenameNameResult("x.cbz", []), null, false).Error);
        Assert.NotNull(Renamer(root).ResolveTarget(source, new RenameNameResult("a\0b.cbz", []), null, false).Error);
    }

    private static TempRoot NewRoot() => new();
}
