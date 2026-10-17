using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Web.Services;

/// <summary>Helpers for copying tags between formats (plan 09 section 9.3): shared entries and fields the target cannot store.</summary>
public static class FormatCopyHint
{
    private static readonly Dictionary<MetadataField, string> Labels = new()
    {
        [MetadataField.Tags] = "Tags",
        [MetadataField.Gtin] = "GTIN",
        [MetadataField.StoryArcNumbers] = "Story-Arc-Nummern",
    };

    /// <summary>True when both formats are stored in the same archive entry (Comic Rack / Comic Info XML), so copying is pointless.</summary>
    public static bool SharesEntry(IMetadataFormatRegistry registry, string a, string b) =>
        registry.Find(a) is { } fa && registry.Find(b) is { } fb
        && string.Equals(fa.EntryName, fb.EntryName, StringComparison.OrdinalIgnoreCase);

    /// <summary>German labels of the fields the sources can store but none of the destinations can (empty when nothing is lost).</summary>
    public static IReadOnlyList<string> UnsupportedFields(IMetadataFormatRegistry registry, IEnumerable<string> sources, IEnumerable<string> destinations)
    {
        var src = sources.ToList();
        var dst = destinations.ToList();
        var known = registry.SupportedFieldsOf(src);
        var target = registry.SupportedFieldsOf(dst);
        var lost = new List<string>();
        foreach (var field in known.Where(f => !target.Contains(f)))
        {
            var name = field.ToString();
            if (name.StartsWith("Page", StringComparison.Ordinal) || name.StartsWith("Credit", StringComparison.Ordinal))
            {
                continue;
            }

            lost.Add(Labels.TryGetValue(field, out var label) ? label : name);
        }

        if (src.Any(s => registry.Find(s)?.SupportsCreditRole(CreditRoles.Translator) == true)
            && !dst.Any(d => registry.Find(d)?.SupportsCreditRole(CreditRoles.Translator) == true))
        {
            lost.Add("Übersetzer");
        }

        lost.Sort(StringComparer.CurrentCulture);
        return lost;
    }

    /// <summary>Sentence for the confirmation dialog, or empty.</summary>
    public static string Sentence(IMetadataFormatRegistry registry, IEnumerable<string> sources, IEnumerable<string> destinations)
    {
        var lost = UnsupportedFields(registry, sources, destinations);
        return lost.Count == 0 ? "" : $" Hinweis: Das Zielformat kennt folgende Felder nicht, sie werden nicht kopiert: {string.Join(", ", lost)}.";
    }
}
