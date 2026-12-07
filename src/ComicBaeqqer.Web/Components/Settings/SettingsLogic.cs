using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Settings;

/// <summary>Publisher filter text box handling (spec 09 §11.3, GD-35, vector gui-dialogs-publisher-filter.json).</summary>
internal static class PublisherFilterText
{
    /// <summary>The list as the original saves it: split on <c>\r?\n</c>, trim, drop empty items (no de-duplication).</summary>
    public static List<string> Split(string? text) =>
        [.. (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];

    /// <summary>The effective list after <c>parse_filter</c> (duplicates dropped, "X-" removes X); applied immediately so the user sees what is effective.</summary>
    public static List<string> Parse(string? text)
    {
        var result = new List<string>();
        var removals = new List<string>();
        foreach (var entry in Split(text))
        {
            if (entry.EndsWith('-'))
            {
                removals.Add(entry[..^1].Trim());
            }
            else if (!result.Contains(entry, StringComparer.Ordinal))
            {
                result.Add(entry);
            }
        }

        result.RemoveAll(e => removals.Contains(e, StringComparer.Ordinal));
        return result;
    }

    /// <summary>One publisher per line.</summary>
    public static string ToText(IEnumerable<string> list) => string.Join("\n", list);
}

/// <summary>Filename parser test report (spec 09 §11.4, vector gui-dialogs-parser-report-labels.json).</summary>
internal static class FilenameParserReport
{
    /// <summary>Report lines in the order of the original (key, label).</summary>
    public static IReadOnlyList<(string Key, string Label)> Keys { get; } =
    [
        ("series", "Series"), ("issue", "Issue"), ("issue_count", "Issue Count"), ("title", "Title"), ("volume", "Volume"),
        ("volume_count", "Volume Count"), ("year", "Year"), ("alternate", "Alternate"), ("publisher", "Publisher"), ("format", "Format"),
        ("archive", "Archive"), ("remainder", "Remainder"), ("annual", "Annual"), ("c2c", "C2C"), ("fcbd", "Fcbd"),
    ];

    /// <summary>Builds the report lines ("Label: value", bools Python-style, empty strings as nothing).</summary>
    public static IReadOnlyList<string> Build(FilenameInfo info)
    {
        string Value(string key) => key switch
        {
            "series" => info.Series,
            "issue" => info.Issue,
            "issue_count" => info.IssueCount,
            "title" => info.Title,
            "volume" => info.Volume,
            "volume_count" => info.VolumeCount,
            "year" => info.Year,
            "alternate" => info.Alternate,
            "publisher" => info.Publisher,
            "format" => info.Format,
            "archive" => info.Archive,
            "remainder" => info.Remainder,
            "annual" => info.Annual ? "True" : "False",
            "c2c" => info.C2C ? "True" : "False",
            "fcbd" => info.Fcbd ? "True" : "False",
            _ => "",
        };

        return [.. Keys.Select(k => $"{k.Label}: {Value(k.Key)}")];
    }
}

/// <summary>Dependency rules of the filename parser and rename tabs (GD-41) and the "default settings" reset.</summary>
internal static class SettingsDependencies
{
    /// <summary>Applies the rules that the original skips on load: protofolius => allow letter; only_move => move.</summary>
    public static void Apply(AppSettings settings)
    {
        if (settings.FilenameParsing.ProtofoliusIssueNumberScheme)
        {
            settings.FilenameParsing.AllowIssueStartWithLetter = true;
        }

        if (settings.FileRename.OnlyMove)
        {
            settings.FileRename.Move = true;
        }
    }

    /// <summary>"Default settings" resets only the user-facing groups of the settings page (GD-38/39); internal state (Ui, QuickTag, schema) stays; API key and URL are cleared.</summary>
    public static AppSettings ResetUserFacing(AppSettings current)
    {
        var defaults = new AppSettings();
        var result = current.Clone();
        result.General = defaults.General;
        result.IssueIdentifier = defaults.IssueIdentifier;
        result.FilenameParsing = defaults.FilenameParsing;
        result.Sources = defaults.Sources;
        result.MetadataOptions = defaults.MetadataOptions;
        result.FileRename = defaults.FileRename;
        result.Archives = defaults.Archives;
        result.Explorer = defaults.Explorer;
        result.BulkEdit = defaults.BulkEdit;
        result.Keyboard = defaults.Keyboard;
        result.AutoTag.UsePublisherFilter = defaults.AutoTag.UsePublisherFilter;
        result.AutoTag.PublisherFilter = [.. defaults.AutoTag.PublisherFilter];
        result.AutoTag.ClearTags = defaults.AutoTag.ClearTags;
        return result;
    }
}

/// <summary>German texts for the validation messages of <see cref="ISettingsStore"/> (the store reports English text keyed by property path).</summary>
internal static partial class SettingsValidationText
{
    /// <summary>German error text of a property path, or null when valid / not validated.</summary>
    public static string? ErrorFor(SettingsValidationResult? validation, string path) =>
        validation is not null && validation.Errors.TryGetValue(path, out var message) ? Translate(message) : null;

    /// <summary>Error texts of the whole result (German), for the summary at the top of the page.</summary>
    public static IReadOnlyList<string> All(SettingsValidationResult? validation) =>
        validation is null ? [] : [.. validation.Errors.Select(e => (e.Key.Length == 0 ? "" : e.Key + ": ") + Translate(e.Value))];

    /// <summary>Translates one store message.</summary>
    public static string Translate(string message)
    {
        var range = RangeRegex().Match(message);
        if (range.Success)
        {
            return $"Der Wert {range.Groups[1].Value} liegt außerhalb des erlaubten Bereichs ({range.Groups[2].Value} bis {range.Groups[3].Value}).";
        }

        var twice = TwiceRegex().Match(message);
        if (twice.Success)
        {
            return $"Der Vorlagenname „{twice.Groups[1].Value}“ wird doppelt verwendet.";
        }

        var notRegistered = NotRegisteredRegex().Match(message);
        if (notRegistered.Success)
        {
            return $"Die Metadatenquelle „{notRegistered.Groups[1].Value}“ ist nicht verfügbar.";
        }

        var notAllowed = NotAllowedRegex().Match(message);
        if (notAllowed.Success)
        {
            return $"Der Zielordner ist nicht erlaubt: {notAllowed.Groups[1].Value}";
        }

        var shareMissing = ShareNotConfiguredRegex().Match(message);
        if (shareMissing.Success)
        {
            return $"Die Freigabe „{shareMissing.Groups[1].Value}“ ist nicht eingerichtet.";
        }

        var shareReadOnly = ShareReadOnlyRegex().Match(message);
        if (shareReadOnly.Success)
        {
            return $"Die Freigabe „{shareReadOnly.Groups[1].Value}“ ist schreibgeschützt; ein Zielordner muss beschreibbar sein.";
        }

        var category = CategoryTwiceRegex().Match(message);
        if (category.Success)
        {
            return $"Für die Kategorie „{Components.Shell.LibraryText.CategoryName(category.Groups[1].Value)}“ ist mehr als ein Zielordner festgelegt.";
        }

        const string notValidated = "The settings could not be validated:";
        return message switch
        {
            "The template name must not be empty." => "Der Vorlagenname darf nicht leer sein.",
            "The template must not be empty." => "Die Vorlage darf nicht leer sein.",
            "A metadata source must be selected." => "Es muss eine Metadatenquelle ausgewählt sein.",
            "The target folder must not contain '..'." => "Der Zielordner darf kein „..“ enthalten.",
            "The folder path must not contain '..'." => "Der Ordnerpfad darf kein „..“ enthalten.",
            "A folder must be selected." => "Es muss ein Ordner gewählt werden.",
            "The folder is used twice." => "Dieser Ordner ist doppelt eingetragen.",
            "The category must not be empty." => "Die Kategorie darf nicht leer sein.",
            "A folder must not be both a download folder and a target folder." => "Ein Ordner kann nicht zugleich Download-Ordner und Zielordner sein.",
            "The update repository must have the form 'owner/name'." => "Das Repository muss die Form „Eigentümer/Name“ haben, z. B. toeck98/Comicbaeqqer.",
            "The URL must not be empty." => "Die Adresse darf nicht leer sein.",
            "The value must be an absolute http(s) URL." => "Der Wert muss eine absolute http(s)-Adresse sein.",
            _ when message.StartsWith(notValidated, StringComparison.Ordinal) => "Die Einstellungen konnten nicht geprüft werden: " + message[notValidated.Length..].Trim(),
            _ => message,
        };
    }

    [GeneratedRegex(@"^Value (-?\d+) is out of range \((-?\d+)\.\.(-?\d+)\)\.$")]
    private static partial Regex RangeRegex();

    [GeneratedRegex(@"^The template name '(.*)' is used twice\.$")]
    private static partial Regex TwiceRegex();

    [GeneratedRegex(@"^The metadata source '(.*)' is not registered\.$")]
    private static partial Regex NotRegisteredRegex();

    [GeneratedRegex(@"^The share '(.*)' is not configured\.$")]
    private static partial Regex ShareNotConfiguredRegex();

    [GeneratedRegex(@"^The share '(.*)' is read-only\.$")]
    private static partial Regex ShareReadOnlyRegex();

    [GeneratedRegex(@"^The category '(.*)' has more than one target folder\.$")]
    private static partial Regex CategoryTwiceRegex();

    [GeneratedRegex(@"^The target folder is not allowed: (.*)\.$")]
    private static partial Regex NotAllowedRegex();
}

/// <summary>Live rename preview of the rename tab (spec 09 §11.7, GD-36, GD-42): works on a COPY of a sample record, always renders a .cbz name.</summary>
internal static class RenameSettingsPreview
{
    /// <summary>Sample file name of the built-in test record.</summary>
    public const string SampleFileName = "cory doctorow #1.cbz";

    /// <summary>Result of one preview.</summary>
    public sealed record Result(string? Name, IReadOnlyList<string> Warnings, string? Error);

    /// <summary>The built-in sample record ("Cory Doctorow's Futuristic Tales of the Here and Now" #1).</summary>
    public static GenericMetadata Sample() => new()
    {
        Series = "Cory Doctorow's Futuristic Tales of the Here and Now",
        Issue = "1",
        Title = "Anda's Game",
        Publisher = "IDW Publishing",
        Year = 2007,
        Month = 10,
        IssueCount = 6,
        Volume = 2007,
        Language = "en",
    };

    /// <summary>Computes the preview on a copy of the metadata; padding is clamped to 0..10; never throws.</summary>
    public static Result Build(IFileRenamer renamer, FileRenameSettings settings, GenericMetadata? metadata = null, string fileName = SampleFileName)
    {
        try
        {
            var options = settings.ToRenamerOptions() with { IssueZeroPadding = Math.Clamp(settings.IssueNumberPadding, 0, 10) };
            var name = renamer.DetermineName((metadata ?? Sample()).Clone(), fileName, ".cbz", options);
            return new Result(name.RelativePath, name.Warnings, null);
        }
        catch (Exception ex)
        {
            return new Result(null, [], ex.Message);
        }
    }

    /// <summary>The directory label of the rename tab: empty when moving is off, else the destination (relative values are relative to the archive's folder).</summary>
    public static string DirectoryLabel(FileRenameSettings settings)
    {
        if (!settings.Move && !settings.OnlyMove)
        {
            return "";
        }

        var dir = (settings.Dir ?? "").Trim();
        if (dir.Length == 0)
        {
            return "<Ordner des Archivs>";
        }

        return Path.IsPathRooted(dir) ? dir : "<Ordner des Archivs>/" + dir.Replace('\\', '/');
    }
}

/// <summary>Live preview of the folder template of "Einsortieren" (plan 14 14.4) on the sample record of the rename tab.</summary>
internal static class FolderSortSettingsPreview
{
    /// <summary>Result: the folder path ("A/B") or an error.</summary>
    public sealed record Result(string? Folder, string? Error);

    /// <summary>The folder the sample file would be sorted into with the effective template of <paramref name="settings"/>; never throws.</summary>
    public static Result Build(IFileRenamer renamer, AppSettings settings)
    {
        try
        {
            var template = settings.FolderSort.EffectiveTemplate(settings.Library);
            var options = settings.FileRename.ToRenamerOptions(template) with
            {
                Move = true,
                MoveOnly = true,
                IssueZeroPadding = Math.Clamp(settings.FileRename.IssueNumberPadding, 0, 10),
            };
            var name = renamer.DetermineName(RenameSettingsPreview.Sample(), RenameSettingsPreview.SampleFileName, ".cbz", options);
            var folders = name.RelativePath.Split('/')[..^1].Select(p => p.Trim()).Where(p => p.Length > 0);
            return new Result(string.Join('/', folders), null);
        }
        catch (Exception ex)
        {
            return new Result(null, ex.Message);
        }
    }
}

/// <summary>Text of the 7-Zip status (plan 01 "Welche 7-Zip-Variante?").</summary>
internal static class SevenZipStatusText
{
    private static readonly (string Name, ArchiveFormat Format)[] Formats =
    [
        ("7z", ArchiveFormat.SevenZip), ("ZIP", ArchiveFormat.Zip), ("TAR", ArchiveFormat.Tar), ("RAR", ArchiveFormat.Rar),
    ];

    /// <summary>Supported formats of the configured 7-Zip.</summary>
    public static IReadOnlyList<string> Supported(SevenZipStatus status) => [.. Formats.Where(f => status.Supports(f.Format)).Select(f => f.Name)];

    /// <summary>Unsupported formats of the configured 7-Zip (all when unavailable).</summary>
    public static IReadOnlyList<string> Unsupported(SevenZipStatus status) => [.. Formats.Where(f => !status.Supports(f.Format)).Select(f => f.Name)];

    /// <summary>One-line summary ("7-Zip 24.08 – kann: 7z, ZIP, TAR – kann nicht: RAR").</summary>
    public static string Summary(SevenZipStatus status)
    {
        if (!status.Available)
        {
            return "7-Zip nicht verfügbar" + (string.IsNullOrWhiteSpace(status.Message) ? "" : " – " + status.Message);
        }

        var can = Supported(status);
        var cannot = Unsupported(status);
        var text = "7-Zip" + (string.IsNullOrWhiteSpace(status.Version) ? "" : " " + status.Version) + " – kann: " + (can.Count == 0 ? "nichts" : string.Join(", ", can));
        return cannot.Count == 0 ? text : text + " – kann nicht: " + string.Join(", ", cannot);
    }

    /// <summary>Variant name for display.</summary>
    public static string Variant(SevenZipVariant variant) => variant switch
    {
        SevenZipVariant.Official => "Offizielles 7-Zip",
        SevenZipVariant.P7Zip => "p7zip",
        _ => "unbekannt",
    };

    /// <summary>True when archives can be converted to CB7 with this 7-Zip.</summary>
    public static bool CanWriteSevenZip(SevenZipStatus status) => status.Supports(ArchiveFormat.SevenZip);
}

/// <summary>Editable row of the replacement tables of the rename tab.</summary>
public sealed class ReplacementRow(string find, string replace, bool strictOnly)
{
    /// <summary>Text to find.</summary>
    public string Find { get; set; } = find;

    /// <summary>Replacement text.</summary>
    public string Replace { get; set; } = replace;

    /// <summary>Applied only in strict mode.</summary>
    public bool StrictOnly { get; set; } = strictOnly;
}
