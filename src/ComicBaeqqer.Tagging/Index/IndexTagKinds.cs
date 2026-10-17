namespace ComicBaeqqer.Tagging.Index;

/// <summary>Bit flags describing which kinds of tag blocks a file contains (file list column "Tags", plan 09 section 9.3).</summary>
public static class IndexTagKinds
{
    /// <summary>ComicInfo.xml (Comic Rack and Comic Info XML share it).</summary>
    public const int ComicInfo = 1;

    /// <summary>ComicBookLover (archive comment).</summary>
    public const int ComicBookLover = 2;

    /// <summary>Any other format.</summary>
    public const int Other = 4;

    /// <summary>Flags for the present format ids.</summary>
    public static int Of(IEnumerable<string> formatIds)
    {
        var mask = 0;
        foreach (var id in formatIds)
        {
            mask |= id switch
            {
                "cr" or "cix" => ComicInfo,
                "cbl" or "cbi" => ComicBookLover,
                _ => Other,
            };
        }

        return mask;
    }

    /// <summary>Short labels ("CR/CIX", "CBL") of the flags; empty when unknown.</summary>
    public static string Label(int kinds)
    {
        var parts = new List<string>(3);
        if ((kinds & ComicInfo) != 0)
        {
            parts.Add("CR/CIX");
        }

        if ((kinds & ComicBookLover) != 0)
        {
            parts.Add("CBL");
        }

        if ((kinds & Other) != 0)
        {
            parts.Add("Sonstige");
        }

        return string.Join(", ", parts);
    }
}
