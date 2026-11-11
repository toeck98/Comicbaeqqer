using System.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Data;

/// <summary>SQL translation + evaluation of smart project definitions against a synthetic metadata index (plan 07 section 7.5).</summary>
public sealed class SmartProjectEvaluatorTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly SmartProjectEvaluator _evaluator;
    private readonly FixedTime _time = new(SmartData.Now);

    public SmartProjectEvaluatorTests()
    {
        _evaluator = new SmartProjectEvaluator(_f.Database, _time, _f.Index, null, null, NullLogger<SmartProjectEvaluator>.Instance, TimeSpan.FromMilliseconds(50));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _evaluator.Dispose();
        _f.Dispose();
    }

    private static FilterExpression C(FilterField f, FilterOperator op, string? v = null, string? v2 = null, params string[] values) =>
        FilterExpression.Condition(f, op, v, v2, values.Length == 0 ? null : values);

    private static IEnumerable<FilterExpression> Battery()
    {
        yield return FilterExpression.Everything;
        // text
        foreach (var op in new[] { FilterOperator.Is, FilterOperator.IsNot, FilterOperator.Contains, FilterOperator.DoesNotContain, FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Regex })
        {
            yield return C(FilterField.Series, op, op == FilterOperator.Regex ? "^bat.*$" : "man");
            yield return C(FilterField.Publisher, op, op == FilterOperator.Regex ? "^(dc|image)" : "Comics");
        }

        yield return C(FilterField.Series, FilterOperator.Is, "batman");
        yield return C(FilterField.Series, FilterOperator.Is, "ÜNÏCODE TALES");
        yield return C(FilterField.Series, FilterOperator.Contains, "ünï");
        yield return C(FilterField.Series, FilterOperator.Contains, "100%");
        yield return C(FilterField.Series, FilterOperator.Contains, "r_s");
        yield return C(FilterField.Series, FilterOperator.StartsWith, "the ");
        yield return C(FilterField.Series, FilterOperator.InList, values: ["batman", "x-men", "Zzz"]);
        yield return C(FilterField.Series, FilterOperator.NotInList, values: ["batman", "x-men"]);
        yield return C(FilterField.Series, FilterOperator.IsEmpty);
        yield return C(FilterField.Series, FilterOperator.IsNotEmpty);
        yield return C(FilterField.Title, FilterOperator.Contains, "Title 1");
        yield return C(FilterField.Language, FilterOperator.Is, "de");
        yield return C(FilterField.Language, FilterOperator.IsEmpty);
        yield return C(FilterField.AgeRating, FilterOperator.Is, "teen");
        yield return C(FilterField.Format, FilterOperator.StartsWith, "trade");
        yield return C(FilterField.ArchiveFormat, FilterOperator.Is, "rar");
        yield return C(FilterField.ReadErrorText, FilterOperator.Contains, "password");
        yield return C(FilterField.Root, FilterOperator.Is, "lib");
        yield return C(FilterField.Path, FilterOperator.StartsWith, "DC/Batman");
        yield return C(FilterField.Extension, FilterOperator.Is, "cbr");
        yield return C(FilterField.Extension, FilterOperator.InList, values: ["cbz", "zip"]);
        yield return C(FilterField.Extension, FilterOperator.IsNot, "cbz");
        yield return C(FilterField.FileName, FilterOperator.EndsWith, "5.cbz");
        yield return C(FilterField.FileName, FilterOperator.StartsWith, "file 0001");
        // lists
        yield return C(FilterField.Genre, FilterOperator.Is, "crime");
        yield return C(FilterField.Genre, FilterOperator.IsNot, "crime");
        yield return C(FilterField.Genre, FilterOperator.Contains, "hero");
        yield return C(FilterField.Genre, FilterOperator.DoesNotContain, "hero");
        yield return C(FilterField.Genre, FilterOperator.StartsWith, "sci");
        yield return C(FilterField.Genre, FilterOperator.EndsWith, "ern");
        yield return C(FilterField.Genre, FilterOperator.Regex, "^(horror|western)$");
        yield return C(FilterField.Genre, FilterOperator.InList, values: ["Horror", "Fantasy"]);
        yield return C(FilterField.Genre, FilterOperator.NotInList, values: ["Horror", "Fantasy"]);
        yield return C(FilterField.Genre, FilterOperator.IsEmpty);
        yield return C(FilterField.Genre, FilterOperator.IsNotEmpty);
        yield return C(FilterField.Tags, FilterOperator.Is, "must read");
        yield return C(FilterField.Characters, FilterOperator.Is, "joker");
        yield return C(FilterField.Characters, FilterOperator.Contains, "man");
        yield return C(FilterField.Teams, FilterOperator.IsNotEmpty);
        yield return C(FilterField.Locations, FilterOperator.EndsWith, "polis");
        yield return C(FilterField.StoryArc, FilterOperator.Is, "hush");
        // credits
        yield return C(FilterField.Contributor, FilterOperator.Is, "tim sale");
        yield return C(FilterField.Contributor, FilterOperator.Is, "Tim Sale", "writer");
        yield return C(FilterField.Contributor, FilterOperator.Is, null, "Colorist");
        yield return C(FilterField.Contributor, FilterOperator.Contains, "loeb");
        yield return C(FilterField.Contributor, FilterOperator.Contains, "lee", "Editor");
        yield return C(FilterField.Contributor, FilterOperator.Contains, null, "writ");
        yield return C(FilterField.Contributor, FilterOperator.Is, "zoë quinn");
        yield return C(FilterField.Contributor, FilterOperator.Regex, "^(alan|jack)");
        yield return C(FilterField.Contributor, FilterOperator.IsEmpty);
        yield return C(FilterField.Contributor, FilterOperator.IsNotEmpty);
        // numbers
        foreach (var op in new[] { FilterOperator.Is, FilterOperator.IsNot, FilterOperator.GreaterThan, FilterOperator.GreaterOrEqual, FilterOperator.LessThan, FilterOperator.LessOrEqual })
        {
            yield return C(FilterField.Year, op, "1990");
            yield return C(FilterField.Number, op, "12");
            yield return C(FilterField.PageCount, op, "32");
        }

        yield return C(FilterField.Year, FilterOperator.Between, "1980", "1999");
        yield return C(FilterField.Year, FilterOperator.Between, "1999", "1980");
        yield return C(FilterField.Year, FilterOperator.InList, values: ["1990", "2000", "2010"]);
        yield return C(FilterField.Month, FilterOperator.Is, "10");
        yield return C(FilterField.Year, FilterOperator.IsEmpty);
        yield return C(FilterField.Number, FilterOperator.IsNotEmpty);
        yield return C(FilterField.FileSize, FilterOperator.GreaterThan, "100000000");
        yield return C(FilterField.PageCount, FilterOperator.Between, "5", "600");
        // dates
        yield return C(FilterField.Modified, FilterOperator.InLastDays, "30");
        yield return C(FilterField.Modified, FilterOperator.Before, "2026-01-01");
        yield return C(FilterField.Modified, FilterOperator.After, "2026-01-01");
        yield return C(FilterField.Modified, FilterOperator.Is, "2026-09-16");
        yield return C(FilterField.Modified, FilterOperator.Between, "2026-03-01", "2026-04-30");
        yield return C(FilterField.Added, FilterOperator.InLastDays, "100");
        yield return C(FilterField.Added, FilterOperator.IsEmpty);
        yield return C(FilterField.Added, FilterOperator.Before, "2025-01-01");
        // bool
        foreach (var f in new[] { FilterField.HasComicInfo, FilterField.HasSourceId, FilterField.ReadError, FilterField.ReadOnly, FilterField.ExtensionMismatch, FilterField.HasFrontCover })
        {
            yield return C(f, FilterOperator.Is, "true");
            yield return C(f, FilterOperator.Is, "false");
            yield return C(f, FilterOperator.IsNot, "true");
        }

        // groups, negation, nesting
        yield return FilterExpression.And(C(FilterField.Series, FilterOperator.Contains, "man"), C(FilterField.Year, FilterOperator.GreaterThan, "1990"));
        yield return FilterExpression.Or(C(FilterField.Series, FilterOperator.Is, "batman"), C(FilterField.Genre, FilterOperator.Is, "horror"));
        yield return FilterExpression.Not(FilterExpression.Or(C(FilterField.Series, FilterOperator.Is, "batman"), C(FilterField.Genre, FilterOperator.Is, "horror")));
        yield return FilterExpression.Not(FilterExpression.And(C(FilterField.Series, FilterOperator.Regex, "man"), C(FilterField.Year, FilterOperator.LessThan, "2000")));
        yield return FilterExpression.And(
            FilterExpression.Or(C(FilterField.Publisher, FilterOperator.Is, "DC Comics"), C(FilterField.Publisher, FilterOperator.Is, "Marvel")),
            FilterExpression.Not(FilterExpression.And(C(FilterField.Genre, FilterOperator.Is, "crime"), C(FilterField.Language, FilterOperator.Is, "en"))),
            C(FilterField.ReadError, FilterOperator.Is, "false"));
        yield return FilterExpression.Not(FilterExpression.Not(C(FilterField.Series, FilterOperator.Regex, "^x")));
        yield return FilterExpression.Not(C(FilterField.Series, FilterOperator.Regex, "^x"));
        yield return FilterExpression.Or(C(FilterField.Contributor, FilterOperator.Contains, "lee", "Editor"), FilterExpression.Not(C(FilterField.Year, FilterOperator.Is, "1990")));
        yield return FilterExpression.Not(FilterExpression.Everything);
        foreach (var preset in FilterPresets.All)
        {
            yield return preset.Filter;
        }
    }

    [Fact]
    public async Task SqlSelectionAgreesWithTheEvaluatorForTheWholeBattery()
    {
        var entries = SmartData.Build(4000);
        await _f.Index.StoreManyAsync(entries, Ct);
        var failures = new List<string>();
        var checkedFilters = 0;
        var exactFilters = 0;
        foreach (var filter in Battery())
        {
            checkedFilters++;
            var compiled = FilterEvaluator.Compile(filter);
            var expected = entries.Where(e => compiled.Matches(FilterItemMapper.From(e), SmartData.Now))
                .Select(e => e.Location.RelativePath).Order(StringComparer.Ordinal).ToArray();
            var definition = new SmartProjectDefinition { Filter = filter, Sort = [new SmartSortKey(FilterField.Path)] };

            var result = await _evaluator.EvaluateAsync(definition, null, Ct);
            var actual = result.Hits.Select(h => h.Location.RelativePath).Order(StringComparer.Ordinal).ToArray();
            if (!expected.SequenceEqual(actual))
            {
                failures.Add($"EVALUATE {filter.ToJson()}: expected {expected.Length}, got {actual.Length}");
            }

            var count = await _evaluator.CountAsync(definition, null, Ct);
            if (count != expected.Length)
            {
                failures.Add($"COUNT {filter.ToJson()}: expected {expected.Length}, got {count}");
            }

            // A filter flagged exact must select exactly the right rows in SQL alone.
            var sql = SmartFilterSql.Translate(filter, [], SmartData.Now);
            if (sql.Exact)
            {
                exactFilters++;
                var sqlCount = Convert.ToInt32(await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index WHERE detail_level >= 1 AND (" + Inline(sql) + ")"), System.Globalization.CultureInfo.InvariantCulture);
                if (sqlCount != expected.Length)
                {
                    failures.Add($"EXACT-SQL {filter.ToJson()}: expected {expected.Length}, SQL {sqlCount}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(10)));
        Assert.True(checkedFilters > 120, "battery too small: " + checkedFilters);
        Assert.True(exactFilters > 80, "too few exactly translated filters: " + exactFilters);
    }

    private static string Inline(SqlFilter sql)
    {
        var text = sql.Where;
        foreach (var (name, value) in sql.Parameters.OrderByDescending(p => p.Key.Length))
        {
            var literal = value switch
            {
                string s => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'",
                double d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
            };
            text = text.Replace(name, literal, StringComparison.Ordinal);
        }

        return text;
    }

    [Fact]
    public async Task SupersetPropertyHoldsForEveryOutcome()
    {
        // The SQL part alone (without the in-memory check) never loses a matching row, exact or not.
        var entries = SmartData.Build(3000, seed: 7);
        await _f.Index.StoreManyAsync(entries, Ct);
        foreach (var filter in Battery())
        {
            var compiled = FilterEvaluator.Compile(filter);
            var expected = entries.Count(e => compiled.Matches(FilterItemMapper.From(e), SmartData.Now));
            var sql = SmartFilterSql.Translate(filter, [], SmartData.Now);
            var sqlCount = Convert.ToInt32(await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index WHERE " + Inline(sql)), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(sqlCount >= expected, $"SQL lost rows for {filter.ToJson()}: SQL {sqlCount} < expected {expected}");
            if (sql.Exact)
            {
                Assert.Equal(expected, sqlCount);
            }
        }
    }

    [Fact]
    public async Task ScopeRestrictsToRootsAndFolders()
    {
        var lib = SmartData.Build(1500, "Lib", seed: 1);
        var lib2 = SmartData.Build(500, "Lib2", seed: 2);
        await _f.Index.StoreManyAsync([.. lib, .. lib2], Ct);

        async Task<string[]> Run(params SmartScopeEntry[] scope) =>
            [.. (await _evaluator.EvaluateAsync(new SmartProjectDefinition { Scope = scope }, null, Ct)).Hits.Select(h => h.Location.RootName + ":" + h.Location.RelativePath)];

        Assert.Equal(2000, (await Run()).Length);
        Assert.Equal(1500, (await Run(new SmartScopeEntry("lib"))).Length);
        Assert.Equal(500, (await Run(new SmartScopeEntry("LIB2", "", true))).Length);

        var rootOnly = await Run(new SmartScopeEntry("Lib", "", false));
        Assert.Equal(lib.Count(e => !e.Location.RelativePath.Contains('/')), rootOnly.Length);

        var recursive = await Run(new SmartScopeEntry("Lib", "DC/Batman", true));
        Assert.Equal(lib.Count(e => e.Location.RelativePath.StartsWith("DC/Batman/", StringComparison.Ordinal)), recursive.Length);
        Assert.Contains(recursive, p => p.Contains("Annuals", StringComparison.Ordinal));

        var flat = await Run(new SmartScopeEntry("Lib", "DC/Batman", false));
        Assert.Equal(lib.Count(e => e.Location.RelativePath.StartsWith("DC/Batman/", StringComparison.Ordinal) && e.Location.RelativePath.IndexOf('/', 11) < 0), flat.Length);
        Assert.DoesNotContain(flat, p => p.Contains("Annuals", StringComparison.Ordinal));

        var two = await Run(new SmartScopeEntry("Lib", "Marvel", true), new SmartScopeEntry("Lib2", "Misc", false));
        Assert.Equal(
            lib.Count(e => e.Location.RelativePath.StartsWith("Marvel/", StringComparison.Ordinal)) + lib2.Count(e => e.Location.RelativePath.StartsWith("Misc/", StringComparison.Ordinal)),
            two.Length);

        // A folder name is a path prefix with separator: "DC" must not match "DCX/...".
        await _f.Index.StoreManyAsync([SmartData.Build(1, "Lib", 9)[0] with { Location = new FileLocation("Lib", "DCX/a.cbz") }], Ct);
        Assert.DoesNotContain(await Run(new SmartScopeEntry("Lib", "DC", true)), p => p.Contains("DCX", StringComparison.Ordinal));
        Assert.Empty(await Run(new SmartScopeEntry("Nope")));
    }

    [Fact]
    public async Task ScopeAndFilterCombine()
    {
        var entries = SmartData.Build(2000, seed: 3);
        await _f.Index.StoreManyAsync(entries, Ct);
        var definition = new SmartProjectDefinition
        {
            Filter = C(FilterField.Year, FilterOperator.GreaterThan, "2000"),
            Scope = [new SmartScopeEntry("Lib", "Marvel", true)],
        };
        var expected = entries.Count(e => e.Location.RelativePath.StartsWith("Marvel/", StringComparison.Ordinal) && e.Year > 2000);
        Assert.Equal(expected, (await _evaluator.EvaluateAsync(definition, null, Ct)).Hits.Count);
        Assert.Equal(expected, await _evaluator.CountAsync(definition, null, Ct));
    }

    [Fact]
    public async Task SortsNaturallyByDefaultAndByGivenKeys()
    {
        var rows = new[] { ("Batman", "10", 1990), ("Batman", "2", 1990), ("Alpha 10", "1", 2000), ("Alpha 9", "1", 2000), ("Batman", "2", 1980) }
            .Select((r, i) => SmartData.Build(1, seed: i)[0] with
            {
                Location = new FileLocation("Lib", $"f{i}.cbz"),
                Series = r.Item1,
                Issue = r.Item2,
                IssueNumber = double.Parse(r.Item2, System.Globalization.CultureInfo.InvariantCulture),
                Year = r.Item3,
                ReadError = null,
            }).ToList();
        await _f.Index.StoreManyAsync(rows, Ct);

        var byDefault = await _evaluator.EvaluateAsync(new SmartProjectDefinition(), null, Ct);
        Assert.Equal(["f3.cbz", "f2.cbz", "f4.cbz", "f1.cbz", "f0.cbz"], byDefault.Hits.Select(h => h.Location.RelativePath));

        var byYearDesc = await _evaluator.EvaluateAsync(new SmartProjectDefinition { Sort = [new SmartSortKey(FilterField.Year, true), new SmartSortKey(FilterField.Number)] }, null, Ct);
        Assert.Equal([2000, 2000, 1990, 1990, 1980], byYearDesc.Hits.Select(h => h.Year!.Value));

        var grouped = await _evaluator.EvaluateAsync(new SmartProjectDefinition { GroupBy = FilterField.Series }, null, Ct);
        Assert.Equal([new SmartProjectGroup("Alpha 9", 1), new SmartProjectGroup("Alpha 10", 1), new SmartProjectGroup("Batman", 3)], grouped.Groups);
    }

    [Fact]
    public async Task InvalidDefinitionsAreRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _evaluator.EvaluateAsync(new SmartProjectDefinition { Filter = C(FilterField.Series, FilterOperator.Regex, "([") }, null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _evaluator.CountAsync(new SmartProjectDefinition { Sort = [new SmartSortKey(FilterField.Genre)] }, null, Ct));
    }

    [Fact]
    public async Task RegexAgainstCatastrophicBacktrackingTimesOutPerRow()
    {
        var evil = SmartData.Build(40, seed: 5).Select(e => e with { Title = new string('a', 40) + "!" }).ToList();
        await _f.Index.StoreManyAsync(evil, Ct);
        var definition = new SmartProjectDefinition { Filter = C(FilterField.Title, FilterOperator.Regex, "^(a+)+$") };
        var sw = Stopwatch.StartNew();
        var result = await _evaluator.EvaluateAsync(definition, null, Ct);
        Assert.Empty(result.Hits);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), "regex timeout did not protect: " + sw.Elapsed);
    }

    [Fact]
    public async Task LastStatusFilterUsesTheSuppliedStatuses()
    {
        var entries = SmartData.Build(50, seed: 11);
        await _f.Index.StoreManyAsync(entries, Ct);
        var statuses = new Dictionary<FileLocation, string>(FileLocation.Comparer)
        {
            [entries[0].Location] = "Failure",
            [entries[1].Location] = "Success",
            [entries[2].Location] = "Failure",
        };
        var definition = new SmartProjectDefinition { Filter = C(FilterField.LastStatus, FilterOperator.Is, "failure") };
        Assert.Equal(2, (await _evaluator.EvaluateAsync(definition, statuses, Ct)).Hits.Count);
        Assert.Equal(2, await _evaluator.CountAsync(definition, statuses, Ct));
        Assert.Empty((await _evaluator.EvaluateAsync(definition, null, Ct)).Hits);
        var none = new SmartProjectDefinition { Filter = C(FilterField.LastStatus, FilterOperator.IsEmpty) };
        Assert.Equal(47, (await _evaluator.EvaluateAsync(none, statuses, Ct)).Hits.Count);
    }

    [Fact]
    public async Task RowsOfTheOldSchemaAreSkippedAndReindexed()
    {
        var entries = SmartData.Build(10, seed: 13);
        await _f.Index.StoreManyAsync(entries, Ct);
        // Make two rows look like they were written before schema version 2; one of them exists on disk, the other does not.
        var existing = _f.BuildZip("old/a.cbz", 2, ("Series", "Old"));
        var rows = new[] { new FileLocation("Lib", "old/a.cbz"), new FileLocation("Lib", "old/gone.cbz") };
        await _f.Index.StoreManyAsync([.. rows.Select(l => entries[0] with { Location = l, Version = new FileVersion(1, DateTime.UtcNow) })], Ct);
        await _f.ScalarAsync("UPDATE metadata_index SET detail_level = 0 WHERE relative_path LIKE 'old/%'");

        var queue = Substitute.For<IIndexingQueue>();
        using var evaluator = new SmartProjectEvaluator(_f.Database, _time, null, queue, _f.Policy, NullLogger<SmartProjectEvaluator>.Instance);
        var result = await evaluator.EvaluateAsync(new SmartProjectDefinition(), null, Ct);
        Assert.Equal(10, result.Hits.Count);
        Assert.Equal(2, result.PendingReindex);

        // The background upgrade requests the existing file with background priority and drops the row of the vanished file.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (queue.ReceivedCalls().Count() == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25, Ct);
        }

        queue.Received(1).Request(Arg.Is<IEnumerable<string>>(p => p.Single() == existing), IndexPriority.Background, Arg.Any<CancellationToken>());
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index WHERE relative_path = 'old/gone.cbz'"));
        // The remaining stale row is invalidated so the queue really re-reads it.
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index WHERE relative_path = 'old/a.cbz' AND mtime_utc LIKE '0001-%'"));

        // Re-indexing the file writes a complete row.
        await _f.Index.IndexFileAsync(existing, Ct);
        Assert.Equal("2", await _f.ScalarAsync("SELECT detail_level FROM metadata_index WHERE relative_path = 'old/a.cbz'"));
        Assert.Equal(0, (await _evaluator.EvaluateAsync(new SmartProjectDefinition(), null, Ct)).PendingReindex);
    }

    [Fact]
    public async Task IndexedFilesCarryAllFilterFields()
    {
        var path = _f.BuildZip(
            "real/b.cbz",
            3,
            ("Series", "Batman"),
            ("Number", "12.5"),
            ("Year", "1996"),
            ("Month", "10"),
            ("Publisher", "DC Comics"),
            ("Imprint", "Vertigo"),
            ("Genre", "Crime, Superhero"),
            ("Characters", "Batman, Catwoman"),
            ("Teams", "Bat Family"),
            ("Locations", "Gotham"),
            ("StoryArc", "Long Halloween"),
            ("Tags", "classic"),
            ("Writer", "Jeph Loeb"),
            ("Penciller", "Tim Sale"),
            ("LanguageISO", "en"),
            ("AgeRating", "Teen"),
            ("Format", "Trade Paperback"));
        var entry = await _f.Index.IndexFileAsync(path, Ct);
        Assert.Equal(10, entry.Month);
        Assert.Equal("Vertigo", entry.Imprint);
        Assert.Contains("Crime", entry.Genres);
        Assert.Contains("Catwoman", entry.Characters);
        Assert.Equal(["Bat Family"], entry.Teams);
        Assert.Equal(["Gotham"], entry.Locations);
        Assert.Equal(["Long Halloween"], entry.StoryArcs);
        Assert.Contains(new FilterCredit("Jeph Loeb", "Writer"), entry.Credits);
        Assert.Equal("en", entry.Language);
        Assert.Equal("Teen", entry.AgeRating);
        Assert.Equal("Trade Paperback", entry.ComicFormat);
        Assert.Equal(12.5, entry.IssueNumber);
        Assert.False(entry.ReadOnly);
        Assert.NotNull(entry.CreatedUtc);

        var viaGet = (await _f.Index.GetAsync([(entry.Location, entry.Version)], Ct))[entry.Location];
        Assert.Equal(entry.Genres, viaGet.Genres);
        Assert.Equal(entry.Credits, viaGet.Credits);
        Assert.Equal(entry.CreatedUtc, viaGet.CreatedUtc);

        var definition = new SmartProjectDefinition
        {
            Filter = FilterExpression.And(
                C(FilterField.Genre, FilterOperator.Is, "crime"),
                C(FilterField.Contributor, FilterOperator.Is, "tim sale", "Penciller"),
                C(FilterField.Number, FilterOperator.Between, "12", "13"),
                C(FilterField.Imprint, FilterOperator.Is, "vertigo")),
        };
        var hits = (await _evaluator.EvaluateAsync(definition, null, Ct)).Hits;
        Assert.Equal("real/b.cbz", Assert.Single(hits).Location.RelativePath);
    }

    [Fact]
    public async Task IndexChangesRaiseHitsChangedForTrackedProjects()
    {
        var entries = SmartData.Build(20, seed: 17).Select(e => e with { Publisher = "Other" }).ToList();
        await _f.Index.StoreManyAsync(entries, Ct);
        var id = Guid.NewGuid();
        var definition = new SmartProjectDefinition { Filter = C(FilterField.Publisher, FilterOperator.Is, "Brand New") };
        Assert.Equal(0, await _evaluator.GetHitCountAsync(id, definition, null, Ct));

        var changed = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        _evaluator.HitsChanged += p => changed.TrySetResult(p);

        await _f.Index.StoreManyAsync([entries[0] with { Publisher = "Brand New" }], Ct);
        Assert.Equal(id, await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(1, await _evaluator.GetHitCountAsync(id, definition, null, Ct));

        // Unrelated changes do not raise the event again.
        var again = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        _evaluator.HitsChanged += p => again.TrySetResult(p);
        await _f.Index.StoreManyAsync([entries[1] with { Title = "irrelevant" }], Ct);
        await Task.Delay(400, Ct);
        await _evaluator.RefreshNowAsync();
        Assert.False(again.Task.IsCompleted);

        // Swapping one member for another (same count) is noticed.
        var swapped = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        _evaluator.HitsChanged += p => swapped.TrySetResult(p);
        await _f.Index.StoreManyAsync([entries[0] with { Publisher = "Other" }, entries[2] with { Publisher = "Brand New" }], Ct);
        await swapped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        _evaluator.Forget(id);
    }

    [Fact]
    public async Task DeletedFilesDisappearFromHits()
    {
        var path = _f.BuildZip("del/x.cbz", 2, ("Series", "Vanishing"));
        await _f.Index.IndexFileAsync(path, Ct);
        var definition = new SmartProjectDefinition { Filter = C(FilterField.Series, FilterOperator.Is, "vanishing") };
        Assert.Single((await _evaluator.EvaluateAsync(definition, null, Ct)).Hits);
        await _f.Index.InvalidateAsync(new FileLocation("Lib", "del/x.cbz"), Ct);
        Assert.Equal(0, await _evaluator.CountAsync(definition, null, Ct));
    }

    // ---- performance ----

    [Fact]
    public async Task LargeSyntheticIndexIsEvaluatedFast()
    {
        const int Rows = 100_000;
        var entries = SmartData.Build(Rows, seed: 99);
        var insert = Stopwatch.StartNew();
        await _f.Index.StoreManyAsync(entries, Ct);
        insert.Stop();

        var exactFilter = FilterExpression.And(
            C(FilterField.Year, FilterOperator.Between, "1980", "2010"),
            C(FilterField.Publisher, FilterOperator.Is, "Marvel"),
            FilterExpression.Not(C(FilterField.ReadError, FilterOperator.Is, "true")));
        var mixedFilter = FilterExpression.And(
            C(FilterField.Series, FilterOperator.Contains, "man"),
            C(FilterField.Genre, FilterOperator.Is, "crime"),
            C(FilterField.Title, FilterOperator.Regex, @"Title \d{2}$"),
            C(FilterField.PageCount, FilterOperator.GreaterThan, "20"));

        foreach (var (filter, limit) in new[] { (exactFilter, 3.0), (mixedFilter, 6.0), (FilterPresets.Find("no-front-cover")!.Filter, 6.0) })
        {
            var compiled = FilterEvaluator.Compile(filter);
            var expected = entries.Count(e => compiled.Matches(FilterItemMapper.From(e), SmartData.Now));
            var definition = new SmartProjectDefinition { Filter = filter, Scope = [] };

            var count = Stopwatch.StartNew();
            var counted = await _evaluator.CountAsync(definition, null, Ct);
            count.Stop();
            Assert.Equal(expected, counted);
            Assert.True(count.Elapsed.TotalSeconds < limit, $"count took {count.Elapsed}");

            var evaluate = Stopwatch.StartNew();
            var result = await _evaluator.EvaluateAsync(definition, null, Ct);
            evaluate.Stop();
            Assert.Equal(expected, result.Hits.Count);
            Assert.True(evaluate.Elapsed.TotalSeconds < limit * 2, $"evaluation took {evaluate.Elapsed}");
        }

        // Cached hit count of an unchanged index is (nearly) free.
        var id = Guid.NewGuid();
        await _evaluator.GetHitCountAsync(id, new SmartProjectDefinition { Filter = exactFilter }, null, Ct);
        var cached = Stopwatch.StartNew();
        await _evaluator.GetHitCountAsync(id, new SmartProjectDefinition { Filter = exactFilter }, null, Ct);
        Assert.True(cached.Elapsed.TotalMilliseconds < 200, $"cached count took {cached.Elapsed}");
        _evaluator.Forget(id);
    }
}
