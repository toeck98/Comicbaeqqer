using System.Globalization;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.BulkEdit;

/// <summary>
/// Pure bulk edit evaluation (docs/plans/04-massenbearbeitung.md "Auswertung (Core)"): uses TemplateEngine in Value mode;
/// variable context per file = copy of the previous metadata + {filename} {ext} {folder} {share} + {fn.*} + {n} {total};
/// strict number/date validation (StrictNumbers, no "1,5" -> 15, SRC-16). No I/O, fully unit-testable. Module bulk-edit.
/// </summary>
public static class BulkEditEvaluator
{
    private static readonly string[] ExtraVariables = ["n", "n:03", "total", "filename", "ext", "folder", "share"];

    private static readonly string[] FnFields =
    [
        "alternate", "annual", "archive", "c2c", "fcbd", "issue", "issue_count", "publisher", "remainder", "series", "title",
        "volume", "volume_count", "year", "format",
    ];

    private static readonly HashSet<string> ExtraNames = new(["n", "total", "filename", "ext", "folder", "share"], StringComparer.Ordinal);

    private static readonly TemplateRenderOptions RenderOptions = new() { Mode = TemplateMode.Value, SmartCleanup = false, Culture = "" };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Validates a spec without files (syntax of templates/regex, field/mode compatibility). Empty = valid.</summary>
    public static IReadOnlyList<string> Validate(BulkEditSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return Prepare(spec).SpecErrors;
    }

    /// <summary>Evaluates the spec for all files: orders them per <see cref="CounterOptions"/>, assigns {n}, applies the edits.</summary>
    public static IReadOnlyList<BulkEditFileResult> Evaluate(IReadOnlyList<BulkEditFile> files, BulkEditSpec spec)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(spec);
        var prepared = Prepare(spec);
        var ordered = Order(files, spec.Counter);
        var total = files.Count;
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = new List<BulkEditFileResult>(total);
        var position = 0;
        foreach (var file in ordered)
        {
            position++;
            var key = spec.Counter.RestartPer switch
            {
                CounterRestart.PerFolder => "f:" + FolderKey(file),
                CounterRestart.PerSeries => "s:" + UnicodeText.NormFold(file.Metadata.Series ?? ""),
                _ => "",
            };
            counters.TryGetValue(key, out var index);
            counters[key] = index + 1;
            var number = unchecked(spec.Counter.Start + (index * spec.Counter.Step));
            results.Add(EvaluateFile(file, prepared, position, number, total));
        }

        return results;
    }

    /// <summary>
    /// Variables offered by the {x} menu (template fields + filename, ext, folder, share, fn.*, n, n:03, total), WITHOUT braces
    /// (the editor inserts "{" + name + "}").
    /// </summary>
    public static IReadOnlyList<string> AvailableVariables { get; } =
    [
        .. ExtraVariables,
        .. FnFields.Select(f => "fn." + f),
        .. TemplateEngine.KnownFieldNames.Where(n => n is not ("pages" or "is_empty")),
    ];

    // ------------------------------------------------------------------ preparation

    private sealed record PreparedEdit(FieldEdit Edit, bool Valid, Regex? Regex);

    private sealed record Prepared(IReadOnlyList<PreparedEdit> Edits, IReadOnlyList<string> SpecErrors);

    private static string Label(MetadataField field) => MetadataFieldInfo.Get(field).Label;

    private static Prepared Prepare(BulkEditSpec spec)
    {
        var errors = new List<string>();
        var edits = new List<PreparedEdit>();
        var seen = new HashSet<MetadataField>();
        foreach (var edit in spec.Edits)
        {
            var label = Label(edit.Field);
            var before = errors.Count;
            Regex? regex = null;
            if (!FieldEditModes.IsAllowed(edit.Field, edit.Mode))
            {
                errors.Add($"Feld „{label}“: Modus „{edit.Mode}“ ist nicht erlaubt.");
            }
            else
            {
                if (!seen.Add(edit.Field))
                {
                    errors.Add($"Feld „{label}“: mehrere Änderungen für dasselbe Feld.");
                }

                switch (edit.Mode)
                {
                    case FieldEditMode.Set:
                        CheckTemplate(label, edit.Value, errors);
                        break;
                    case FieldEditMode.SearchReplace:
                        if (string.IsNullOrEmpty(edit.Find))
                        {
                            errors.Add($"Feld „{label}“: Suchtext fehlt.");
                        }
                        else if (edit.IsRegex)
                        {
                            try
                            {
                                regex = new Regex(edit.Find, RegexOptions.CultureInvariant, RegexTimeout);
                            }
                            catch (ArgumentException ex)
                            {
                                errors.Add($"Feld „{label}“: ungültiger regulärer Ausdruck ({ex.Message}).");
                            }
                        }

                        CheckTemplate(label, edit.Replace, errors);
                        break;
                    case FieldEditMode.ListReplace:
                    case FieldEditMode.ListAdd:
                    case FieldEditMode.ListRemove:
                        foreach (var item in edit.ListItems)
                        {
                            CheckTemplate(label, item, errors);
                        }

                        break;
                    case FieldEditMode.CreditsAdd:
                    case FieldEditMode.CreditsReplaceAll:
                        foreach (var credit in edit.Credits)
                        {
                            CheckTemplate(label, credit.Person, errors);
                            CheckTemplate(label, credit.Role, errors);
                            CheckTemplate(label, credit.Language, errors);
                        }

                        break;
                    case FieldEditMode.CreditsRemove:
                        if (string.IsNullOrEmpty(edit.RemovePerson) && string.IsNullOrEmpty(edit.RemoveRole))
                        {
                            errors.Add($"Feld „{label}“: Person oder Rolle zum Entfernen fehlt.");
                        }

                        CheckTemplate(label, edit.RemovePerson, errors);
                        CheckTemplate(label, edit.RemoveRole, errors);
                        break;
                }
            }

            edits.Add(new PreparedEdit(edit, errors.Count == before, regex));
        }

        var distinct = errors.Distinct(StringComparer.Ordinal).ToList();
        return new Prepared(edits, distinct);
    }

    private static void CheckTemplate(string label, string? text, List<string> errors)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOfAny(['{', '}']) < 0)
        {
            return;
        }

        try
        {
            var parsed = TemplateEngine.Parse(text);
            CheckTokens(label, parsed.Tokens, errors, 0);
        }
        catch (TemplateException ex)
        {
            errors.Add($"Feld „{label}“: ungültige Vorlage „{text}“ ({ex.Message}).");
        }
    }

    private static void CheckTokens(string label, IReadOnlyList<TemplateToken> tokens, List<string> errors, int depth)
    {
        foreach (var token in tokens)
        {
            if (token.FieldName is { Length: > 0 } name && !IsKnownVariable(name))
            {
                errors.Add($"Feld „{label}“: unbekannte Variable „{{{name}}}“.");
            }

            if (token.FormatSpec is { Length: > 0 } spec && spec.Contains('{', StringComparison.Ordinal) && depth < 3)
            {
                try
                {
                    CheckTokens(label, TemplateEngine.Parse(spec).Tokens, errors, depth + 1);
                }
                catch (TemplateException ex)
                {
                    errors.Add($"Feld „{label}“: ungültiges Format „{spec}“ ({ex.Message}).");
                }
            }
        }
    }

    private static bool IsKnownVariable(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.StartsWith("fn.", StringComparison.Ordinal))
        {
            return FnFields.Contains(lower[3..], StringComparer.Ordinal);
        }

        var end = lower.IndexOfAny(['.', '[']);
        var first = end < 0 ? lower : lower[..end];
        return ExtraNames.Contains(first)
            || first.StartsWith("credit_", StringComparison.Ordinal)
            || TemplateEngine.KnownFieldNames.Contains(first, StringComparer.Ordinal);
    }

    // ------------------------------------------------------------------ ordering

    private static string FolderKey(BulkEditFile file) =>
        file.Location?.Parent is { } parent
            ? parent.RootName.ToLowerInvariant() + ":" + parent.RelativePath.ToLowerInvariant()
            : (System.IO.Path.GetDirectoryName(file.Path) ?? "").ToLowerInvariant();

    private static IReadOnlyList<BulkEditFile> Order(IReadOnlyList<BulkEditFile> files, CounterOptions options)
    {
        var byList = files.Select((f, i) => (File: f, Seq: i)).ToList();
        IOrderedEnumerable<(BulkEditFile File, int Seq)> ordered = options.Order switch
        {
            CounterOrder.FileName => byList.OrderBy(x => x, Comparer<(BulkEditFile File, int Seq)>.Create((a, b) =>
                PathText.NaturalCompare(System.IO.Path.GetFileName(a.File.Path), System.IO.Path.GetFileName(b.File.Path)))),
            CounterOrder.ReleaseDate => byList
                .OrderBy(x => x.File.Metadata.Year is > 0 ? 0 : 1)
                .ThenBy(x => x.File.Metadata.Year ?? 0)
                .ThenBy(x => x.File.Metadata.Month ?? 0)
                .ThenBy(x => x.File.Metadata.Day ?? 0),
            CounterOrder.IssueNumber => byList.OrderBy(x => x.File.Metadata.Issue, IssueNumberComparer.Instance),
            CounterOrder.ProjectOrder => byList
                .OrderBy(x => x.File.ProjectOrder is null ? 1 : 0)
                .ThenBy(x => x.File.ProjectOrder ?? 0),
            _ => byList.OrderBy(x => x.File.ListIndex),
        };

        return [.. ordered.ThenBy(x => x.File.ListIndex).ThenBy(x => x.Seq).Select(x => x.File)];
    }

    // ------------------------------------------------------------------ per file

    private sealed class FileContext
    {
        public required TemplateValues Values { get; init; }

        public required Dictionary<string, ParsedTemplate> Cache { get; init; }
    }

    private static BulkEditFileResult EvaluateFile(BulkEditFile file, Prepared prepared, int position, int number, int total)
    {
        var errors = new List<string>(prepared.SpecErrors);
        var old = file.Metadata.Clone();
        var result = file.Metadata.Clone();
        var context = new FileContext { Values = BuildValues(file, old, number, total), Cache = new Dictionary<string, ParsedTemplate>(StringComparer.Ordinal) };
        var changes = new List<FieldChange>();
        var touched = new HashSet<MetadataField>();
        foreach (var prep in prepared.Edits)
        {
            if (!prep.Valid)
            {
                continue;
            }

            try
            {
                ApplyEdit(prep, context, result, old);
                touched.Add(prep.Edit.Field);
            }
            catch (TemplateException ex)
            {
                errors.Add($"Feld „{Label(prep.Edit.Field)}“: {ex.Message}");
            }
            catch (EditException ex)
            {
                errors.Add($"Feld „{Label(prep.Edit.Field)}“: {ex.Message}");
            }
            catch (RegexMatchTimeoutException)
            {
                errors.Add($"Feld „{Label(prep.Edit.Field)}“: Zeitüberschreitung beim regulären Ausdruck.");
            }
        }

        if (touched.Contains(MetadataField.Year) || touched.Contains(MetadataField.Month) || touched.Contains(MetadataField.Day))
        {
            ValidateDate(result, touched, errors);
        }

        foreach (var field in touched)
        {
            var oldText = Display(old, field);
            var newText = Display(result, field);
            if (!string.Equals(oldText, newText, StringComparison.Ordinal))
            {
                changes.Add(new FieldChange(field, oldText, newText));
            }
        }

        return new BulkEditFileResult(file.Path, position, number, result, changes, errors.Distinct(StringComparer.Ordinal).ToList());
    }

    private static TemplateValues BuildValues(BulkEditFile file, GenericMetadata old, int number, int total)
    {
        var values = new TemplateValues().SetAll(TemplateEngine.BuildMetadataFields(old, 0, ""));
        var name = System.IO.Path.GetFileName(file.Path);
        var ext = System.IO.Path.GetExtension(name);
        values.Set("filename", System.IO.Path.GetFileNameWithoutExtension(name));
        values.Set("ext", ext.StartsWith('.') ? ext[1..] : ext);
        values.Set("folder", file.Location?.Parent?.Name ?? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file.Path) ?? ""));
        values.Set("share", file.Location?.RootName ?? "");
        values.Set("n", number);
        values.Set("total", total);
        var fn = file.ParsedFilename;
        values.Set("fn_alternate", fn?.Alternate);
        values.Set("fn_annual", fn?.Annual);
        values.Set("fn_archive", fn?.Archive);
        values.Set("fn_c2c", fn?.C2C);
        values.Set("fn_fcbd", fn?.Fcbd);
        values.Set("fn_issue", fn?.Issue);
        values.Set("fn_issue_count", fn?.IssueCount);
        values.Set("fn_publisher", fn?.Publisher);
        values.Set("fn_remainder", fn?.Remainder);
        values.Set("fn_series", fn?.Series);
        values.Set("fn_title", fn?.Title);
        values.Set("fn_volume", fn?.Volume);
        values.Set("fn_volume_count", fn?.VolumeCount);
        values.Set("fn_year", fn?.Year);
        values.Set("fn_format", fn?.Format);
        return values;
    }

    private sealed class EditException(string message) : Exception(message);

    private static string Render(string? text, FileContext context)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        if (text.IndexOfAny(['{', '}']) < 0)
        {
            return text;
        }

        if (!context.Cache.TryGetValue(text, out var parsed))
        {
            var raw = TemplateEngine.Parse(text);
            // "fn.x" cannot be resolved by the engine (attribute access on a plain object): rewrite to the flat key "fn_x".
            var tokens = raw.Tokens.Select(t => t.FieldName is { } f && f.StartsWith("fn.", StringComparison.OrdinalIgnoreCase)
                ? t with { FieldName = "fn_" + f[3..].ToLowerInvariant() }
                : t).ToList();
            parsed = new ParsedTemplate(text, tokens);
            context.Cache[text] = parsed;
        }

        return TemplateEngine.Render(parsed, context.Values, RenderOptions).Text;
    }

    private static void ApplyEdit(PreparedEdit prep, FileContext context, GenericMetadata result, GenericMetadata old)
    {
        var edit = prep.Edit;
        var kind = MetadataFieldInfo.Get(edit.Field).Kind;
        switch (edit.Mode)
        {
            case FieldEditMode.Clear:
                FieldAccess.Clear(result, edit.Field);
                break;
            case FieldEditMode.Set:
                FieldAccess.SetScalar(result, edit.Field, kind, Render(edit.Value, context));
                break;
            case FieldEditMode.SearchReplace:
            {
                var current = FieldAccess.GetScalarText(old, edit.Field) ?? "";
                var replacement = Render(edit.Replace, context);
                string replaced;
                if (prep.Regex is { } regex)
                {
                    replaced = regex.Replace(current, replacement);
                }
                else
                {
                    replaced = current.Replace(edit.Find!, replacement, StringComparison.Ordinal);
                }

                if (!string.Equals(replaced, current, StringComparison.Ordinal))
                {
                    FieldAccess.SetScalar(result, edit.Field, kind, replaced);
                }

                break;
            }

            case FieldEditMode.ListReplace:
            case FieldEditMode.ListAdd:
            case FieldEditMode.ListRemove:
                ApplyList(edit, context, result);
                break;
            default:
                ApplyCredits(edit, context, result);
                break;
        }
    }

    private static void ApplyList(FieldEdit edit, FileContext context, GenericMetadata result)
    {
        var items = edit.ListItems.Select(i => Render(i, context).Trim()).Where(i => i.Length > 0).ToList();
        var current = FieldAccess.GetList(result, edit.Field);
        var positional = edit.Field == MetadataField.StoryArcNumbers; // parallel to the story arcs: duplicates are meaningful
        List<string> next;
        switch (edit.Mode)
        {
            case FieldEditMode.ListReplace:
                next = positional ? items : DistinctFold(items);
                break;
            case FieldEditMode.ListAdd:
                next = [.. current];
                foreach (var item in items)
                {
                    if (positional || !next.Any(e => SameFold(e, item)))
                    {
                        next.Add(item);
                    }
                }

                break;
            default:
                next = [.. current.Where(e => !items.Any(i => SameFold(e, i)))];
                break;
        }

        FieldAccess.SetList(result, edit.Field, next);
    }

    private static void ApplyCredits(FieldEdit edit, FileContext context, GenericMetadata result)
    {
        if (edit.Mode == FieldEditMode.CreditsRemove)
        {
            var person = Render(edit.RemovePerson, context).Trim();
            var role = Render(edit.RemoveRole, context).Trim();
            if (person.Length == 0 && role.Length == 0)
            {
                return;
            }

            result.Credits.RemoveAll(c =>
                (person.Length == 0 || SameFold(c.Person, person)) && (role.Length == 0 || SameFold(c.Role, role)));
            return;
        }

        if (edit.Mode == FieldEditMode.CreditsReplaceAll)
        {
            result.Credits = [];
        }

        foreach (var credit in edit.Credits)
        {
            var person = Render(credit.Person, context).Trim();
            if (person.Length == 0)
            {
                continue;
            }

            result.AddCredit(new Credit(person, Render(credit.Role, context).Trim(), credit.Primary, Render(credit.Language, context).Trim()));
        }
    }

    private static bool SameFold(string a, string b) => UnicodeText.NormFold(a) == UnicodeText.NormFold(b);

    private static List<string> DistinctFold(IEnumerable<string> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. items.Where(i => seen.Add(UnicodeText.NormFold(i)))];
    }

    private static void ValidateDate(GenericMetadata md, HashSet<MetadataField> touched, List<string> errors)
    {
        var bad = false;
        if (touched.Contains(MetadataField.Year) && md.Year is { } year && (year < 1 || year > 9999))
        {
            errors.Add($"Jahr „{year}“ ist ungültig (1–9999).");
            bad = true;
        }

        if (touched.Contains(MetadataField.Month) && md.Month is { } month && (month < 1 || month > 12))
        {
            errors.Add($"Monat „{month}“ ist ungültig (1–12).");
            bad = true;
        }

        if (touched.Contains(MetadataField.Day) && md.Day is { } day && (day < 1 || day > 31))
        {
            errors.Add($"Tag „{day}“ ist ungültig (1–31).");
            bad = true;
        }

        if (!bad && md.Year is { } y && md.Month is { } m && md.Day is { } d && y is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d > DateTime.DaysInMonth(y, m))
        {
            errors.Add($"Datum {d}.{m}.{y} existiert nicht.");
        }
    }

    // ------------------------------------------------------------------ display

    /// <summary>
    /// Display text of a bulk-editable field exactly as shown in the preview "alt -> neu" (lists joined by ", ", credits by "; ",
    /// tri-state Ja/Nein); null when the field is empty.
    /// </summary>
    public static string? DisplayText(GenericMetadata metadata, MetadataField field)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return Display(metadata, field);
    }

    private static string? Display(GenericMetadata md, MetadataField field)
    {
        var kind = MetadataFieldInfo.Get(field).Kind;
        string? text;
        if (kind == MetadataFieldKind.Credits)
        {
            text = string.Join("; ", md.Credits.Select(c => c.ToString() + (c.Primary ? " [P]" : "")));
        }
        else if (FieldAccess.IsList(field))
        {
            text = string.Join(", ", FieldAccess.GetList(md, field));
        }
        else if (field == MetadataField.BlackAndWhite)
        {
            text = md.BlackAndWhite switch { true => "Ja", false => "Nein", _ => null };
        }
        else
        {
            text = FieldAccess.GetScalarText(md, field);
        }

        return string.IsNullOrEmpty(text) ? null : text;
    }

    // ------------------------------------------------------------------ field access

    private static class FieldAccess
    {
        public static bool IsList(MetadataField field) => field is MetadataField.Genres or MetadataField.Tags or MetadataField.Characters
            or MetadataField.Teams or MetadataField.Locations or MetadataField.StoryArcs or MetadataField.StoryArcNumbers
            or MetadataField.SeriesGroups or MetadataField.WebLinks;

        public static IReadOnlyList<string> GetList(GenericMetadata md, MetadataField field) => field switch
        {
            MetadataField.Genres => [.. md.Genres],
            MetadataField.Tags => [.. md.Tags],
            MetadataField.Characters => [.. md.Characters],
            MetadataField.Teams => [.. md.Teams],
            MetadataField.Locations => [.. md.Locations],
            MetadataField.StoryArcs => [.. md.StoryArcs],
            MetadataField.StoryArcNumbers => [.. md.StoryArcNumbers],
            MetadataField.SeriesGroups => [.. md.SeriesGroups],
            MetadataField.WebLinks => [.. md.WebLinks.Select(w => w.Raw)],
            _ => throw new EditException("kein Listenfeld."),
        };

        public static void SetList(GenericMetadata md, MetadataField field, List<string> items)
        {
            switch (field)
            {
                case MetadataField.Genres: md.Genres = new OrderedStringSet(items); break;
                case MetadataField.Tags: md.Tags = new OrderedStringSet(items); break;
                case MetadataField.Characters: md.Characters = new OrderedStringSet(items); break;
                case MetadataField.Teams: md.Teams = new OrderedStringSet(items); break;
                case MetadataField.Locations: md.Locations = new OrderedStringSet(items); break;
                case MetadataField.StoryArcs: md.StoryArcs = items; break;
                case MetadataField.StoryArcNumbers: md.StoryArcNumbers = items; break;
                case MetadataField.SeriesGroups: md.SeriesGroups = items; break;
                case MetadataField.WebLinks:
                    var links = new List<WebLink>();
                    foreach (var item in items)
                    {
                        links.Add(WebLink.TryParse(item) ?? new WebLink(item, null)); // invalid text is kept as typed (U-03)
                    }

                    md.WebLinks = links;
                    break;
                default: throw new EditException("kein Listenfeld.");
            }
        }

        public static void Clear(GenericMetadata md, MetadataField field)
        {
            if (IsList(field))
            {
                SetList(md, field, []);
            }
            else if (field == MetadataField.Credits)
            {
                md.Credits = [];
            }
            else
            {
                SetScalar(md, field, MetadataFieldInfo.Get(field).Kind, "");
            }
        }

        public static string? GetScalarText(GenericMetadata md, MetadataField field)
        {
            static string? I(int? v) => v?.ToString(CultureInfo.InvariantCulture);
            return field switch
            {
                MetadataField.Series => md.Series,
                MetadataField.Issue => md.Issue,
                MetadataField.IssueCount => I(md.IssueCount),
                MetadataField.Title => md.Title,
                MetadataField.Volume => I(md.Volume),
                MetadataField.Description => md.Description,
                MetadataField.Notes => md.Notes,
                MetadataField.AlternateSeries => md.AlternateSeries,
                MetadataField.AlternateNumber => md.AlternateNumber,
                MetadataField.AlternateCount => I(md.AlternateCount),
                MetadataField.Gtin => md.Gtin,
                MetadataField.Publisher => md.Publisher,
                MetadataField.Imprint => md.Imprint,
                MetadataField.Day => I(md.Day),
                MetadataField.Month => I(md.Month),
                MetadataField.Year => I(md.Year),
                MetadataField.Language => md.Language,
                MetadataField.Country => md.Country,
                MetadataField.Format => md.Format,
                MetadataField.Manga => md.Manga,
                MetadataField.BlackAndWhite => md.BlackAndWhite switch { true => "yes", false => "no", _ => null },
                MetadataField.MaturityRating => md.MaturityRating,
                MetadataField.CriticalRating => md.CriticalRating is { } r ? StrictNumbers.FormatRating(r) : null,
                MetadataField.Review => md.Review,
                MetadataField.MainCharacterOrTeam => md.MainCharacterOrTeam,
                MetadataField.ScanInfo => md.ScanInfo,
                _ => throw new EditException("Feld wird nicht unterstützt."),
            };
        }

        public static void SetScalar(GenericMetadata md, MetadataField field, MetadataFieldKind kind, string raw)
        {
            var text = raw.Trim();
            switch (kind)
            {
                case MetadataFieldKind.Integer:
                    var number = ParseInt(text);
                    switch (field)
                    {
                        case MetadataField.IssueCount: md.IssueCount = number; break;
                        case MetadataField.Volume: md.Volume = number; break;
                        case MetadataField.AlternateCount: md.AlternateCount = number; break;
                        case MetadataField.Day: md.Day = number; break;
                        case MetadataField.Month: md.Month = number; break;
                        case MetadataField.Year: md.Year = number; break;
                        default: throw new EditException("Feld wird nicht unterstützt.");
                    }

                    return;
                case MetadataFieldKind.Decimal:
                    if (text.Length == 0)
                    {
                        md.CriticalRating = null;
                    }
                    else
                    {
                        md.CriticalRating = StrictNumbers.ParseRating(text) ?? throw new EditException($"„{text}“ ist keine gültige Bewertung (0–5).");
                    }

                    return;
                case MetadataFieldKind.TriState:
                    if (text.Length == 0)
                    {
                        md.BlackAndWhite = null;
                    }
                    else
                    {
                        md.BlackAndWhite = StrictNumbers.ParseYesNo(text) ?? throw new EditException($"„{text}“ ist kein gültiger Ja/Nein-Wert.");
                    }

                    return;
            }

            // Text-like fields: Text, LongText (as typed, only the empty string clears), IssueNumber/Choice (trimmed).
            var value = kind is MetadataFieldKind.Text or MetadataFieldKind.LongText ? raw : text;
            var stored = value.Length == 0 ? null : value;
            switch (field)
            {
                case MetadataField.Series: md.Series = stored; break;
                case MetadataField.Issue: md.Issue = stored; break;
                case MetadataField.Title: md.Title = stored; break;
                case MetadataField.Description: md.Description = stored; break;
                case MetadataField.Notes: md.Notes = stored; break;
                case MetadataField.AlternateSeries: md.AlternateSeries = stored; break;
                case MetadataField.AlternateNumber: md.AlternateNumber = stored; break;
                case MetadataField.Gtin: md.Gtin = stored; break;
                case MetadataField.Publisher: md.Publisher = stored; break;
                case MetadataField.Imprint: md.Imprint = stored; break;
                case MetadataField.Language: md.Language = stored; break;
                case MetadataField.Country: md.Country = stored; break;
                case MetadataField.Format: md.Format = stored; break;
                case MetadataField.Manga: md.Manga = stored; break;
                case MetadataField.MaturityRating: md.MaturityRating = stored; break;
                case MetadataField.Review: md.Review = stored; break;
                case MetadataField.MainCharacterOrTeam: md.MainCharacterOrTeam = stored; break;
                case MetadataField.ScanInfo: md.ScanInfo = stored; break;
                default: throw new EditException("Feld wird nicht unterstützt.");
            }
        }

        private static int? ParseInt(string text)
        {
            if (text.Length == 0)
            {
                return null;
            }

            return StrictNumbers.ParseOptionalInt(text) ?? throw new EditException($"„{text}“ ist keine gültige Zahl.");
        }
    }
}
