using ComicBaeqqer.Core.Filtering;

namespace ComicBaeqqer.Tagging.Index;

/// <summary>Text encoding of list columns of <c>metadata_index</c> (items separated by U+001F, credit person/role by U+001E).</summary>
internal static class IndexLists
{
    /// <summary>Item separator (ASCII "unit separator"; never part of tag text).</summary>
    public const char ItemSeparator = '\u001f';

    /// <summary>Person/role separator inside one credit.</summary>
    public const char FieldSeparator = '\u001e';

    public static string? EncodeList(IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0)
        {
            return null;
        }

        var clean = items.Select(Clean).Where(s => s.Length > 0).ToList();
        return clean.Count == 0 ? null : string.Join(ItemSeparator, clean);
    }

    public static IReadOnlyList<string> DecodeList(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Split(ItemSeparator, StringSplitOptions.RemoveEmptyEntries);

    public static string? EncodeCredits(IReadOnlyList<FilterCredit>? credits)
    {
        if (credits is null || credits.Count == 0)
        {
            return null;
        }

        var items = credits.Where(c => Clean(c.Person).Length > 0).Select(c => Clean(c.Person) + FieldSeparator + Clean(c.Role ?? "")).ToList();
        return items.Count == 0 ? null : string.Join(ItemSeparator, items);
    }

    public static IReadOnlyList<FilterCredit> DecodeCredits(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var list = new List<FilterCredit>();
        foreach (var item in text.Split(ItemSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var i = item.IndexOf(FieldSeparator, StringComparison.Ordinal);
            list.Add(i < 0 ? new FilterCredit(item, "") : new FilterCredit(item[..i], item[(i + 1)..]));
        }

        return list;
    }

    private static string Clean(string text) => text.Replace(ItemSeparator, ' ').Replace(FieldSeparator, ' ').Trim();
}
