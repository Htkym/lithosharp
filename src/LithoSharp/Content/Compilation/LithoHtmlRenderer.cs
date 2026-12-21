using Syntamark.Compilation;
using System.Text;

namespace LithoSharp.Content.Compilation;

internal readonly record struct MarkdownLinkProjection(string? Url, string? OriginalTarget);

internal static partial class LithoHtmlRenderer
{
    public static string RenderHtml(IReadOnlyList<LithoBlock> blocks, IReadOnlyList<string> headingIds,
        Func<string, bool, MarkdownLinkProjection?>? resolveLink = null,
        IReadOnlyDictionary<int, string>? componentHtml = null, MarkdownFootnoteRenderPlan? footnotes = null,
        ICollection<MarkdownRenderOrigin>? origins = null)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(headingIds);
        var writer = new StringBuilder();
        var state = new RenderState(blocks, headingIds, resolveLink, componentHtml,
            footnotes ?? MarkdownFootnoteRenderPlan.Create(blocks, headingIds), origins);
        foreach (var block in blocks)
        {
            RenderBlock(block, writer, state);
        }

        RenderFootnotes(writer, state);
        return writer.ToString();
    }

    private sealed class RenderState
    {
        private readonly Dictionary<LithoHeading, string> headingIds = new(ReferenceEqualityComparer.Instance);
        internal RenderState(IReadOnlyList<LithoBlock> blocks, IReadOnlyList<string> ids,
            Func<string, bool, MarkdownLinkProjection?>? resolveLink, IReadOnlyDictionary<int, string>? componentHtml,
            MarkdownFootnoteRenderPlan footnotes, ICollection<MarkdownRenderOrigin>? origins)
        {
            var index = 0;
            foreach (var heading in LithoMarkdownCompiler.WalkHeadings(blocks))
            {
                headingIds.Add(heading, index < ids.Count ? ids[index] : "section");
                index++;
            }
            ResolveLink = resolveLink;
            ComponentHtml = componentHtml;
            Footnotes = footnotes;
            Origins = origins;
        }
        internal Func<string, bool, MarkdownLinkProjection?>? ResolveLink { get; }
        internal IReadOnlyDictionary<int, string>? ComponentHtml { get; }
        internal MarkdownFootnoteRenderPlan Footnotes { get; }
        internal ICollection<MarkdownRenderOrigin>? Origins { get; }
        internal string IdFor(LithoHeading heading) => headingIds.GetValueOrDefault(heading, "section");
    }

    public static string RenderInlines(IReadOnlyList<LithoInline> inlines)
    {
        ArgumentNullException.ThrowIfNull(inlines);
        var writer = new StringBuilder();
        RenderInlineTree(inlines, writer);

        return writer.ToString();
    }

    public static string RenderPlainText(IReadOnlyList<LithoBlock> blocks) => LithoLegacyTextPolicy.Plain(blocks);

    private static void RenderBlock(LithoBlock block, StringBuilder writer, RenderState state)
    {
        switch (block)
        {
            case LithoParagraph paragraph:
                writer.Append("<p>");
                RenderInlineTree(paragraph.Inlines, writer, state.ResolveLink, state.Footnotes, state.Origins);

                writer.Append("</p>\n");
                break;
            case LithoHeading heading:
                var id = state.IdFor(heading);
                writer.Append($"<h{heading.Level} id=\"");
                var idStart = writer.Length;
                writer.Append(id);
                MarkdownRenderOrigin.Capture(state.Origins, idStart, writer.Length, heading.Span, tokenOnly: true);
                writer.Append("\">");
                RenderInlineTree(heading.Inlines, writer, state.ResolveLink, state.Footnotes, state.Origins);

                writer.Append($"</h{heading.Level}>\n");
                break;
            case LithoCode code:
                RenderCode(code, writer);
                break;
            case LithoAdmonition admonition:
                writer.Append($"<aside class=\"mdx-admonition mdx-{admonition.Kind}\" role=\"note\">");
                writer.Append("<strong>");
                AppendEncoded(writer, admonition.Title);
                writer.Append("</strong>\n");
                foreach (var child in admonition.Children)
                {
                    RenderBlock(child, writer, state);
                }

                writer.Append("</aside>\n");
                break;
            case LithoDirective directive:
                if (state.ComponentHtml?.TryGetValue(directive.Span.Start, out var html) == true)
                {
                    var componentStart = writer.Length;
                    writer.Append(html);
                    MarkdownRenderOrigin.Capture(state.Origins, componentStart, writer.Length, directive.Span, generatedCause: true);
                    break;
                }
                if (directive.Name.Length == 0)
                {
                    writer.Append("<div>\n");
                }
                else
                {
                    writer.Append("<div class=\"");
                    AppendEncoded(writer, directive.Name);
                    writer.Append("\">\n");
                }

                foreach (var child in directive.Children)
                {
                    RenderBlock(child, writer, state);
                }

                writer.Append("</div>\n");
                break;
            case LithoMath math:
                writer.Append("<div class=\"math\">\n\\[\n");
                AppendEncoded(writer, math.Content);
                writer.Append("\n\\]</div>\n");
                break;
            case LithoQuote quote:
                writer.Append("<blockquote>\n");
                foreach (var child in quote.Children)
                {
                    RenderBlock(child, writer, state);
                }

                writer.Append("</blockquote>\n");
                break;
            case LithoList list:
                writer.Append(list.Ordered
                    ? list.Start == 1 ? "<ol>\n" : $"<ol start=\"{list.Start}\">\n"
                    : AnyTask(list) ? "<ul class=\"contains-task-list\">\n" : "<ul>\n");
                foreach (var item in list.Items)
                {
                    RenderItem(item, list.Tight, writer, state);
                }

                writer.Append(list.Ordered ? "</ol>\n" : "</ul>\n");
                break;
            case LithoTable table:
                writer.Append("<table>\n<thead>\n<tr>\n");
                RenderRow(table.Rows[0], table.Align, true, writer, state);
                writer.Append("</tr>\n</thead>\n<tbody>\n");
                for (var i = 1; i < table.Rows.Count; i++)
                {
                    writer.Append("<tr>\n");
                    RenderRow(table.Rows[i], table.Align, false, writer, state);
                    writer.Append("</tr>\n");
                }

                writer.Append("</tbody>\n</table>\n");
                break;
            case LithoBreak:
                writer.Append("<hr />\n");
                break;
            case LithoHtmlBlock rawHtml:
                writer.Append("<p>");
                AppendEncoded(writer, rawHtml.Text);
                writer.Append("</p>\n");
                break;
            case LithoFootnoteDefinition:
                break;
        }
    }

    private static void RenderCode(LithoCode code, StringBuilder writer)
    {
        if (string.Equals(code.Info, "mermaid", StringComparison.Ordinal))
        {
            writer.Append("<pre class=\"mermaid\">");
            AppendEncodedDiagram(writer, code.Text);
            writer.Append("</pre>\n");
            return;
        }

        if (string.Equals(code.Info, "nomnoml", StringComparison.Ordinal))
        {
            writer.Append("<div class=\"nomnoml\">");
            AppendEncodedDiagram(writer, code.Text);
            writer.Append("</div>\n");
            return;
        }

        writer.Append("<pre");
        if (code.Meta is { } meta)
        {
            if (!string.IsNullOrEmpty(meta.Title))
            {
                writer.Append(" data-title=\"");
                AppendEncoded(writer, meta.Title);
                writer.Append('"');
            }

            if (!string.IsNullOrEmpty(meta.Highlight))
            {
                writer.Append(" data-highlight=\"");
                AppendEncoded(writer, meta.Highlight);
                writer.Append('"');
            }

            if (meta.StartLine != 1)
            {
                writer.Append($" data-start=\"{meta.StartLine}\"");
            }

            if (meta.ShowLineNumbers)
            {
                writer.Append(" data-line-numbers=\"true\"");
            }
        }

        writer.Append("><code");
        if (code.Info is not null)
        {
            writer.Append(" class=\"language-");
            AppendEncoded(writer, code.Info);
            writer.Append('"');
        }

        writer.Append('>');
        AppendEncoded(writer, code.Text);
        writer.Append("</code></pre>\n");
    }

    private static bool AnyTask(LithoList list)
    {
        foreach (var item in list.Items)
        {
            if (item.Checked is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static void RenderItem(LithoItem item, bool tight, StringBuilder writer, RenderState state)
    {
        writer.Append(item.Checked is null ? "<li>" : "<li class=\"task-list-item\">");
        if (item.Checked is not null)
        {
            writer.Append(item.Checked.Value
                ? "<input disabled=\"disabled\" type=\"checkbox\" checked=\"checked\" /> "
                : "<input disabled=\"disabled\" type=\"checkbox\" /> ");
        }

        if (tight)
        {
            var childCount = 0;
            foreach (var child in item.Children)
            {
                if (childCount > 0)
                {
                    writer.Append('\n');
                }

                if (child is LithoParagraph paragraph)
                {
                    ArgumentNullException.ThrowIfNull(paragraph.Inlines, "inlines");
                    RenderInlineTree(paragraph.Inlines, writer, state.ResolveLink, state.Footnotes, state.Origins);
                }
                else
                {
                    var childStart = writer.Length;
                    RenderBlock(child, writer, state);
                    while (writer.Length > childStart && writer[writer.Length - 1] == '\n')
                    {
                        writer.Length--;
                    }
                }

                childCount++;
            }

            if (childCount > 1)
            {
                writer.Append('\n');
            }
        }
        else
        {
            foreach (var child in item.Children)
            {
                RenderBlock(child, writer, state);
            }
        }

        writer.Append("</li>\n");
    }

    private static void RenderRow(
        IReadOnlyList<IReadOnlyList<LithoInline>> cells,
        IReadOnlyList<string> align,
        bool header,
        StringBuilder writer, RenderState state)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            var style = i < align.Count && align[i].Length != 0 ? $" style=\"text-align: {align[i]};\"" : string.Empty;
            writer.Append(header ? $"<th{style}>" : $"<td{style}>");
            RenderInlineTree(cells[i], writer, state.ResolveLink, state.Footnotes, state.Origins);

            writer.Append(header ? "</th>\n" : "</td>\n");
        }
    }
}
