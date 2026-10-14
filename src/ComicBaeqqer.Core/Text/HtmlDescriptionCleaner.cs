namespace ComicBaeqqer.Core.Text;

/// <summary>
/// HTML -> plain text conversion of online descriptions with AngleSharp (KI-REQ-14, SRC-20, T30-T34). Algorithm:
/// docs/spec/05-talkers-cache-images.md §4.3.1 (paragraphs, every &lt;br&gt; variant, lists with "* ", headings "# ",
/// tables as text grid or removed incl. the "List of covers and their creators" heading, full entity decoding).
/// Input without '&lt;' is returned unchanged (entities not decoded – compat). Idempotent. Must reproduce every
/// <c>expected_port</c> value of talker-cleanup_html.json. Applied ONLY to source-provided HTML, never to user text (T32).
/// Module core-metadata (text utils).
/// </summary>
public static class HtmlDescriptionCleaner
{
    /// <summary>Converts <paramref name="html"/> to plain text; null -> "".</summary>
    /// <param name="html">Source HTML.</param>
    /// <param name="removeTables">Drop tables (setting Metadata_Options.remove_html_tables) instead of rendering them.</param>
    public static string Cleanup(string? html, bool removeTables) =>
        throw new NotImplementedException("core-metadata: see docs/spec/05-talkers-cache-images.md §4.3.1");
}
