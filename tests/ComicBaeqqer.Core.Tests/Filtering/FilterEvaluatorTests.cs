using ComicBaeqqer.Core.Filtering;

namespace ComicBaeqqer.Core.Tests.Filtering;

/// <summary>FilterExpression model, validation, JSON and the pure evaluator (plan 07 section 7.5).</summary>
public sealed class FilterEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);

    private static FilterItem Item(Func<FilterItem, FilterItem>? with = null)
    {
        var item = new FilterItem
        {
            Series = "Batman",
            Number = 12,
            Title = "The Long Halloween",
            Year = 1996,
            Month = 10,
            Publisher = "DC Comics",
            Imprint = "Vertigo",
            Genres = ["Superhero", "Crime"],
            Tags = ["classic"],
            Characters = ["Batman", "Catwoman"],
            Teams = ["Bat Family"],
            Locations = ["Gotham"],
            StoryArcs = ["Long Halloween"],
            Credits = [new FilterCredit("Jeph Loeb", "Writer"), new FilterCredit("Tim Sale", "Penciller")],
            Language = "en",
            AgeRating = "Teen",
            Format = "Trade Paperback",
            PageCount = 32,
            FileSize = 50_000_000,
            ArchiveFormat = "Zip",
            HasComicInfo = true,
            HasSourceId = true,
            Root = "Comics",
            Path = "DC/Batman/Batman 012.cbz",
            Modified = Now.AddDays(-3),
            Added = Now.AddDays(-30),
        };
        return with is null ? item : with(item);
    }

    private static bool Eval(FilterExpression e, FilterItem? item = null) => FilterEvaluator.Matches(e, item ?? Item(), Now);

    private static FilterExpression C(FilterField f, FilterOperator op, string? v = null, string? v2 = null, params string[] values) =>
        FilterExpression.Condition(f, op, v, v2, values.Length == 0 ? null : values);

    [Theory]
    [InlineData(FilterOperator.Is, "batman", true)]
    [InlineData(FilterOperator.Is, "Bat", false)]
    [InlineData(FilterOperator.IsNot, "Superman", true)]
    [InlineData(FilterOperator.IsNot, "Batman", false)]
    [InlineData(FilterOperator.Contains, "atma", true)]
    [InlineData(FilterOperator.DoesNotContain, "atma", false)]
    [InlineData(FilterOperator.StartsWith, "BAT", true)]
    [InlineData(FilterOperator.StartsWith, "man", false)]
    [InlineData(FilterOperator.EndsWith, "man", true)]
    [InlineData(FilterOperator.EndsWith, "bat", false)]
    [InlineData(FilterOperator.Regex, "^b.t.an$", true)]
    [InlineData(FilterOperator.Regex, "^x", false)]
    public void TextOperators(FilterOperator op, string value, bool expected) =>
        Assert.Equal(expected, Eval(C(FilterField.Series, op, value)));

    [Fact]
    public void TextInListAndNotInList()
    {
        Assert.True(Eval(C(FilterField.Series, FilterOperator.InList, values: ["Superman", "batman"])));
        Assert.False(Eval(C(FilterField.Series, FilterOperator.NotInList, values: ["Superman", "batman"])));
        Assert.True(Eval(C(FilterField.Series, FilterOperator.NotInList, values: ["Superman"])));
    }

    [Fact]
    public void EmptyAndNotEmptyForTextAndLists()
    {
        var empty = new FilterItem();
        Assert.True(Eval(C(FilterField.Series, FilterOperator.IsEmpty), empty));
        Assert.False(Eval(C(FilterField.Series, FilterOperator.IsNotEmpty), empty));
        Assert.True(Eval(C(FilterField.Genre, FilterOperator.IsEmpty), empty));
        Assert.True(Eval(C(FilterField.Genre, FilterOperator.IsNotEmpty)));
        Assert.True(Eval(C(FilterField.Series, FilterOperator.IsEmpty), new FilterItem { Series = "   " }));
    }

    [Fact]
    public void MissingValueNegations()
    {
        var empty = new FilterItem();
        Assert.False(Eval(C(FilterField.Series, FilterOperator.Is, "x"), empty));
        Assert.True(Eval(C(FilterField.Series, FilterOperator.IsNot, "x"), empty));
        Assert.True(Eval(C(FilterField.Series, FilterOperator.DoesNotContain, "x"), empty));
        Assert.False(Eval(C(FilterField.Series, FilterOperator.Contains, "x"), empty));
        Assert.True(Eval(C(FilterField.Year, FilterOperator.IsNot, "1996"), empty));
        Assert.False(Eval(C(FilterField.Year, FilterOperator.GreaterThan, "1"), empty));
    }

    [Fact]
    public void ListFieldsMatchAnyElement()
    {
        Assert.True(Eval(C(FilterField.Genre, FilterOperator.Is, "crime")));
        Assert.True(Eval(C(FilterField.Genre, FilterOperator.Contains, "hero")));
        Assert.False(Eval(C(FilterField.Genre, FilterOperator.DoesNotContain, "hero")));
        Assert.True(Eval(C(FilterField.Characters, FilterOperator.InList, values: ["Joker", "Catwoman"])));
        Assert.True(Eval(C(FilterField.Teams, FilterOperator.StartsWith, "bat")));
        Assert.True(Eval(C(FilterField.Locations, FilterOperator.EndsWith, "ham")));
        Assert.True(Eval(C(FilterField.StoryArc, FilterOperator.Regex, "halloween$")));
        Assert.False(Eval(C(FilterField.Tags, FilterOperator.Is, "modern")));
    }

    [Theory]
    [InlineData(FilterOperator.Is, "1996", null, true)]
    [InlineData(FilterOperator.IsNot, "1996", null, false)]
    [InlineData(FilterOperator.GreaterThan, "1996", null, false)]
    [InlineData(FilterOperator.GreaterOrEqual, "1996", null, true)]
    [InlineData(FilterOperator.LessThan, "2000", null, true)]
    [InlineData(FilterOperator.LessOrEqual, "1995", null, false)]
    [InlineData(FilterOperator.Between, "1990", "1999", true)]
    [InlineData(FilterOperator.Between, "1999", "1990", true)]
    [InlineData(FilterOperator.Between, "1997", "1999", false)]
    public void NumberOperators(FilterOperator op, string a, string? b, bool expected) =>
        Assert.Equal(expected, Eval(C(FilterField.Year, op, a, b)));

    [Fact]
    public void NumberInListAndDecimals()
    {
        Assert.True(Eval(C(FilterField.Year, FilterOperator.InList, values: ["1990", "1996"])));
        Assert.True(Eval(C(FilterField.Number, FilterOperator.Is, "12.0")));
        Assert.True(Eval(C(FilterField.Number, FilterOperator.Is, "12,0")));
        Assert.True(Eval(C(FilterField.Number, FilterOperator.Is, "0.5"), new FilterItem { Number = 0.5 }));
        Assert.True(Eval(C(FilterField.FileSize, FilterOperator.GreaterThan, "10000000")));
        Assert.True(Eval(C(FilterField.PageCount, FilterOperator.IsNotEmpty)));
        Assert.True(Eval(C(FilterField.PageCount, FilterOperator.IsEmpty), new FilterItem()));
    }

    [Fact]
    public void DateOperators()
    {
        Assert.True(Eval(C(FilterField.Modified, FilterOperator.InLastDays, "7")));
        Assert.False(Eval(C(FilterField.Modified, FilterOperator.InLastDays, "2")));
        Assert.True(Eval(C(FilterField.Added, FilterOperator.Before, "2026-10-01")));
        Assert.False(Eval(C(FilterField.Added, FilterOperator.After, "2026-10-01")));
        Assert.True(Eval(C(FilterField.Modified, FilterOperator.Is, "2026-10-13")));
        Assert.True(Eval(C(FilterField.Modified, FilterOperator.Between, "2026-10-13", "2026-10-14")));
        Assert.True(Eval(C(FilterField.Modified, FilterOperator.Between, "2026-10-14", "2026-10-13")));
        Assert.False(Eval(C(FilterField.Modified, FilterOperator.Between, "2026-10-14", "2026-10-15")));
        Assert.True(Eval(C(FilterField.Modified, FilterOperator.IsEmpty), new FilterItem()));
        Assert.False(Eval(C(FilterField.Modified, FilterOperator.InLastDays, "30"), new FilterItem()));
    }

    [Fact]
    public void FutureDateIsNotInTheLastDays() =>
        Assert.False(Eval(C(FilterField.Modified, FilterOperator.InLastDays, "30"), Item(i => i with { Modified = Now.AddDays(2) })));

    [Fact]
    public void BoolFields()
    {
        Assert.True(Eval(C(FilterField.HasComicInfo, FilterOperator.Is, "true")));
        Assert.False(Eval(C(FilterField.HasComicInfo, FilterOperator.Is, "false")));
        Assert.True(Eval(C(FilterField.HasComicInfo, FilterOperator.IsNot, "false")));
        Assert.True(Eval(C(FilterField.ReadError, FilterOperator.Is, "false")));
        Assert.True(Eval(C(FilterField.ReadError, FilterOperator.Is, "true"), Item(i => i with { ReadError = "broken" })));
        Assert.True(Eval(C(FilterField.ReadOnly, FilterOperator.Is, "true"), Item(i => i with { ReadOnly = true })));
        Assert.True(Eval(C(FilterField.HasFrontCover, FilterOperator.Is, "false")));
    }

    [Fact]
    public void DerivedFileFields()
    {
        Assert.True(Eval(C(FilterField.Extension, FilterOperator.Is, "cbz")));
        Assert.True(Eval(C(FilterField.FileName, FilterOperator.StartsWith, "batman 0")));
        Assert.True(Eval(C(FilterField.Path, FilterOperator.StartsWith, "DC/")));
        Assert.True(Eval(C(FilterField.Root, FilterOperator.Is, "comics")));
        Assert.True(Eval(C(FilterField.ArchiveFormat, FilterOperator.Is, "zip")));
        Assert.Null(new FilterItem { Path = "a/b" }.Extension);
        Assert.Null(new FilterItem { Path = "a/b." }.Extension);
        Assert.Equal("cbr", new FilterItem { Path = "a.b/c.CBR" }.Extension);
    }

    [Fact]
    public void ContributorPersonAndRole()
    {
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.Contains, "loeb")));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.Contains, "loeb", "writer")));
        Assert.False(Eval(C(FilterField.Contributor, FilterOperator.Contains, "loeb", "penciller")));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.Is, null, "Penciller")));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.Is, "tim sale")));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.Regex, "^Jeph")));
        Assert.False(Eval(C(FilterField.Contributor, FilterOperator.Is, null, "Colorist")));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.IsEmpty), new FilterItem()));
        Assert.True(Eval(C(FilterField.Contributor, FilterOperator.IsNotEmpty)));
    }

    [Fact]
    public void GroupsAndNegation()
    {
        var batman = C(FilterField.Series, FilterOperator.Is, "Batman");
        var superman = C(FilterField.Series, FilterOperator.Is, "Superman");
        var y96 = C(FilterField.Year, FilterOperator.Is, "1996");
        Assert.True(Eval(FilterExpression.And(batman, y96)));
        Assert.False(Eval(FilterExpression.And(batman, superman)));
        Assert.True(Eval(FilterExpression.Or(superman, batman)));
        Assert.False(Eval(FilterExpression.Or(superman, FilterExpression.Not(y96))));
        Assert.True(Eval(FilterExpression.Not(FilterExpression.And(batman, superman))));
        Assert.True(Eval(FilterExpression.And(FilterExpression.Or(superman, batman), FilterExpression.Not(superman))));
        Assert.True(Eval(FilterExpression.Everything));
        Assert.True(Eval(FilterExpression.Or()));
        Assert.False(Eval(FilterExpression.Not(FilterExpression.Everything)));
        Assert.True(Eval(FilterExpression.Not(FilterExpression.Not(batman))));
    }

    [Fact]
    public void RegexTimeoutCountsAsNoMatch()
    {
        var evil = C(FilterField.Title, FilterOperator.Regex, "^(a+)+$");
        var item = new FilterItem { Title = new string('a', 40) + "!" };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(Eval(evil, item));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void InvalidRegexIsRejected()
    {
        var bad = C(FilterField.Title, FilterOperator.Regex, "([a");
        Assert.NotEmpty(bad.Validate());
        Assert.Throws<ArgumentException>(() => FilterEvaluator.Compile(bad));
    }

    [Theory]
    [InlineData(FilterField.Series, FilterOperator.GreaterThan, "1")]
    [InlineData(FilterField.Year, FilterOperator.Contains, "19")]
    [InlineData(FilterField.HasComicInfo, FilterOperator.Contains, "x")]
    [InlineData(FilterField.Year, FilterOperator.Is, "abc")]
    [InlineData(FilterField.Year, FilterOperator.Between, "1990", null)]
    [InlineData(FilterField.Modified, FilterOperator.After, "not a date")]
    [InlineData(FilterField.Modified, FilterOperator.InLastDays, "-1")]
    [InlineData(FilterField.HasComicInfo, FilterOperator.Is, "maybe")]
    [InlineData(FilterField.Series, FilterOperator.Is, null)]
    [InlineData(FilterField.Contributor, FilterOperator.Contains, null)]
    [InlineData(FilterField.Series, FilterOperator.InList, null)]
    public void InvalidConditionsAreRejected(FilterField f, FilterOperator op, string? v, string? v2 = null) =>
        Assert.NotEmpty(C(f, op, v, v2).Validate());

    [Fact]
    public void ConditionWithoutFieldOrOperatorIsInvalid()
    {
        Assert.NotEmpty(new FilterExpression { Kind = FilterNodeKind.Condition }.Validate());
        Assert.NotEmpty(new FilterExpression { Kind = FilterNodeKind.Condition, Field = FilterField.Series }.Validate());
    }

    [Fact]
    public void DepthAndSizeLimits()
    {
        var deep = FilterExpression.Everything;
        for (var i = 0; i < FilterExpression.MaxDepth + 2; i++)
        {
            deep = FilterExpression.And(deep);
        }

        Assert.NotEmpty(deep.Validate());
        var wide = FilterExpression.And([.. Enumerable.Range(0, FilterExpression.MaxNodes + 5).Select(_ => C(FilterField.Year, FilterOperator.Is, "1"))]);
        Assert.NotEmpty(wide.Validate());
        Assert.Empty(FilterExpression.And(C(FilterField.Year, FilterOperator.Is, "1")).Validate());
    }

    [Fact]
    public void JsonRoundTrip()
    {
        var expression = FilterExpression.And(
            C(FilterField.Series, FilterOperator.Contains, "bat"),
            FilterExpression.Not(FilterExpression.Or(C(FilterField.Year, FilterOperator.Between, "1990", "1999"), C(FilterField.Genre, FilterOperator.InList, values: ["a", "b"]))));
        var json = expression.ToJson();
        Assert.Contains("\"field\":\"Series\"", json);
        Assert.Contains("\"operator\":\"Contains\"", json);
        var back = FilterExpression.FromJson(json);
        Assert.Equal(json, back.ToJson());
        Assert.False(Eval(back));
        Assert.Equal(Eval(expression), Eval(back));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("null")]
    public void MalformedJsonThrowsFormatOrArgument(string json) =>
        Assert.ThrowsAny<Exception>(() => FilterExpression.FromJson(json));

    [Fact]
    public void JsonWithInvalidFilterIsRejected()
    {
        var json = C(FilterField.Year, FilterOperator.Is, "abc").ToJson();
        Assert.Throws<ArgumentException>(() => FilterExpression.FromJson(json));
        Assert.Throws<FormatException>(() => FilterExpression.FromJson("{\"kind\":\"Bogus\"}"));
    }

    [Fact]
    public void EveryFieldHasAnInfoAndOperators()
    {
        foreach (var field in Enum.GetValues<FilterField>())
        {
            var info = FilterFieldInfo.Of(field);
            Assert.NotEmpty(info.Operators);
        }

        Assert.Equal(Enum.GetValues<FilterField>().Length, FilterFieldInfo.All.Count);
    }

    [Fact]
    public void AllPresetsAreValidAndEvaluate()
    {
        Assert.Equal(13, FilterPresets.All.Count);
        foreach (var preset in FilterPresets.All)
        {
            Assert.Empty(preset.Filter.Validate());
            Assert.NotNull(FilterPresets.Find(preset.Id));
            _ = FilterEvaluator.Matches(preset.Filter, Item(), Now);
            Assert.Equal(preset.Filter.ToJson(), FilterExpression.FromJson(preset.Filter.ToJson()).ToJson());
        }

        Assert.Equal(FilterPresets.All.Count, FilterPresets.All.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void PresetsSelectTheExpectedFiles()
    {
        bool P(string id, FilterItem item) => Eval(FilterPresets.Find(id)!.Filter, item);
        Assert.False(P("no-comicinfo", Item()));
        Assert.True(P("no-comicinfo", Item(i => i with { HasComicInfo = false })));
        Assert.False(P("no-comicinfo", Item(i => i with { HasComicInfo = false, ReadError = "broken" })));
        Assert.True(P("no-series", Item(i => i with { Series = null })));
        Assert.True(P("no-number", Item(i => i with { Number = null })));
        Assert.True(P("no-year", Item(i => i with { Year = null })));
        Assert.True(P("no-publisher", Item(i => i with { Publisher = "" })));
        Assert.True(P("no-source-id", Item(i => i with { HasSourceId = false })));
        Assert.True(P("extension-mismatch", Item(i => i with { ExtensionMismatch = true })));
        Assert.True(P("unreadable", Item(i => i with { ReadError = "Cannot read x" })));
        Assert.False(P("unreadable", Item(i => i with { ReadError = "Archive is password protected" })));
        Assert.True(P("password-protected", Item(i => i with { ReadError = "Archive is password protected" })));
        Assert.False(P("password-protected", Item()));
        Assert.True(P("read-only", Item(i => i with { ReadOnly = true })));
        Assert.True(P("suspicious-page-count", Item(i => i with { PageCount = 2 })));
        Assert.True(P("suspicious-page-count", Item(i => i with { PageCount = 900 })));
        Assert.False(P("suspicious-page-count", Item()));
        Assert.False(P("suspicious-page-count", Item(i => i with { PageCount = null })));
        Assert.True(P("no-front-cover", Item()));
        Assert.False(P("no-front-cover", Item(i => i with { HasFrontCover = true })));
        Assert.True(P("no-language", Item(i => i with { Language = null })));
    }

    [Fact]
    public void SorterOrdersNaturallyWithNumbersAndEmptyLast()
    {
        var items = new[]
        {
            new FilterItem { Series = "Batman", Number = 10, Path = "a/10" },
            new FilterItem { Series = "Batman", Number = 2, Path = "a/2" },
            new FilterItem { Series = "Batman", Number = null, Path = "a/n" },
            new FilterItem { Series = "Alpha 10", Number = 1, Path = "a/x10" },
            new FilterItem { Series = "Alpha 9", Number = 1, Path = "a/x9" },
            new FilterItem { Series = null, Number = 1, Path = "a/none" },
        };
        var sorted = items.Order(SmartProjectSorter.CreateComparer(new SmartProjectDefinition())).Select(i => i.Path).ToArray();
        Assert.Equal(["a/x9", "a/x10", "a/2", "a/10", "a/n", "a/none"], sorted);

        var desc = new SmartProjectDefinition { Sort = [new SmartSortKey(FilterField.Number, true)] };
        var d = items.Order(SmartProjectSorter.CreateComparer(desc)).Select(i => i.Number).ToArray();
        Assert.Equal([10d, 2d, 1d, 1d, 1d, null], d);
    }

    [Fact]
    public void GroupByComesFirst()
    {
        var def = new SmartProjectDefinition { GroupBy = FilterField.Publisher, Sort = [new SmartSortKey(FilterField.Series)] };
        var a = new FilterItem { Publisher = "Marvel", Series = "A", Path = "1" };
        var b = new FilterItem { Publisher = "DC", Series = "Z", Path = "2" };
        Assert.Equal(["2", "1"], new[] { a, b }.Order(SmartProjectSorter.CreateComparer(def)).Select(i => i.Path));
        Assert.Equal("DC", SmartProjectSorter.GroupKey(def, b));
        Assert.Null(SmartProjectSorter.GroupKey(new SmartProjectDefinition(), b));
    }

    [Fact]
    public void DefinitionJsonRoundTripAndValidation()
    {
        var def = new SmartProjectDefinition
        {
            Filter = C(FilterField.Year, FilterOperator.GreaterThan, "1990"),
            Scope = [new SmartScopeEntry("Comics", "DC", false), new SmartScopeEntry("Other")],
            Sort = [new SmartSortKey(FilterField.Title, true)],
            GroupBy = FilterField.Publisher,
        };
        var back = SmartProjectDefinition.FromJson(def.ToJson());
        Assert.Equal(def.ToJson(), back.ToJson());
        Assert.Equal(2, back.Scope.Count);
        Assert.False(back.Scope[0].Recursive);
        Assert.True(back.Scope[1].Recursive);
        Assert.Equal(FilterField.Publisher, back.GroupBy);

        Assert.NotEmpty((def with { Sort = [new SmartSortKey(FilterField.Genre)] }).Validate());
        Assert.NotEmpty((def with { GroupBy = FilterField.Contributor }).Validate());
        Assert.NotEmpty((def with { Scope = [new SmartScopeEntry("")] }).Validate());
        Assert.Throws<ArgumentException>(() => SmartProjectDefinition.FromJson((def with { Sort = [new SmartSortKey(FilterField.Genre)] }).ToJson()));
    }
}
