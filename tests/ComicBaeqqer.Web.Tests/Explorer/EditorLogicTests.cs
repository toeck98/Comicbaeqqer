using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Web.Components.Editor;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Form model, validation and credit list logic of the metadata editor (spec 08 §1.2-§1.6, §1.11, §7).</summary>
public sealed class EditFormModelTests
{
    private static GenericMetadata Full()
    {
        var md = new GenericMetadata
        {
            Series = "Batman",
            Issue = "12.1",
            Title = "Year One",
            Publisher = "DC Comics",
            Imprint = "Vertigo",
            Year = 2011,
            Month = 5,
            Day = 17,
            IssueCount = 52,
            Volume = 2,
            VolumeCount = 3,
            AlternateSeries = "Alt",
            AlternateNumber = "1A",
            AlternateCount = 4,
            Language = "en",
            Country = "Germany",
            Format = "TPB",
            Manga = "YesAndRightToLeft",
            BlackAndWhite = true,
            MaturityRating = "Teen",
            CriticalRating = 4.5m,
            Gtin = "9780306406157",
            ScanInfo = "scanned by x",
            Description = "A <b>raw</b> text",
            Notes = "n",
            Review = "r",
            MainCharacterOrTeam = "Batman",
            StoryArcs = ["Arc 1", "Arc 2"],
            StoryArcNumbers = ["1", "2"],
            SeriesGroups = ["Group"],
            WebLinks = [WebLink.TryParse("https://example.org/a")!],
        };
        md.Genres.AddRange(["Action", "Drama"]);
        md.Characters.AddRange(["Bruce", "Alfred"]);
        md.Teams.AddRange(["League"]);
        md.Locations.AddRange(["Gotham"]);
        md.Tags.AddRange(["t1", "t2"]);
        md.Credits.Add(new Credit("Frank Miller", "Writer", true, "en"));
        return md;
    }

    [Fact]
    public void RoundTripOfAFullyFilledModelIsValueEqual()
    {
        var md = Full();

        var back = EditFormModel.FromMetadata(md).ToMetadata(md);

        Assert.True(back.ValueEquals(md));
    }

    [Fact]
    public void FieldsWithoutAWidgetSurviveTheRoundTrip_GM04()
    {
        var md = Full();
        md.SeriesAliases.Add("Bat");
        md.TitleAliases.Add("Origin");
        md.IsVersionOf = "x";
        md.LastMark = "12";
        md.PageCount = 22;
        md.Price = 3.99m;
        md.Rights = "r";
        md.Identifier = "id";
        md.IssueId = "999";
        md.SeriesId = "42";
        md.Pages = [new PageInfo { ArchiveIndex = 0, DisplayIndex = 0, Type = PageType.FrontCover, Filename = "a.png" }];
        var form = EditFormModel.FromMetadata(md);
        form.Series = "Changed";

        var back = form.ToMetadata(md);

        Assert.Equal("Changed", back.Series);
        Assert.Equal(["Bat"], back.SeriesAliases);
        Assert.Equal(["Origin"], back.TitleAliases);
        Assert.Equal("x", back.IsVersionOf);
        Assert.Equal("12", back.LastMark);
        Assert.Equal(22, back.PageCount);
        Assert.Equal(3.99m, back.Price);
        Assert.Equal("r", back.Rights);
        Assert.Equal("id", back.Identifier);
        Assert.Equal("999", back.IssueId);
        Assert.Equal("42", back.SeriesId);
        Assert.Single(back.Pages);
    }

    [Fact]
    public void ToMetadataNeverModifiesThePreviousInstance()
    {
        var md = Full();
        var before = md.Clone();
        var form = EditFormModel.FromMetadata(md);
        form.Series = "x";
        form.Credits.Clear();
        form.Genres = "other";

        _ = form.ToMetadata(md);

        Assert.True(md.ValueEquals(before));
    }

    [Theory]
    [InlineData("12.1", "12.1")]
    [InlineData("1A", "1A")]
    [InlineData("  3 ", "3")]
    [InlineData("", null)]
    public void AlternateNumberIsFreeTextNormalisedLikeTheIssue_GM09(string typed, string? expected)
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.AlternateNumber = typed;

        var md = form.ToMetadata(null);

        Assert.Equal(expected, md.AlternateNumber);
        Assert.Empty(form.ParseErrors());
    }

    [Fact]
    public void HtmlLookingTextStaysRawText_GM14()
    {
        var md = new GenericMetadata { Description = "<p>Hello <i>world</i></p>", Notes = "a & b <script>" };

        var back = EditFormModel.FromMetadata(md).ToMetadata(md);

        Assert.Equal("<p>Hello <i>world</i></p>", back.Description);
        Assert.Equal("a & b <script>", back.Notes);
    }

    [Fact]
    public void TagsAcceptCommaAndLineSeparators_GM16()
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.Tags = "one, two\nthree\r\nfour,,  ,one";

        var md = form.ToMetadata(null);

        Assert.Equal(["one", "two", "three", "four"], md.Tags);
    }

    [Fact]
    public void CharactersTeamsLocationsAreOnePerLineAndDeduplicated()
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.Characters = "Bruce Wayne, Jr.\nAlfred\n\nAlfred";

        var md = form.ToMetadata(null);

        Assert.Equal(["Bruce Wayne, Jr.", "Alfred"], md.Characters);
    }

    [Fact]
    public void CommaInsideAListItemIsWarnedAboutButNeverBlocks_KI617()
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.Characters = "Wayne, Bruce";

        var issues = form.Validate(null);

        var issue = Assert.Single(issues, i => i.Field == MetadataField.Characters);
        Assert.False(issue.IsError);
    }

    [Theory]
    [InlineData("EN", "en")]
    [InlineData("eng", "en")]
    [InlineData("English", "en")]
    [InlineData("de", "de")]
    public void LanguageIsMatchedCaseInsensitivelyAndNormalised_GM03(string stored, string shown)
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata { Language = stored });

        Assert.Equal(shown, form.Language);
    }

    [Fact]
    public void UnknownLanguageCountryAndMangaValuesArePreserved_GM03()
    {
        var md = new GenericMetadata { Language = "Klingon (tlh)", Country = "Atlantis", Manga = "Maybe" };

        var back = EditFormModel.FromMetadata(md).ToMetadata(md);

        Assert.Equal("Klingon (tlh)", back.Language);
        Assert.Equal("Atlantis", back.Country);
        Assert.Equal("Maybe", back.Manga);
    }

    [Fact]
    public void CountryNameIsMatchedCaseInsensitively()
    {
        Assert.Equal("Germany", EditFormModel.FromMetadata(new GenericMetadata { Country = "germany" }).Country);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1x")]
    public void NonNumericTextInNumberFieldsIsAnErrorNotAnException(string typed)
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.Year = typed;
        form.IssueCount = typed;

        var issues = form.Validate(null);

        Assert.Contains(issues, i => i.Field == MetadataField.Year && i.IsError);
        Assert.Contains(issues, i => i.Field == MetadataField.IssueCount && i.IsError);
        Assert.Null(form.ToMetadata(null).Year);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData("4,5", 4.5)]
    [InlineData("3.25", 3.25)]
    public void CriticalRatingAcceptsBothSeparatorsAndZeroMeansEmpty(string typed, double? expected)
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.CriticalRating = typed;

        var rating = form.ToMetadata(null).CriticalRating;

        Assert.Equal(expected is null ? null : (decimal)expected, rating);
    }

    [Fact]
    public void RatingOutsideZeroToFiveIsAnError()
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.CriticalRating = "7";

        Assert.Contains(form.Validate(null), i => i.Field == MetadataField.CriticalRating && i.IsError);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.org/x")]
    public void InvalidWebLinkBlocksSavingWithAnInlineError_GM07(string link)
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.WebLinks = ["https://example.org", link];

        var issues = form.Validate(null);

        var issue = Assert.Single(issues, i => i.Field == MetadataField.WebLinks);
        Assert.True(issue.IsError);
        Assert.Contains("2", issue.Message);
        Assert.Equal(2, form.ToMetadata(null).WebLinks.Count); // the invalid text is kept, nothing is dropped silently
    }

    [Fact]
    public void ValidWebLinksAndBlankEntriesPass()
    {
        var form = EditFormModel.FromMetadata(new GenericMetadata());
        form.WebLinks = ["https://example.org/a", "", "example.org/b"];

        Assert.DoesNotContain(form.Validate(null), i => i.IsError);
        Assert.Equal(2, form.ToMetadata(null).WebLinks.Count);
    }

    [Theory]
    [InlineData(13, 1, true)]
    [InlineData(0, 12, false)]
    [InlineData(6, 31, false)]
    public void MonthAndDayRanges(int month, int day, bool monthError)
    {
        var md = new GenericMetadata { Month = month, Day = day };

        var issues = MetadataValidator.Validate(md);

        Assert.Equal(monthError, issues.Any(i => i.Field == MetadataField.Month && i.IsError));
    }

    [Fact]
    public void ImpossibleCalendarDateIsOnlyAWarning()
    {
        var issues = MetadataValidator.Validate(new GenericMetadata { Year = 2023, Month = 2, Day = 30 });

        var issue = Assert.Single(issues, i => i.Field == MetadataField.Day);
        Assert.False(issue.IsError);
    }

    [Fact]
    public void YearOutside1900To2099IsOnlyAWarning()
    {
        var issues = MetadataValidator.Validate(new GenericMetadata { Year = 1850 });

        Assert.Contains(issues, i => i.Field == MetadataField.Year && !i.IsError);
        Assert.DoesNotContain(issues, i => i.IsError);
    }

    [Theory]
    [InlineData("9780306406157", false)]
    [InlineData("12345", true)]
    [InlineData("", false)]
    public void InvalidGtinIsFlaggedButNeverBlocks(string gtin, bool invalid)
    {
        // never blocks, whatever the validator module state is
        Assert.DoesNotContain(MetadataValidator.Validate(new GenericMetadata { Gtin = gtin }), i => i.IsError);
        Assert.SkipWhen(GtinValidatorIsStubbed(), "wartet auf core-templates-renamer: GtinValidator");
        Assert.Equal(invalid, MetadataValidator.IsGtinInvalid(gtin));
    }

    [Fact]
    public void GtinCheckDegradesGracefullyWhileTheValidatorIsAStub()
    {
        // must never throw (NotImplementedException of the stub is swallowed -> no colouring)

        Assert.Null(Record.Exception(() => MetadataValidator.IsGtinInvalid("12345")));
        Assert.False(MetadataValidator.IsGtinInvalid(null));
        Assert.False(MetadataValidator.IsGtinInvalid("  "));
    }

    private static bool GtinValidatorIsStubbed()
    {
        try
        {
            ComicBaeqqer.Core.Gtin.GtinValidator.IsValid("0");
            return false;
        }
        catch (NotImplementedException)
        {
            return true;
        }
    }

    [Fact]
    public void StoredZeroValuesAreNotErrors()
    {
        Assert.Empty(MetadataValidator.Validate(new GenericMetadata { Year = 0, Month = 0, Volume = 0, IssueCount = 0 }));
    }

    [Fact]
    public void EmptyFormProducesAnEmptyModel()
    {
        Assert.True(new EditFormModel().ToMetadata(null).IsEmpty);
    }
}

/// <summary>Credit table operations (spec 08 §1.11, GM-05, GM-38, GM-39, GH #836).</summary>
public sealed class CreditListTests
{
    [Fact]
    public void DuplicateDetectionIsCaseAndUnicodeInsensitive()
    {
        var credits = new List<Credit> { new("José Muñoz", "Writer") };

        Assert.NotNull(CreditList.FindDuplicate(credits, new Credit("JOSÉ MUÑOZ", "writer")));
        Assert.Null(CreditList.FindDuplicate(credits, new Credit("José Muñoz", "Inker")));
    }

    [Fact]
    public void AddRejectsADuplicateAndReturnsTheExistingCredit()
    {
        var existing = new Credit("A", "Writer");
        var credits = new List<Credit> { existing };

        var dupe = CreditList.Add(credits, new Credit("a", "WRITER", true));

        Assert.Same(existing, dupe);
        Assert.Single(credits);
    }

    [Fact]
    public void MergeIntoKeepsOneCreditWithTheCombinedPrimaryFlagAndLanguage()
    {
        var existing = new Credit("A", "Writer");
        var credits = new List<Credit> { existing };

        CreditList.MergeInto(credits, existing, new Credit("A", "Writer", true, "de"));

        Assert.Single(credits);
        Assert.True(existing.Primary);
        Assert.Equal("de", existing.Language);
    }

    [Fact]
    public void AtMostOnePrimaryPerRole()
    {
        var first = new Credit("A", "Writer", true);
        var credits = new List<Credit> { first, new("C", "Inker", true) };

        CreditList.Add(credits, new Credit("B", "writer", true));

        Assert.False(first.Primary);
        Assert.True(credits[1].Primary); // other role untouched
        Assert.True(credits[2].Primary);
    }

    [Fact]
    public void EditingRowTwoIntoADuplicateOfRowFiveMergesTheRightRows_GM05()
    {
        var credits = new List<Credit>
        {
            new("P0", "Writer"), new("P1", "Writer"), new("P2", "Inker"), new("P3", "Writer"), new("P4", "Colorist"), new("P5", "Letterer"),
        };
        var target = credits[2];
        var dupe = credits[5];

        var result = CreditList.Replace(credits, target, new Credit("P5", "Letterer", true, "en"), mergeIntoDuplicate: true);

        Assert.Same(dupe, result);
        Assert.Equal(5, credits.Count);
        Assert.DoesNotContain(target, credits);
        Assert.Equal(["P0", "P1", "P3", "P4", "P5"], credits.Select(c => c.Person));
        Assert.True(dupe.Primary);
        Assert.Equal("en", dupe.Language);
    }

    [Fact]
    public void ReplaceWithoutMergeLeavesEverythingUntouchedWhenADuplicateExists()
    {
        var a = new Credit("A", "Writer");
        var b = new Credit("B", "Writer");
        var credits = new List<Credit> { a, b };

        var dupe = CreditList.Replace(credits, b, new Credit("A", "Writer"), mergeIntoDuplicate: false);

        Assert.Same(a, dupe);
        Assert.Equal("B", b.Person);
        Assert.Equal(2, credits.Count);
    }

    [Fact]
    public void ReplaceWithoutDuplicateOverwritesTheTargetInPlace()
    {
        var a = new Credit("A", "Writer");
        var credits = new List<Credit> { a };

        var dupe = CreditList.Replace(credits, a, new Credit("A2", "Inker", true, "fr"), mergeIntoDuplicate: false);

        Assert.Null(dupe);
        Assert.Equal(("A2", "Inker", true, "fr"), (a.Person, a.Role, a.Primary, a.Language));
    }

    [Theory]
    [InlineData("English", "en")]
    [InlineData("de", "de")]
    [InlineData("Klingon", "Klingon")]
    [InlineData("  ", "")]
    public void TypedLanguageTextDecidesTheResult_GM38(string typed, string expected)
    {
        var credit = ComicBaeqqer.Web.Components.Editor.EditorOptions.ResolveLanguageText(typed);

        Assert.Equal(expected, credit);
    }
}
