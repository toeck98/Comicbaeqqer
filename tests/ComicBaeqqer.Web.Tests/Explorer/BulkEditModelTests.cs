using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Web.Components.Editor;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>State and spec building of the bulk editor (plan 04 "Felder bearbeiten", "Variablen einfügen", "Vorlagen").</summary>
public sealed class BulkEditModelTests
{
    private static BulkEditModel Model(params GenericMetadata[] files) => new(files);

    private static GenericMetadata Md(string? series, int? year = 2020, string? title = null) => new() { Series = series, Year = year, Title = title };

    [Fact]
    public void HeaderNamesTheNumberOfFiles()
    {
        Assert.Equal("Massenbearbeitung – 24 Dateien", Model(Enumerable.Range(0, 24).Select(_ => Md("A")).ToArray()).Header);
        Assert.Equal("Massenbearbeitung – 1 Datei", Model(Md("A")).Header);
    }

    [Fact]
    public void EqualValuesAreShownAndDifferentOnesAreMixedWithTopValues()
    {
        var model = Model(Md("Batman"), Md("Batman"), Md("Superman"));

        var series = model.Get(MetadataField.Series);
        Assert.True(series.IsMixed);
        Assert.Null(series.CommonValue);
        Assert.Equal("Batman (2)\nSuperman (1)", series.TooltipText);
        Assert.Equal("", series.Value);

        var year = model.Get(MetadataField.Year);
        Assert.False(year.IsMixed);
        Assert.Equal("2020", year.CommonValue);
        Assert.Equal("2020", year.Value);
    }

    [Fact]
    public void EmptyValuesAppearAsEmptyInTheTooltip()
    {
        var series = Model(Md("A"), Md(null)).Get(MetadataField.Series);

        Assert.Equal("(leer) (1)\nA (1)", series.TooltipText);
    }

    [Fact]
    public void OnlyTouchedFieldsAreInTheSpec()
    {
        var model = Model(Md("A"), Md("B"));
        Assert.False(model.HasChanges);
        Assert.Empty(model.BuildSpec().Edits);

        var title = model.Get(MetadataField.Title);
        title.Value = "{series} Teil {n}";
        model.Touch(MetadataField.Title);

        var spec = model.BuildSpec();
        var edit = Assert.Single(spec.Edits);
        Assert.Equal(MetadataField.Title, edit.Field);
        Assert.Equal(FieldEditMode.Set, edit.Mode);
        Assert.Equal("{series} Teil {n}", edit.Value);
        Assert.Equal(1, model.TouchedCount);
    }

    [Fact]
    public void ResettingATouchedFieldRemovesItFromTheSpec()
    {
        var model = Model(Md("A"), Md("B"));
        var title = model.Get(MetadataField.Title);
        title.Value = "x";
        model.Touch(MetadataField.Title);

        model.Reset(MetadataField.Title);

        Assert.False(title.Touched);
        Assert.Equal("", title.Value);
        Assert.Empty(model.BuildSpec().Edits);
    }

    [Fact]
    public void SpecIsACopyOfTheEditingState()
    {
        var model = Model(Md("A"), Md("B"));
        var genres = model.Get(MetadataField.Genres);
        genres.Mode = FieldEditMode.ListAdd;
        genres.ListText = "Action\n  Drama \n\n";
        model.Touch(MetadataField.Genres);

        var spec = model.BuildSpec();
        genres.ListText = "changed";
        model.Counter.Start = 99;

        Assert.Equal(["Action", "Drama"], spec.Edits[0].ListItems);
        Assert.Equal(1, spec.Counter.Start);
    }

    [Theory]
    [InlineData(MetadataField.Series, new[] { FieldEditMode.Set, FieldEditMode.Clear, FieldEditMode.SearchReplace })]
    [InlineData(MetadataField.Genres, new[] { FieldEditMode.ListReplace, FieldEditMode.ListAdd, FieldEditMode.ListRemove, FieldEditMode.Clear })]
    [InlineData(MetadataField.Manga, new[] { FieldEditMode.Set, FieldEditMode.Clear })]
    [InlineData(MetadataField.Credits, new[] { FieldEditMode.CreditsAdd, FieldEditMode.CreditsRemove, FieldEditMode.CreditsReplaceAll, FieldEditMode.Clear })]
    public void EveryFieldOffersItsModes(MetadataField field, FieldEditMode[] modes)
    {
        Assert.Equal(modes, Model(Md("A")).Get(field).Modes);
    }

    [Fact]
    public void PageListAndInternalFieldsAreNotBulkEditable()
    {
        var model = Model(Md("A"));

        Assert.DoesNotContain(model.Fields, f => f.Field is MetadataField.Pages or MetadataField.PageType or MetadataField.IssueId or MetadataField.DataOrigin);
        Assert.Throws<KeyNotFoundException>(() => model.Get(MetadataField.Pages));
    }

    [Fact]
    public void CreditModesBuildCreditsAndFilters()
    {
        var model = Model(Md("A"));
        var credits = model.Get(MetadataField.Credits);
        credits.Mode = FieldEditMode.CreditsAdd;
        credits.Credits.Add(new Credit("Jim Lee", "Penciller", true));
        model.Touch(MetadataField.Credits);
        var add = model.BuildSpec().Edits[0];
        Assert.Equal("Jim Lee", Assert.Single(add.Credits).Person);

        credits.Mode = FieldEditMode.CreditsRemove;
        credits.RemovePerson = " Jim Lee ";
        credits.RemoveRole = "  ";
        var remove = model.BuildSpec().Edits[0];
        Assert.Equal("Jim Lee", remove.RemovePerson);
        Assert.Null(remove.RemoveRole);
    }

    [Fact]
    public void SearchReplaceKeepsFindReplaceAndRegexFlag()
    {
        var model = Model(Md("A"));
        var title = model.Get(MetadataField.Title);
        title.Mode = FieldEditMode.SearchReplace;
        title.Find = "(\\d+)";
        title.Replace = "#$1";
        title.IsRegex = true;
        model.Touch(MetadataField.Title);

        var edit = model.BuildSpec().Edits[0];
        Assert.Equal(("(\\d+)", "#$1", true), (edit.Find, edit.Replace, edit.IsRegex));
    }

    [Fact]
    public void CounterOptionsAppearOnlyWhenAnEditUsesN()
    {
        var model = Model(Md("A"), Md("B"));
        var title = model.Get(MetadataField.Title);
        title.Value = "Plain";
        model.Touch(MetadataField.Title);
        Assert.False(model.UsesCounter);

        title.Value = "Teil {n:03}";
        Assert.True(model.UsesCounter);

        model.Reset(MetadataField.Title);
        Assert.False(model.UsesCounter);
    }

    [Fact]
    public void LoadSpecRestoresTouchedFieldsAndCounterAndResetsTheRest()
    {
        var model = Model(Md("A"), Md("B"));
        model.Get(MetadataField.Publisher).Value = "Stale";
        model.Touch(MetadataField.Publisher);
        var spec = new BulkEditSpec
        {
            Counter = new CounterOptions { Start = 25, Step = 5, Order = CounterOrder.FileName, RestartPer = CounterRestart.PerSeries },
            Edits = [new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = "Band {n}" }, new FieldEdit { Field = MetadataField.Tags, Mode = FieldEditMode.ListAdd, ListItems = ["x", "y"] }],
        };

        model.LoadSpec(spec);

        Assert.False(model.Get(MetadataField.Publisher).Touched);
        Assert.Equal("Band {n}", model.Get(MetadataField.Title).Value);
        Assert.Equal("x\ny", model.Get(MetadataField.Tags).ListText);
        Assert.Equal((25, 5, CounterOrder.FileName, CounterRestart.PerSeries), (model.Counter.Start, model.Counter.Step, model.Counter.Order, model.Counter.RestartPer));
        var roundTrip = model.BuildSpec();
        Assert.Equal(2, roundTrip.Edits.Count);
        Assert.Equal(["x", "y"], roundTrip.Edits.Single(e => e.Field == MetadataField.Tags).ListItems);
    }

    [Fact]
    public void LoadSpecIgnoresFieldsThatAreNoLongerEditable()
    {
        var model = Model(Md("A"));
        model.LoadSpec(new BulkEditSpec { Edits = [new FieldEdit { Field = MetadataField.Pages, Mode = FieldEditMode.Set, Value = "x" }, new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.ListAdd }] });

        Assert.False(model.HasChanges);
    }

    [Theory]
    [InlineData("abc", 1, 1, "n", "a{n}bc", 4)]
    [InlineData("abc", 0, 0, "series", "{series}abc", 8)]
    [InlineData("abc", 3, 3, "ext", "abc{ext}", 8)]
    [InlineData("abcdef", 1, 4, "n", "a{n}ef", 4)]
    [InlineData("abc", -1, -1, "n", "abc{n}", 6)]
    [InlineData("abc", 9, 9, "n", "abc{n}", 6)]
    [InlineData("", 0, 0, "n", "{n}", 3)]
    [InlineData(null, 0, 0, "n", "{n}", 3)]
    public void VariablesAreInsertedAtTheCursor(string? text, int start, int end, string variable, string expected, int cursor)
    {
        Assert.Equal((expected, cursor), BulkEditModel.InsertVariable(text, start, end, variable));
    }

    [Fact]
    public void VariableMenuOffersTheEvaluatorVariables()
    {
        Assert.Contains("n", BulkEditEvaluator.AvailableVariables);
        Assert.Contains("fn.issue", BulkEditEvaluator.AvailableVariables);
        Assert.Contains("series", BulkEditEvaluator.AvailableVariables);
    }

    [Fact]
    public void ModeLabelsAreGerman()
    {
        Assert.Equal("Wert wählen", BulkEditModel.ModeLabel(FieldEditMode.Set, MetadataFieldKind.Choice));
        Assert.Equal("Setzen", BulkEditModel.ModeLabel(FieldEditMode.Set, MetadataFieldKind.Text));
        Assert.Equal("Alle ersetzen", BulkEditModel.ModeLabel(FieldEditMode.CreditsReplaceAll, MetadataFieldKind.Credits));
        Assert.Equal("Je Ordner neu beginnen", BulkEditModel.RestartLabel(CounterRestart.PerFolder));
        Assert.Equal("Dateiname (natürlich)", BulkEditModel.OrderLabel(CounterOrder.FileName));
    }
}
