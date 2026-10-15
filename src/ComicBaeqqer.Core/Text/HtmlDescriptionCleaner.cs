using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// HTML -> plain text conversion of online descriptions with AngleSharp (KI-REQ-14, SRC-20, T30-T34). Algorithm:
/// docs/spec/05-talkers-cache-images.md §4.3.1 (paragraphs, every &lt;br&gt; variant, lists with "* ", headings "# ",
/// tables as text grid or removed incl. the "List of covers and their creators" heading, full entity decoding).
/// Input without '&lt;' is returned unchanged (entities not decoded – compat). Idempotent. Must reproduce every
/// <c>expected_port</c> value of talker-cleanup_html.json. Applied ONLY to source-provided HTML, never to user text (T32).
/// Module core-metadata (text utils).
/// </summary>
public static partial class HtmlDescriptionCleaner
{
    /// <summary>Converts <paramref name="html"/> to plain text; null -> "".</summary>
    /// <param name="html">Source HTML.</param>
    /// <param name="removeTables">Drop tables (setting Metadata_Options.remove_html_tables) instead of rendering them.</param>
    public static string Cleanup(string? html, bool removeTables)
    {
        if (html is null)
        {
            return "";
        }

        if (!html.Contains('<'))
        {
            return html;
        }

        var doc = new HtmlParser().ParseDocument(html);
        var renderer = new Renderer(removeTables);
        if (doc.Body is { } body)
        {
            renderer.Render(body, 0, false);
        }

        var text = TrailingBlanks().Replace(renderer.Output, "\n");
        text = ManyNewlines().Replace(text, "\n\n");
        return text.Trim();
    }

    [GeneratedRegex("[ \t]+\n")]
    private static partial Regex TrailingBlanks();

    [GeneratedRegex("\n{3,}")]
    private static partial Regex ManyNewlines();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^\*?\s*list of covers and their creators:?\s*\*?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoversHeading();

    private sealed class Renderer(bool removeTables)
    {
        private readonly StringBuilder _out = new();

        public string Output => _out.ToString();

        private bool AtLineStart => _out.Length == 0 || _out[^1] == '\n';

        public void Render(INode node, int listDepth, bool inListItem)
        {
            switch (node)
            {
                case IText text:
                    RenderText(text.Data);
                    return;
                case IComment:
                    return;
                case IElement el:
                    RenderElement(el, listDepth, inListItem);
                    return;
                default:
                    RenderChildren(node, listDepth, inListItem);
                    return;
            }
        }

        private void RenderChildren(INode node, int listDepth, bool inListItem)
        {
            foreach (var child in node.ChildNodes)
            {
                Render(child, listDepth, inListItem);
            }
        }

        private void RenderText(string data)
        {
            var t = Whitespace().Replace(data, " ");
            if (AtLineStart)
            {
                t = t.TrimStart(' ');
            }

            _out.Append(t);
        }

        private void EnsureNewline()
        {
            if (!AtLineStart)
            {
                _out.Append('\n');
            }
        }

        private void EnsureBlankLine()
        {
            if (_out.Length == 0)
            {
                return;
            }

            while (!(_out.Length >= 2 && _out[^1] == '\n' && _out[^2] == '\n'))
            {
                _out.Append('\n');
            }
        }

        private void RenderElement(IElement el, int listDepth, bool inListItem)
        {
            var name = el.LocalName.ToLowerInvariant();
            switch (name)
            {
                case "script" or "style" or "img" or "head" or "template":
                    return;
                case "br":
                    _out.Append('\n');
                    return;
                case "p" or "div" or "section" or "article" or "blockquote" or "figure" or "figcaption" or "dl" or "dt" or "dd":
                    if (removeTables && name == "p" && IsCoversHeading(el))
                    {
                        return;
                    }

                    if (inListItem)
                    {
                        RenderChildren(el, listDepth, inListItem);
                        return;
                    }

                    EnsureNewline();
                    RenderChildren(el, listDepth, inListItem);
                    if (name == "p")
                    {
                        EnsureBlankLine();
                    }
                    else
                    {
                        EnsureNewline();
                    }

                    return;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    if (removeTables && IsCoversHeading(el))
                    {
                        return;
                    }

                    EnsureNewline();
                    _out.Append('#', name[1] - '0').Append(' ');
                    RenderChildren(el, listDepth, inListItem);
                    _out.Append('\n');
                    return;
                case "ul" or "ol":
                    EnsureNewline();
                    foreach (var child in el.ChildNodes)
                    {
                        Render(child, listDepth + 1, inListItem);
                    }

                    EnsureNewline();
                    return;
                case "li":
                    EnsureNewline();
                    _out.Append(' ', 2 * Math.Max(0, listDepth - 1)).Append("* ");
                    RenderChildren(el, listDepth, true);
                    EnsureNewline();
                    return;
                case "table":
                    if (removeTables)
                    {
                        return;
                    }

                    EnsureNewline();
                    RenderTable(el);
                    EnsureBlankLine();
                    return;
                case "em" or "strong" or "b" or "i":
                    if (removeTables && IsCoversHeading(el))
                    {
                        return;
                    }

                    RenderChildren(el, listDepth, inListItem);
                    return;
                default:
                    RenderChildren(el, listDepth, inListItem);
                    return;
            }
        }

        private static bool IsCoversHeading(IElement el) =>
            CoversHeading().IsMatch(Whitespace().Replace(el.TextContent, " ").Trim());

        private void RenderTable(IElement table)
        {
            var headers = new List<string>();
            var rows = new List<List<string>>();
            foreach (var tr in table.QuerySelectorAll("tr"))
            {
                if (!ReferenceEquals(tr.Closest("table"), table))
                {
                    continue; // row of a nested table
                }

                var cells = new List<string>();
                foreach (var cell in tr.Children)
                {
                    var cellName = cell.LocalName.ToLowerInvariant();
                    if (cellName == "th")
                    {
                        headers.Add(CellText(cell));
                    }
                    else if (cellName == "td")
                    {
                        cells.Add(CellText(cell));
                    }
                }

                if (cells.Count > 0)
                {
                    rows.Add(cells);
                }
            }

            var cols = Math.Max(headers.Count, rows.Count == 0 ? 0 : rows.Max(r => r.Count));
            if (cols == 0)
            {
                return;
            }

            var widths = new int[cols];
            foreach (var row in rows.Prepend(headers))
            {
                for (var i = 0; i < row.Count; i++)
                {
                    widths[i] = Math.Max(widths[i], row[i].Length);
                }
            }

            if (headers.Count > 0)
            {
                AppendRow(headers, widths);
                _out.Append('|');
                foreach (var w in widths)
                {
                    _out.Append('-', w + 2).Append('|');
                }

                _out.Append('\n');
            }

            foreach (var row in rows)
            {
                AppendRow(row, widths);
            }
        }

        private void AppendRow(List<string> row, int[] widths)
        {
            _out.Append('|');
            for (var i = 0; i < widths.Length; i++)
            {
                var cell = i < row.Count ? row[i] : "";
                _out.Append(' ').Append(cell.PadRight(widths[i] + 1)).Append('|');
            }

            _out.Append('\n');
        }

        private static string CellText(IElement cell) => Whitespace().Replace(cell.TextContent, " ").Trim();
    }
}
