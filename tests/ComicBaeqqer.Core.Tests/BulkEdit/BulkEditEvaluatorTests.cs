using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tests.BulkEdit;

/// <summary>BulkEditEvaluator: counter, variables, modes, strict validation (plan 04 examples, SRC-06, SRC-16).</summary>
public sealed class BulkEditEvaluatorTests
{
    private static BulkEditFile F(string name, Action<GenericMetadata>? configure = null, int index = 0, string folder = "X-Men", FilenameInfo? fn = null, int? projectOrder = null)
    {
        var md = new GenericMetadata();
        configure?.Invoke(md);
        return new BulkEditFile(
            "C:/Comics/" + folder + "/" + name,
            new FileLocation("Comics", folder + "/" + name),
            md,
            fn,
            index,
            projectOrder);
    }

    private static List<BulkEditFile> Files(params string[] names) => [.. names.Select((n, i) => F(n, index: i))];

    private static BulkEditSpec Spec(params FieldEdit[] edits) => new() { Edits = [.. edits] };

    private static FieldEdit Set(MetadataField f, string v) => new() { Field = f, Mode = FieldEditMode.Set, Value = v };

    private static IReadOnlyList<BulkEditFileResult> Run(IReadOnlyList<BulkEditFile> files, params FieldEdit[] edits) =>
        BulkEditEvaluator.Evaluate(files, Spec(edits));

    private static BulkEditFileResult One(BulkEditFile file, params FieldEdit[] edits) => Run([file], edits)[0];

    // ---------------------------------------------------------------- plan 04 examples

    [Fact]
    public void Example_NumberTwelveFilesByFileName()
    {
        var files = Enumerable.Range(0, 12).Select(i => F($"Heft {12 - i}.cbz", index: i)).ToList();
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.Order = CounterOrder.FileName;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => $"Heft {i}.cbz"), r.Select(x => Path.GetFileName(x.Path)));
        Assert.Equal(Enumerable.Range(1, 12).Select(i => i.ToString()), r.Select(x => x.Result.Issue));
        Assert.Equal(Enumerable.Range(1, 12), r.Select(x => x.Position));
    }

    [Fact]
    public void Example_StartAt25()
    {
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.Start = 25;
        var r = BulkEditEvaluator.Evaluate(Enumerable.Range(0, 12).Select(i => F($"{i}.cbz", index: i)).ToList(), spec);
        Assert.Equal("25", r[0].Result.Issue);
        Assert.Equal("36", r[11].Result.Issue);
    }

    [Fact]
    public void Example_LeadingZeros()
    {
        var r = Run(Files("a.cbz", "b.cbz"), Set(MetadataField.Issue, "{n:03}"));
        Assert.Equal(["001", "002"], r.Select(x => x.Result.Issue));
    }

    [Fact]
    public void Example_TotalIntoCount()
    {
        var r = Run(Files("a.cbz", "b.cbz", "c.cbz"), Set(MetadataField.IssueCount, "{total}"));
        Assert.All(r, x => Assert.Equal(3, x.Result.IssueCount));
    }

    [Fact]
    public void Example_TitleFromSeriesNumberAndTotal()
    {
        var files = new List<BulkEditFile> { F("a.cbz", m => m.Series = "Batman", index: 0), F("b.cbz", m => m.Series = "Batman", index: 1) };
        var r = Run(files, Set(MetadataField.Title, "{series} – Teil {n} von {total}"));
        Assert.Equal("Batman – Teil 1 von 2", r[0].Result.Title);
        Assert.Equal("Batman – Teil 2 von 2", r[1].Result.Title);
    }

    [Fact]
    public void Example_IssueFromFilename()
    {
        var r = One(F("X-Men 042 (1991).cbz", fn: new FilenameInfo { Issue = "42", Series = "X-Men", Year = "1991" }), Set(MetadataField.Issue, "{fn.issue}"));
        Assert.Equal("42", r.Result.Issue);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void Example_PublisherAndLanguageForAll()
    {
        var r = Run(Files("a.cbz", "b.cbz"), Set(MetadataField.Publisher, "Carlsen"), Set(MetadataField.Language, "de"));
        Assert.All(r, x => Assert.Equal(("Carlsen", "de"), (x.Result.Publisher, x.Result.Language)));
        Assert.All(r, x => Assert.Equal(2, x.Changes.Count));
    }

    [Fact]
    public void Example_AddGenreKeepsOthers()
    {
        var f = F("a.cbz", m => { m.Genres.Add("Action"); m.Genres.Add("Superhelden"); });
        var r = One(f, new FieldEdit { Field = MetadataField.Genres, Mode = FieldEditMode.ListAdd, ListItems = ["superhelden", "Humor"] });
        Assert.Equal(["Action", "Superhelden", "Humor"], r.Result.Genres);
    }

    [Fact]
    public void Example_FixTypoInSeries()
    {
        var r = One(F("a.cbz", m => m.Series = "Xmen Classic"), new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "Xmen", Replace = "X-Men" });
        Assert.Equal("X-Men Classic", r.Result.Series);
        Assert.Equal(new FieldChange(MetadataField.Series, "Xmen Classic", "X-Men Classic"), Assert.Single(r.Changes));
    }

    [Fact]
    public void Example_StoryArcNumberPerSeries()
    {
        var files = new List<BulkEditFile>
        {
            F("1.cbz", m => m.Series = "A", index: 0),
            F("2.cbz", m => m.Series = "B", index: 1),
            F("3.cbz", m => m.Series = "a", index: 2),
            F("4.cbz", m => m.Series = "B", index: 3),
        };
        var spec = Spec(new FieldEdit { Field = MetadataField.StoryArcNumbers, Mode = FieldEditMode.ListReplace, ListItems = ["{n}"] });
        spec.Counter.RestartPer = CounterRestart.PerSeries;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["1", "1", "2", "2"], r.Select(x => Assert.Single(x.Result.StoryArcNumbers)));
    }

    // ---------------------------------------------------------------- counter

    [Fact]
    public void Counter_StepAndStart()
    {
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.Start = 10;
        spec.Counter.Step = 5;
        var r = BulkEditEvaluator.Evaluate(Files("a", "b", "c"), spec);
        Assert.Equal(["10", "15", "20"], r.Select(x => x.Result.Issue));
        Assert.Equal([10, 15, 20], r.Select(x => x.Number));
    }

    [Fact]
    public void Counter_RestartPerFolder()
    {
        var files = new List<BulkEditFile>
        {
            F("a.cbz", index: 0, folder: "A"),
            F("b.cbz", index: 1, folder: "B"),
            F("c.cbz", index: 2, folder: "A"),
            F("d.cbz", index: 3, folder: "B"),
        };
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.RestartPer = CounterRestart.PerFolder;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["1", "1", "2", "2"], r.Select(x => x.Result.Issue));
        Assert.Equal([1, 2, 3, 4], r.Select(x => x.Position));
    }

    [Fact]
    public void Counter_ContinuousWithoutRestart()
    {
        var files = new List<BulkEditFile> { F("a", index: 0, folder: "A"), F("b", index: 1, folder: "B") };
        var r = Run(files, Set(MetadataField.Issue, "{n}"));
        Assert.Equal(["1", "2"], r.Select(x => x.Result.Issue));
    }

    [Fact]
    public void Order_ListOrderUsesListIndex()
    {
        var files = new List<BulkEditFile> { F("z", index: 2), F("a", index: 0), F("m", index: 1) };
        var r = Run(files, Set(MetadataField.Issue, "{n}"));
        Assert.Equal(["a", "m", "z"], r.Select(x => Path.GetFileName(x.Path)));
    }

    [Fact]
    public void Order_FileNameIsNatural()
    {
        var files = new List<BulkEditFile> { F("Heft 10.cbz", index: 0), F("Heft 2.cbz", index: 1), F("Heft 1.cbz", index: 2) };
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.Order = CounterOrder.FileName;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["Heft 1.cbz", "Heft 2.cbz", "Heft 10.cbz"], r.Select(x => Path.GetFileName(x.Path)));
    }

    [Fact]
    public void Order_ReleaseDateMissingLast()
    {
        var files = new List<BulkEditFile>
        {
            F("none", index: 0),
            F("late", m => { m.Year = 2000; m.Month = 5; m.Day = 3; }, index: 1),
            F("early", m => { m.Year = 1999; m.Month = 12; }, index: 2),
            F("mid", m => { m.Year = 2000; m.Month = 1; m.Day = 9; }, index: 3),
        };
        var spec = Spec(Set(MetadataField.Issue, "{n}"));
        spec.Counter.Order = CounterOrder.ReleaseDate;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["early", "mid", "late", "none"], r.Select(x => Path.GetFileName(x.Path)));
    }

    [Fact]
    public void Order_PreviousIssueNumber()
    {
        var files = new List<BulkEditFile>
        {
            F("a", m => m.Issue = "10", index: 0),
            F("b", m => m.Issue = "2", index: 1),
            F("c", m => m.Issue = "2.5", index: 2),
        };
        var spec = Spec(Set(MetadataField.Title, "{n}"));
        spec.Counter.Order = CounterOrder.IssueNumber;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["b", "c", "a"], r.Select(x => Path.GetFileName(x.Path)));
    }

    [Fact]
    public void Order_ProjectOrderNullLast()
    {
        var files = new List<BulkEditFile> { F("a", index: 0), F("b", index: 1, projectOrder: 5), F("c", index: 2, projectOrder: 1) };
        var spec = Spec(Set(MetadataField.Title, "{n}"));
        spec.Counter.Order = CounterOrder.ProjectOrder;
        var r = BulkEditEvaluator.Evaluate(files, spec);
        Assert.Equal(["c", "b", "a"], r.Select(x => Path.GetFileName(x.Path)));
    }

    [Fact]
    public void Evaluate_EmptyInputIsEmpty() => Assert.Empty(Run([], Set(MetadataField.Title, "x")));

    // ---------------------------------------------------------------- variables

    [Fact]
    public void FieldVariablesAreTheOldValue()
    {
        var f = F("a.cbz", m => { m.Series = "Alt"; m.Title = "T"; });
        var r = One(f, Set(MetadataField.Series, "Neue Serie"), Set(MetadataField.Title, "{series} Teil {n}"));
        Assert.Equal("Neue Serie", r.Result.Series);
        Assert.Equal("Alt Teil 1", r.Result.Title);
    }

    [Fact]
    public void FileVariables()
    {
        var f = F("X-Men 042 (1991).cbz");
        var r = One(f, Set(MetadataField.Notes, "{filename}|{ext}|{folder}|{share}"));
        Assert.Equal("X-Men 042 (1991)|cbz|X-Men|Comics", r.Result.Notes);
    }

    [Fact]
    public void FileVariables_WithoutLocationUseThePath()
    {
        var f = new BulkEditFile("C:/Comics/Sub/a.b.cbz", null, new GenericMetadata(), null, 0, null);
        var r = One(f, Set(MetadataField.Notes, "{filename}|{ext}|{folder}|{share}"));
        Assert.Equal("a.b|cbz|Sub|", r.Result.Notes);
    }

    [Fact]
    public void FilenameParserVariables_AllAvailableAndEmptyWithoutParser()
    {
        var fn = new FilenameInfo { Series = "S", Issue = "7", Year = "1999", Volume = "2", Title = "T", Publisher = "P", IssueCount = "9", Format = "TPB" };
        var r = One(F("a.cbz", fn: fn), Set(MetadataField.Notes, "{fn.series}/{fn.issue}/{fn.year}/{fn.volume}/{fn.title}/{fn.publisher}/{fn.issue_count}/{fn.format}"));
        Assert.Equal("S/7/1999/2/T/P/9/TPB", r.Result.Notes);
        var none = One(F("a.cbz"), Set(MetadataField.Notes, "[{fn.issue}]"));
        Assert.True(none.IsValid);
        Assert.Equal("[]", none.Result.Notes);
    }

    [Fact]
    public void FilenameParserVariable_IsCaseInsensitive()
    {
        var r = One(F("a.cbz", fn: new FilenameInfo { Issue = "3" }), Set(MetadataField.Title, "{FN.Issue}"));
        Assert.Equal("3", r.Result.Title);
    }

    [Fact]
    public void Conversions_UpperAndReplacementValues()
    {
        var f = F("a.cbz", m => m.Series = "batman");
        var r = One(f, Set(MetadataField.Title, "{series!u}"), Set(MetadataField.Publisher, "{publisher-Unbekannt}"));
        Assert.Equal("BATMAN", r.Result.Title);
        Assert.Equal("Unbekannt", r.Result.Publisher);
    }

    [Fact]
    public void EscapedBraces()
    {
        var r = One(F("a.cbz"), Set(MetadataField.Title, "{{n}} = {n}"));
        Assert.Equal("{n} = 1", r.Result.Title);
    }

    [Fact]
    public void NoCleanupInValueMode()
    {
        var r = One(F("a.cbz", m => m.Series = "S"), Set(MetadataField.Notes, "  {series} /: {title} "));
        Assert.Equal("  S /:  ", r.Result.Notes);
    }

    [Fact]
    public void MonthNameVariable()
    {
        var r = One(F("a.cbz", m => m.Month = 3), Set(MetadataField.Title, "{month_name}"));
        Assert.Equal("March", r.Result.Title);
    }

    [Fact]
    public void EvaluatorDoesNotMutateInput()
    {
        var f = F("a.cbz", m => { m.Series = "S"; m.Genres.Add("A"); });
        var r = One(f, Set(MetadataField.Series, "N"), new FieldEdit { Field = MetadataField.Genres, Mode = FieldEditMode.ListAdd, ListItems = ["B"] });
        Assert.Equal("S", f.Metadata.Series);
        Assert.Equal(["A"], f.Metadata.Genres);
        Assert.NotSame(f.Metadata, r.Result);
    }

    // ---------------------------------------------------------------- SRC-06 unknown variables

    [Theory]
    [InlineData("{serie}")]
    [InlineData("{fn.nothing}")]
    [InlineData("x {foo} y")]
    public void UnknownVariableIsAnError(string template)
    {
        var spec = Spec(Set(MetadataField.Title, template));
        Assert.NotEmpty(BulkEditEvaluator.Validate(spec));
        var r = BulkEditEvaluator.Evaluate([F("a.cbz")], spec)[0];
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("Titel", StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownVariableError_NamesTheVariable()
    {
        var errors = BulkEditEvaluator.Validate(Spec(Set(MetadataField.Title, "{serie}")));
        Assert.Contains("{serie}", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("a}")]
    [InlineData("{1}")]
    public void BrokenTemplateSyntaxIsAnError(string template)
    {
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(Set(MetadataField.Title, template))));
        Assert.False(One(F("a.cbz"), Set(MetadataField.Title, template)).IsValid);
    }

    [Theory]
    [InlineData("{n}")]
    [InlineData("{n:03}")]
    [InlineData("{total}")]
    [InlineData("{credit_writer}")]
    [InlineData("{credit_item_inker.person}")]
    [InlineData("{fn.issue}")]
    [InlineData("{filename}{ext}{folder}{share}")]
    [InlineData("{series!u}{title-X}")]
    [InlineData("{date:%Y}")]
    public void KnownVariablesValidate(string template) =>
        Assert.Empty(BulkEditEvaluator.Validate(Spec(Set(MetadataField.Title, template))));

    [Fact]
    public void Validate_EmptySpecIsValid() => Assert.Empty(BulkEditEvaluator.Validate(new BulkEditSpec()));

    [Fact]
    public void SpecErrorsAreReportedOnEveryFile()
    {
        var r = Run(Files("a", "b"), Set(MetadataField.Title, "{serie}"));
        Assert.All(r, x => Assert.False(x.IsValid));
    }

    [Fact]
    public void ErrorsArePerFile_OtherFilesAreValid()
    {
        var r = Run([F("a", m => m.Title = "x", index: 0), F("b", index: 1)], new FieldEdit { Field = MetadataField.Year, Mode = FieldEditMode.Set, Value = "{title}" });
        Assert.False(r[0].IsValid);
        Assert.True(r[1].IsValid);
    }

    [Fact]
    public void AvailableVariables_ContainMenuEntries()
    {
        var v = BulkEditEvaluator.AvailableVariables;
        foreach (var name in new[] { "n", "n:03", "total", "filename", "ext", "folder", "share", "fn.series", "fn.issue", "series", "issue", "title" })
        {
            Assert.Contains(name, v);
        }

        Assert.DoesNotContain("pages", v);
        Assert.All(v.Where(x => !x.Contains(':', StringComparison.Ordinal)), x => Assert.Empty(BulkEditEvaluator.Validate(Spec(Set(MetadataField.Notes, "{" + x + "}")))));
    }

    // ---------------------------------------------------------------- strict values (SRC-16)

    [Theory]
    [InlineData("1,5")]
    [InlineData("abc")]
    [InlineData("-3")]
    [InlineData("1 2")]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    public void IntegerFieldsAreStrict(string text)
    {
        var r = One(F("a.cbz", m => m.Volume = 4), Set(MetadataField.Volume, text));
        Assert.False(r.IsValid);
        Assert.Equal(4, r.Result.Volume);
        Assert.Empty(r.Changes);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" 12 ", 12)]
    [InlineData("12.0", 12)]
    public void IntegerFieldsAccept(string text, int expected)
    {
        var r = One(F("a.cbz"), Set(MetadataField.Volume, text));
        Assert.True(r.IsValid);
        Assert.Equal(expected, r.Result.Volume);
    }

    [Fact]
    public void IntegerSetToEmptyClears()
    {
        var r = One(F("a.cbz", m => m.Volume = 4), Set(MetadataField.Volume, ""));
        Assert.Null(r.Result.Volume);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void IntegerFromFieldVariable()
    {
        var r = One(F("a.cbz", m => m.Year = 1999), Set(MetadataField.Volume, "{year}"));
        Assert.Equal(1999, r.Result.Volume);
    }

    [Theory]
    [InlineData("13")]
    [InlineData("0")]
    [InlineData("abc")]
    public void InvalidMonth(string text) => Assert.False(One(F("a.cbz"), Set(MetadataField.Month, text)).IsValid);

    [Theory]
    [InlineData("0")]
    [InlineData("32")]
    public void InvalidDay(string text) => Assert.False(One(F("a.cbz"), Set(MetadataField.Day, text)).IsValid);

    [Theory]
    [InlineData("0")]
    [InlineData("10000")]
    [InlineData("abc")]
    public void InvalidYear(string text) => Assert.False(One(F("a.cbz"), Set(MetadataField.Year, text)).IsValid);

    [Fact]
    public void ThirtyFirstOfFebruaryIsAnError()
    {
        var r = One(F("a.cbz", m => { m.Year = 2001; m.Month = 2; }), Set(MetadataField.Day, "31"));
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("existiert nicht", StringComparison.Ordinal));
    }

    [Fact]
    public void LeapDayIsValidInLeapYearOnly()
    {
        Assert.True(One(F("a.cbz", m => { m.Year = 2000; m.Month = 2; }), Set(MetadataField.Day, "29")).IsValid);
        Assert.False(One(F("a.cbz", m => { m.Year = 2001; m.Month = 2; }), Set(MetadataField.Day, "29")).IsValid);
    }

    [Fact]
    public void DateSetTogetherIsChecked()
    {
        var bad = One(F("a.cbz"), Set(MetadataField.Year, "2001"), Set(MetadataField.Month, "4"), Set(MetadataField.Day, "31"));
        Assert.False(bad.IsValid);
        var good = One(F("a.cbz"), Set(MetadataField.Year, "2001"), Set(MetadataField.Month, "4"), Set(MetadataField.Day, "30"));
        Assert.True(good.IsValid);
    }

    [Fact]
    public void ExistingInvalidDateDoesNotBlockUnrelatedEdits()
    {
        var r = One(F("a.cbz", m => { m.Year = 2001; m.Month = 2; m.Day = 31; }), Set(MetadataField.Title, "x"));
        Assert.True(r.IsValid);
    }

    [Fact]
    public void RatingAndTriState()
    {
        Assert.Equal(3.5m, One(F("a.cbz"), Set(MetadataField.CriticalRating, "3.5")).Result.CriticalRating);
        Assert.False(One(F("a.cbz"), Set(MetadataField.CriticalRating, "7")).IsValid);
        Assert.False(One(F("a.cbz"), Set(MetadataField.CriticalRating, "x")).IsValid);
        Assert.True(One(F("a.cbz"), Set(MetadataField.BlackAndWhite, "yes")).Result.BlackAndWhite);
        Assert.False(One(F("a.cbz"), Set(MetadataField.BlackAndWhite, "No")).Result.BlackAndWhite);
        Assert.False(One(F("a.cbz"), Set(MetadataField.BlackAndWhite, "maybe")).IsValid);
    }

    [Fact]
    public void SetTextEmptyClears()
    {
        var r = One(F("a.cbz", m => m.Publisher = "X"), Set(MetadataField.Publisher, ""));
        Assert.Null(r.Result.Publisher);
        Assert.Equal(new FieldChange(MetadataField.Publisher, "X", null), Assert.Single(r.Changes));
    }

    [Fact]
    public void UnchangedValueIsNoChange()
    {
        var r = One(F("a.cbz", m => m.Publisher = "X"), Set(MetadataField.Publisher, "X"));
        Assert.Empty(r.Changes);
    }

    // ---------------------------------------------------------------- modes

    [Fact]
    public void Clear_AllKinds()
    {
        var f = F("a.cbz", m =>
        {
            m.Series = "S";
            m.Volume = 2;
            m.Genres.Add("G");
            m.Credits.Add(new Credit("P", "Writer"));
            m.BlackAndWhite = true;
            m.WebLinks.Add(WebLink.TryParse("https://x.org")!);
            m.StoryArcs.Add("A");
            m.CriticalRating = 2m;
        });
        var r = One(
            f,
            new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.Volume, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.Genres, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.BlackAndWhite, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.WebLinks, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.StoryArcs, Mode = FieldEditMode.Clear },
            new FieldEdit { Field = MetadataField.CriticalRating, Mode = FieldEditMode.Clear });
        Assert.True(r.IsValid);
        Assert.Null(r.Result.Series);
        Assert.Null(r.Result.Volume);
        Assert.Empty(r.Result.Genres);
        Assert.Empty(r.Result.Credits);
        Assert.Null(r.Result.BlackAndWhite);
        Assert.Empty(r.Result.WebLinks);
        Assert.Empty(r.Result.StoryArcs);
        Assert.Null(r.Result.CriticalRating);
        Assert.Equal(8, r.Changes.Count);
    }

    [Fact]
    public void SearchReplace_PlainIsLiteralAndCaseSensitive()
    {
        var r = One(F("a.cbz", m => m.Series = "a.b A.B axb"), new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "a.b", Replace = "X" });
        Assert.Equal("X A.B axb", r.Result.Series);
    }

    [Fact]
    public void SearchReplace_RegexGroups()
    {
        var r = One(
            F("a.cbz", m => m.Series = "Batman 2007"),
            new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, IsRegex = true, Find = @"^(\w+) (\d+)$", Replace = "$2-$1" });
        Assert.Equal("2007-Batman", r.Result.Series);
    }

    [Fact]
    public void SearchReplace_ReplacementMayUseVariables()
    {
        var r = One(
            F("a.cbz", m => { m.Series = "Old"; m.Publisher = "DC"; }),
            new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "Old", Replace = "{publisher} {n}" });
        Assert.Equal("DC 1", r.Result.Series);
    }

    [Fact]
    public void SearchReplace_NoMatchLeavesNullFieldNull()
    {
        var r = One(F("a.cbz"), new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "x", Replace = "y" });
        Assert.Null(r.Result.Series);
        Assert.Empty(r.Changes);
    }

    [Fact]
    public void SearchReplace_ToEmptyClears()
    {
        var r = One(F("a.cbz", m => m.Series = "abc"), new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "abc", Replace = "" });
        Assert.Null(r.Result.Series);
    }

    [Fact]
    public void SearchReplace_OnNumberFieldIsStrict()
    {
        var f = F("a.cbz", m => m.Year = 1999);
        var ok = One(f, new FieldEdit { Field = MetadataField.Year, Mode = FieldEditMode.SearchReplace, Find = "999", Replace = "998" });
        Assert.Equal(1998, ok.Result.Year);
        var bad = One(f, new FieldEdit { Field = MetadataField.Year, Mode = FieldEditMode.SearchReplace, Find = "19", Replace = "1,5" });
        Assert.False(bad.IsValid);
        Assert.Equal(1999, bad.Result.Year);
    }

    [Fact]
    public void SearchReplace_InvalidRegexIsAnError()
    {
        var edit = new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, IsRegex = true, Find = "(", Replace = "x" };
        var errors = BulkEditEvaluator.Validate(Spec(edit));
        Assert.Contains("regulärer Ausdruck", Assert.Single(errors), StringComparison.Ordinal);
        Assert.False(One(F("a.cbz", m => m.Series = "(x"), edit).IsValid);
    }

    [Fact]
    public void SearchReplace_EmptyFindIsAnError()
    {
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "" })));
    }

    [Fact]
    public void SearchReplace_CatastrophicRegexTimesOutAsError()
    {
        var edit = new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, IsRegex = true, Find = "^(a+)+$", Replace = "x" };
        var r = One(F("a.cbz", m => m.Series = new string('a', 60) + "!"), edit);
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("Zeitüberschreitung", StringComparison.Ordinal));
    }

    [Fact]
    public void ModeNotAllowedForField()
    {
        var errors = BulkEditEvaluator.Validate(Spec(new FieldEdit { Field = MetadataField.Genres, Mode = FieldEditMode.SearchReplace, Find = "x" }));
        Assert.Single(errors);
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(new FieldEdit { Field = MetadataField.Pages, Mode = FieldEditMode.Clear })));
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(new FieldEdit { Field = MetadataField.Manga, Mode = FieldEditMode.SearchReplace, Find = "x" })));
    }

    [Fact]
    public void DuplicateFieldEditsAreAnError() =>
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(Set(MetadataField.Title, "a"), Set(MetadataField.Title, "b"))));

    [Fact]
    public void ChoiceFields()
    {
        var r = One(F("a.cbz"), Set(MetadataField.Manga, "Yes"), Set(MetadataField.MaturityRating, "Teen"));
        Assert.Equal(("Yes", "Teen"), (r.Result.Manga, r.Result.MaturityRating));
    }

    [Fact]
    public void List_ReplaceDedupesNormFoldAndSkipsEmpty()
    {
        var f = F("a.cbz", m => m.Tags.Add("old"));
        var r = One(f, new FieldEdit { Field = MetadataField.Tags, Mode = FieldEditMode.ListReplace, ListItems = ["A", "a", " ", "B", "{publisher}"] });
        Assert.Equal(["A", "B"], r.Result.Tags);
    }

    [Fact]
    public void List_AddExistingSpellingWins()
    {
        var f = F("a.cbz", m => m.Characters.Add("Spider-Man"));
        var r = One(f, new FieldEdit { Field = MetadataField.Characters, Mode = FieldEditMode.ListAdd, ListItems = ["SPIDER-MAN", "Thor", "thor"] });
        Assert.Equal(["Spider-Man", "Thor"], r.Result.Characters);
    }

    [Fact]
    public void List_RemoveIsNormFold()
    {
        var f = F("a.cbz", m => { m.Teams.Add("Avengers"); m.Teams.Add("X-Men"); });
        var r = One(f, new FieldEdit { Field = MetadataField.Teams, Mode = FieldEditMode.ListRemove, ListItems = ["avengers", "nope"] });
        Assert.Equal(["X-Men"], r.Result.Teams);
        Assert.Equal(new FieldChange(MetadataField.Teams, "Avengers, X-Men", "X-Men"), Assert.Single(r.Changes));
    }

    [Fact]
    public void List_PlainListFieldsAndVariables()
    {
        var f = F("a.cbz", m => { m.Series = "Hulk"; m.StoryArcs.Add("One"); m.Locations.Add("NYC"); m.SeriesGroups.Add("G"); });
        var r = One(
            f,
            new FieldEdit { Field = MetadataField.StoryArcs, Mode = FieldEditMode.ListAdd, ListItems = ["{series} Saga", "one"] },
            new FieldEdit { Field = MetadataField.Locations, Mode = FieldEditMode.ListRemove, ListItems = ["nyc"] },
            new FieldEdit { Field = MetadataField.SeriesGroups, Mode = FieldEditMode.ListReplace, ListItems = ["H"] });
        Assert.Equal(["One", "Hulk Saga"], r.Result.StoryArcs);
        Assert.Empty(r.Result.Locations);
        Assert.Equal(["H"], r.Result.SeriesGroups);
    }

    [Fact]
    public void List_StoryArcNumbersKeepDuplicates()
    {
        var r = One(F("a.cbz", m => m.StoryArcNumbers.Add("1")), new FieldEdit { Field = MetadataField.StoryArcNumbers, Mode = FieldEditMode.ListAdd, ListItems = ["1"] });
        Assert.Equal(["1", "1"], r.Result.StoryArcNumbers);
    }

    [Fact]
    public void List_WebLinks()
    {
        var f = F("a.cbz", m => m.WebLinks.Add(WebLink.TryParse("https://a.org")!));
        var r = One(f, new FieldEdit { Field = MetadataField.WebLinks, Mode = FieldEditMode.ListAdd, ListItems = ["https://b.org", "HTTPS://A.ORG"] });
        Assert.Equal(["https://a.org", "https://b.org"], r.Result.WebLinks.Select(w => w.Raw));
        var rem = One(f, new FieldEdit { Field = MetadataField.WebLinks, Mode = FieldEditMode.ListRemove, ListItems = ["https://a.org"] });
        Assert.Empty(rem.Result.WebLinks);
        var bad = One(f, new FieldEdit { Field = MetadataField.WebLinks, Mode = FieldEditMode.ListAdd, ListItems = ["not a link"] });
        Assert.True(bad.IsValid); // invalid link text is kept as typed
        Assert.Equal(["https://a.org", "not a link"], bad.Result.WebLinks.Select(w => w.Raw));
    }

    [Fact]
    public void Credits_AddMergesDuplicatesAndKeepsPrimary()
    {
        var f = F("a.cbz", m => m.Credits.Add(new Credit("Stan Lee", "Writer")));
        var r = One(f, new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsAdd, Credits = [new Credit("stan lee", "writer", true), new Credit("Jack Kirby", "Penciller"), new Credit("", "Inker")] });
        Assert.Equal(2, r.Result.Credits.Count);
        Assert.True(r.Result.Credits[0].Primary);
        Assert.Equal("Jack Kirby", r.Result.Credits[1].Person);
    }

    [Fact]
    public void Credits_AddWithVariables()
    {
        var f = F("a.cbz", m => m.Publisher = "Marvel");
        var r = One(f, new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsAdd, Credits = [new Credit("{publisher} Staff", "Editor")] });
        Assert.Equal("Marvel Staff", r.Result.Credits[0].Person);
    }

    private static List<string> RemoveCredits(string? person, string? role)
    {
        var md = new GenericMetadata();
        md.Credits.Add(new Credit("A", "Writer"));
        md.Credits.Add(new Credit("A", "Inker"));
        md.Credits.Add(new Credit("B", "Writer"));
        var file = new BulkEditFile("C:/a.cbz", null, md, null, 0, null);
        var spec = Spec(new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsRemove, RemovePerson = person, RemoveRole = role });
        return [.. BulkEditEvaluator.Evaluate([file], spec)[0].Result.Credits.Select(c => c.Person + "/" + c.Role)];
    }

    [Fact]
    public void Credits_RemoveByPerson() => Assert.Equal(["B/Writer"], RemoveCredits("a", null));

    [Fact]
    public void Credits_RemoveByRole() => Assert.Equal(["A/Inker"], RemoveCredits(null, "WRITER"));

    [Fact]
    public void Credits_RemoveByPersonAndRole() => Assert.Equal(["A/Inker", "B/Writer"], RemoveCredits("a", "writer"));

    [Fact]
    public void Credits_RemoveWithoutCriteriaIsAnError() =>
        Assert.NotEmpty(BulkEditEvaluator.Validate(Spec(new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsRemove })));

    [Fact]
    public void Credits_ReplaceAll()
    {
        var f = F("a.cbz", m => { m.Credits.Add(new Credit("A", "Writer")); m.Credits.Add(new Credit("B", "Inker")); });
        var r = One(f, new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsReplaceAll, Credits = [new Credit("C", "Editor", true)] });
        var credit = Assert.Single(r.Result.Credits);
        Assert.Equal(("C", "Editor", true), (credit.Person, credit.Role, credit.Primary));
        Assert.Single(r.Changes);
        Assert.Contains("Editor: C [P]", r.Changes[0].NewValue, StringComparison.Ordinal);
    }

    [Fact]
    public void Changes_OnlyForEditedFieldsAndOldValuesAreShown()
    {
        var r = One(F("a.cbz", m => { m.Series = "S"; m.Title = "T"; }), Set(MetadataField.Series, "N"));
        Assert.Equal(new FieldChange(MetadataField.Series, "S", "N"), Assert.Single(r.Changes));
    }

    [Fact]
    public void ResultIsDeterministicAcrossRuns()
    {
        var files = Enumerable.Range(0, 20).Select(i => F($"f{i}.cbz", index: 19 - i)).ToList();
        var spec = Spec(Set(MetadataField.Issue, "{n:02}"));
        var a = BulkEditEvaluator.Evaluate(files, spec).Select(x => (x.Path, x.Result.Issue)).ToList();
        var b = BulkEditEvaluator.Evaluate(files, spec).Select(x => (x.Path, x.Result.Issue)).ToList();
        Assert.Equal(a, b);
        Assert.Equal("f19.cbz", Path.GetFileName(a[0].Path));
    }
}
