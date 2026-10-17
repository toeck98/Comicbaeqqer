using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tags;

/// <summary>
/// ComicBookInfo/1.0 ("ComicBookLover", id <c>cbl</c>, legacy id <c>cbi</c>): JSON in the ZIP archive comment
/// (docs/plans/09-ablage-serienzusatz-formate.md section 9.3). The format is a pure byte converter like every other
/// <see cref="IMetadataFormat"/>; the archive layer maps the "entry" to the archive comment (<see cref="StoredInArchiveComment"/>).
/// <para>
/// Differences between the ComicTagger 1.5.5 reference (<c>comicbookinfo.py</c>) and the official ComicBookInfo description;
/// the official format wins, the reference bugs are NOT ported:
/// </para>
/// <list type="bullet">
/// <item><c>lastModified</c>: official "yyyy-MM-dd HH:mm:ss +0000" (UTC, zone included); the reference wrote a local time without zone (<c>str(datetime.now())</c>).</item>
/// <item><c>appID</c>: "ComicBäqqer/&lt;version&gt;"; the reference wrote a fixed "ComicTagger/1.0.0".</item>
/// <item>Empty values are omitted (the reference condition in <c>assign</c> let empty strings/lists through).</item>
/// <item><c>issue</c>: official type is a number; written as a JSON number when the issue is a plain integer and as a string otherwise ("1.MU", "12.5", "001" are not lost). Reading accepts both.</item>
/// <item><c>rating</c>: official type is an integer 1..5; whole ratings are written as integers, fractional ones as a decimal number (not lost). 0 means "no rating" and is not written.</item>
/// <item><c>language</c>/<c>country</c>: official values are English names ("English"); written as names, read back to ISO codes (language) / kept as text (country).</item>
/// <item><c>genre</c> is ONE string in the official format: several genres are joined with ", " and split on ',' when reading.</item>
/// <item><c>tags</c> keep a stable order and no duplicates (the reference used an unordered set).</item>
/// <item>A missing <c>ComicBookInfo/1.0</c> key or a wrong value type never throws: the block is rejected (key) or the field skipped with a warning (type).</item>
/// <item>Unknown top-level keys and unknown keys inside <c>ComicBookInfo/1.0</c> of an existing block are preserved when writing.</item>
/// </list>
/// </summary>
public sealed class ComicBookInfoFormat : IMetadataFormat
{
    /// <summary>Format id.</summary>
    public const string FormatId = "cbl";

    /// <summary>Id used by old settings; maps to <see cref="FormatId"/>.</summary>
    public const string LegacyFormatId = "cbi";

    /// <summary>Name of the container key.</summary>
    public const string ContainerKey = "ComicBookInfo/1.0";

    /// <summary>Maximum size of a ZIP archive comment in bytes (the end record stores 16 bits).</summary>
    public const int MaxCommentBytes = ushort.MaxValue;

    private static readonly string[] ManagedKeys =
    [
        "series", "title", "publisher", "publicationMonth", "publicationYear", "issue", "numberOfIssues", "volume",
        "numberOfVolumes", "rating", "genre", "language", "country", "credits", "tags", "comments",
    ];

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 32,
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Maps a legacy id ("cbi") to the current id ("cbl"); other ids are returned unchanged.</summary>
    public static string NormalizeId(string id) => string.Equals(id, LegacyFormatId, StringComparison.Ordinal) ? FormatId : id;

    /// <inheritdoc />
    public string Id => FormatId;

    /// <inheritdoc />
    public string DisplayName => "ComicBookLover";

    /// <inheritdoc />
    public string ShortName => "CBL";

    /// <inheritdoc />
    public bool Enabled => true;

    /// <inheritdoc />
    public string EntryName => "";

    /// <inheritdoc />
    public bool StoredInArchiveComment => true;

    /// <inheritdoc />
    public IReadOnlySet<MetadataField> SupportedFields { get; } = new HashSet<MetadataField>
    {
        MetadataField.Series, MetadataField.Title, MetadataField.Publisher, MetadataField.Month, MetadataField.Year,
        MetadataField.Issue, MetadataField.IssueCount, MetadataField.Volume, MetadataField.VolumeCount,
        MetadataField.CriticalRating, MetadataField.Genres, MetadataField.Language, MetadataField.Country,
        MetadataField.Credits, MetadataField.CreditPerson, MetadataField.CreditRole, MetadataField.Tags,
        MetadataField.Description,
    };

    /// <inheritdoc />
    public bool SupportsCreditRole(string role) => !string.IsNullOrWhiteSpace(role);

    /// <inheritdoc />
    public bool IsValid(ReadOnlySpan<byte> data) => TryParseContainer(Decode(data), out _, out _);

    /// <inheritdoc />
    public string ReadRaw(ReadOnlySpan<byte> data) => Decode(data);

    /// <inheritdoc />
    public TagReadResult Read(ReadOnlySpan<byte> data)
    {
        var text = Decode(data);
        if (!TryParseContainer(text, out var root, out var error))
        {
            return TagReadResult.Failed(error!);
        }

        var cbi = root!["ComicBookInfo/1.0"]!.AsObject();
        var warnings = new List<string>();
        var md = new GenericMetadata
        {
            Series = Text(cbi, "series", warnings),
            Title = Text(cbi, "title", warnings),
            Publisher = Text(cbi, "publisher", warnings),
            Issue = Issue(cbi, warnings),
            Description = Text(cbi, "comments", warnings),
            Country = Text(cbi, "country", warnings),
        };

        if (Integer(cbi, "publicationMonth", warnings) is { } month)
        {
            if (month is >= 1 and <= 12)
            {
                md.Month = month;
            }
            else
            {
                warnings.Add($"publicationMonth {month} is not between 1 and 12 and was ignored");
            }
        }

        if (Integer(cbi, "publicationYear", warnings) is { } year)
        {
            if (year is >= 1 and <= 9999)
            {
                md.Year = year;
            }
            else
            {
                warnings.Add($"publicationYear {year} is out of range and was ignored");
            }
        }

        md.IssueCount = Integer(cbi, "numberOfIssues", warnings);
        md.Volume = Integer(cbi, "volume", warnings);
        md.VolumeCount = Integer(cbi, "numberOfVolumes", warnings);

        if (Number(cbi, "rating", warnings) is { } rating)
        {
            if (rating is >= 0 and <= 5)
            {
                md.CriticalRating = rating;
            }
            else
            {
                warnings.Add($"rating {rating.ToString(CultureInfo.InvariantCulture)} is not between 0 and 5 and was ignored");
            }
        }

        if (Text(cbi, "genre", warnings) is { } genre)
        {
            foreach (var part in genre.Split(','))
            {
                if (part.Trim() is { Length: > 0 } g)
                {
                    md.Genres.Add(g);
                }
            }
        }

        if (Text(cbi, "language", warnings) is { } language)
        {
            md.Language = IsoCodes.GetLanguageIso(language);
        }

        ReadTags(cbi, md, warnings);
        ReadCredits(cbi, md, warnings);
        return new TagReadResult(md, warnings);
    }

    /// <inheritdoc />
    public TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var warnings = new List<string>();

        JsonObject root = new();
        JsonObject cbi = new();
        if (existing.Length > 0 && TryParseContainer(Decode(existing), out var old, out _))
        {
            root = old!;
            cbi = root[ContainerKey]!.AsObject();
            foreach (var key in ManagedKeys)
            {
                cbi.Remove(key);
            }

            root.Remove("appID");
            root.Remove("lastModified");
            root.Remove(ContainerKey);
        }

        var result = new JsonObject
        {
            ["appID"] = AppId(),
            ["lastModified"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " +0000",
        };
        foreach (var (key, value) in root.ToList())
        {
            root.Remove(key);
            result[key] = value;
        }

        // Known fields in the documented order after the preserved foreign keys.
        void Set(string key, JsonNode? value)
        {
            if (value is not null)
            {
                cbi[key] = value;
            }
        }

        Set("series", Str(metadata.Series));
        Set("title", Str(metadata.Title));
        Set("publisher", Str(metadata.Publisher));
        Set("publicationMonth", metadata.Month is >= 1 and <= 12 ? JsonValue.Create(metadata.Month.Value) : null);
        Set("publicationYear", metadata.Year is >= 1 and <= 9999 ? JsonValue.Create(metadata.Year.Value) : null);
        Set("issue", IssueNode(metadata.Issue));
        Set("numberOfIssues", metadata.IssueCount is > 0 ? JsonValue.Create(metadata.IssueCount.Value) : null);
        Set("volume", metadata.Volume is > 0 ? JsonValue.Create(metadata.Volume.Value) : null);
        Set("numberOfVolumes", metadata.VolumeCount is > 0 ? JsonValue.Create(metadata.VolumeCount.Value) : null);
        Set("rating", RatingNode(metadata.CriticalRating));
        Set("genre", Str(string.Join(", ", metadata.Genres.Select(g => g.Trim()).Where(g => g.Length > 0))));
        Set("language", Str(LanguageName(metadata.Language)));
        Set("country", Str(CountryName(metadata.Country)));

        var credits = new JsonArray();
        foreach (var credit in metadata.Credits)
        {
            if (string.IsNullOrWhiteSpace(credit.Person))
            {
                warnings.Add("A credit without a person name was not written");
                continue;
            }

            credits.Add(new JsonObject
            {
                ["person"] = credit.Person.Trim(),
                ["role"] = credit.Role.Trim(),
                ["primary"] = credit.Primary,
            });
        }

        Set("credits", credits.Count > 0 ? credits : null);

        var tags = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in metadata.Tags)
        {
            if (tag.Trim() is { Length: > 0 } t && seen.Add(t))
            {
                tags.Add(t);
            }
        }

        Set("tags", tags.Count > 0 ? tags : null);
        Set("comments", Str(metadata.Description));

        result[ContainerKey] = cbi;
        var json = JsonSerializer.Serialize(result, WriteOptions);
        return new TagWriteResult(Encoding.UTF8.GetBytes(EscapeNonAscii(json)), warnings);
    }

    private static string AppId()
    {
        var version = typeof(ComicBookInfoFormat).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ComicBookInfoFormat).Assembly.GetName().Version?.ToString() ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return "ComicBäqqer/" + (plus >= 0 ? version[..plus] : version);
    }

    /// <summary>
    /// Escapes every non-ASCII character as \uXXXX so the comment is pure ASCII and survives any comment code page
    /// (CP437 readers, SRC-09).
    /// </summary>
    internal static string EscapeNonAscii(string json)
    {
        StringBuilder? sb = null;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (c < 0x80)
            {
                sb?.Append(c);
                continue;
            }

            sb ??= new StringBuilder(json.Length + 16).Append(json, 0, i);
            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
        }

        return sb?.ToString() ?? json;
    }

    private static string Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            data = data[3..];
        }

        // Lenient: invalid UTF-8 becomes U+FFFD instead of failing (the archive layer already decoded legacy code pages).
        return Encoding.UTF8.GetString(data).Trim('\0', ' ', '\t', '\r', '\n', '﻿');
    }

    private static bool TryParseContainer(string text, out JsonObject? root, out string? error)
    {
        root = null;
        error = null;
        if (text.Length == 0)
        {
            error = "The comment is empty";
            return false;
        }

        try
        {
            var node = JsonNode.Parse(text, null, ParseOptions);
            if (node is not JsonObject obj)
            {
                error = "The comment is not a JSON object";
                return false;
            }

            var key = obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, ContainerKey, StringComparison.OrdinalIgnoreCase));
            if (key is null || obj[key] is not JsonObject)
            {
                error = $"The comment has no \"{ContainerKey}\" object";
                return false;
            }

            if (!string.Equals(key, ContainerKey, StringComparison.Ordinal))
            {
                var value = obj[key];
                obj.Remove(key);
                obj[ContainerKey] = value;
            }

            root = obj;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            error = "The comment is not valid JSON: " + ex.Message;
            return false;
        }
    }

    private static JsonNode? Str(string? value) => string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value.Trim());

    private static JsonNode? IssueNode(string? issue)
    {
        var text = issue?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Official type is a number: plain integers without leading zeros are written as numbers, everything else as text.
        if (text.Length <= 9 && text.All(char.IsAsciiDigit) && (text == "0" || text[0] != '0'))
        {
            return JsonValue.Create(int.Parse(text, CultureInfo.InvariantCulture));
        }

        return JsonValue.Create(text);
    }

    private static JsonNode? RatingNode(decimal? rating)
    {
        if (rating is not > 0)
        {
            return null;
        }

        var value = rating.Value;
        return value == decimal.Truncate(value) ? JsonValue.Create((int)value) : JsonValue.Create(Math.Round(value, 2));
    }

    private static string? LanguageName(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        return IsoCodes.GetLanguageFromIso(language.Trim()) is { Length: > 0 } name ? name : language.Trim();
    }

    private static string? CountryName(string? country)
    {
        if (string.IsNullOrWhiteSpace(country))
        {
            return null;
        }

        var c = country.Trim();
        return c.Length == 2 && IsoCodes.GetCountryFromIso(c) is { Length: > 0 } name ? name : c;
    }

    private static string? Text(JsonObject obj, string key, List<string> warnings)
    {
        if (obj[key] is not { } node)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s))
            {
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }

            if (value.GetValueKind() is JsonValueKind.Number)
            {
                return node.ToJsonString();
            }
        }

        if (node.GetValueKind() != JsonValueKind.Null)
        {
            warnings.Add($"{key} has an unexpected type and was ignored");
        }

        return null;
    }

    private static string? Issue(JsonObject obj, List<string> warnings)
    {
        if (obj["issue"] is JsonValue { } value && value.GetValueKind() == JsonValueKind.Number)
        {
            var raw = value.ToJsonString();
            if (raw.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                return d.ToString("0.############################", CultureInfo.InvariantCulture);
            }

            return raw;
        }

        return Text(obj, "issue", warnings);
    }

    private static decimal? Number(JsonObject obj, string key, List<string> warnings)
    {
        if (obj[key] is not { } node || node.GetValueKind() == JsonValueKind.Null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.GetValueKind() == JsonValueKind.Number && decimal.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                return d;
            }

            if (value.TryGetValue<string>(out var s))
            {
                if (string.IsNullOrWhiteSpace(s))
                {
                    return null;
                }

                if (decimal.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                {
                    return d;
                }
            }
        }

        warnings.Add($"{key} is not a number and was ignored");
        return null;
    }

    private static int? Integer(JsonObject obj, string key, List<string> warnings)
    {
        var number = Number(obj, key, warnings);
        if (number is null)
        {
            return null;
        }

        if (number.Value == decimal.Truncate(number.Value) && Math.Abs(number.Value) <= int.MaxValue)
        {
            return (int)number.Value;
        }

        warnings.Add($"{key} is not a whole number and was ignored");
        return null;
    }

    private static void ReadTags(JsonObject cbi, GenericMetadata md, List<string> warnings)
    {
        switch (cbi["tags"])
        {
            case null:
                return;
            case JsonArray array:
                foreach (var item in array)
                {
                    if (item is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        if (s.Trim() is { Length: > 0 } tag)
                        {
                            md.Tags.Add(tag);
                        }
                    }
                    else if (item is not null)
                    {
                        warnings.Add("A tag that is not text was ignored");
                    }
                }

                return;
            case JsonValue single when single.TryGetValue<string>(out var one):
                if (one.Trim() is { Length: > 0 } t)
                {
                    md.Tags.Add(t);
                }

                return;
            default:
                warnings.Add("tags has an unexpected type and was ignored");
                return;
        }
    }

    private static void ReadCredits(JsonObject cbi, GenericMetadata md, List<string> warnings)
    {
        if (cbi["credits"] is not { } node)
        {
            return;
        }

        if (node is not JsonArray array)
        {
            warnings.Add("credits has an unexpected type and was ignored");
            return;
        }

        foreach (var item in array)
        {
            if (item is not JsonObject credit)
            {
                warnings.Add("A credit that is not an object was ignored");
                continue;
            }

            var person = Text(credit, "person", warnings);
            if (person is null)
            {
                warnings.Add("A credit without a person was ignored");
                continue;
            }

            var primary = credit["primary"] switch
            {
                JsonValue v when v.TryGetValue<bool>(out var b) => b,
                JsonValue v when v.TryGetValue<string>(out var s) => string.Equals(s.Trim(), "true", StringComparison.OrdinalIgnoreCase),
                JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString() != "0",
                _ => false,
            };
            md.Credits.Add(new Credit(person, NormalizeRole(Text(credit, "role", warnings) ?? ""), primary));
        }
    }

    /// <summary>Maps writer-style role spellings of other programs to the canonical role names; unknown roles are kept as written.</summary>
    internal static string NormalizeRole(string role)
    {
        var folded = role.Trim().ToLowerInvariant();
        if (folded.Length == 0)
        {
            return "";
        }

        return folded switch
        {
            "writer" or "plotter" or "scripter" or "script" => CreditRoles.Writer,
            "penciller" or "penciler" or "pencils" or "breakdowns" => CreditRoles.Penciller,
            "inker" or "inks" or "finishes" => CreditRoles.Inker,
            "colorist" or "colourist" or "colorer" or "colourer" or "colors" => CreditRoles.Colorist,
            "letterer" or "letters" => CreditRoles.Letterer,
            "cover" or "covers" or "coverartist" or "cover artist" => CreditRoles.Cover,
            "editor" or "edits" or "editing" => CreditRoles.Editor,
            "translator" or "translation" => CreditRoles.Translator,
            _ => role.Trim(),
        };
    }
}
