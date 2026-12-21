using Syntamark;
using System.Text;

namespace LithoSharp.Content.Compilation;

internal static partial class LithoHtmlRenderer
{
    private static void RenderInlineTree(IReadOnlyList<MarkdownInline> inlines, StringBuilder writer,
        Func<string, bool, MarkdownLinkProjection?>? resolveLink = null, MarkdownFootnoteRenderPlan? footnotes = null,
        ICollection<MarkdownRenderOrigin>? origins = null)
    {
        var linkClosings = new Stack<string>();
        var deferredFootnotes = new Stack<List<MarkdownFootnoteReferenceNode>>();
        foreach (var (inline, exit) in MarkdownInline.Walk(inlines, includeImageLabels: false))
        {
            if (exit)
            {
                if (inline is MarkdownLinkNode)
                {
                    writer.Append(linkClosings.Pop());
                    var references = deferredFootnotes.Pop();
                    if (deferredFootnotes.TryPeek(out var outer))
                        outer.AddRange(references);
                    else
                        foreach (var reference in references)
                            RenderFootnoteReference(reference, writer, footnotes);
                    continue;
                }
                writer.Append(inline switch
                {
                    MarkdownEmphasisNode { Level: 2 } => "</strong>",
                    MarkdownEmphasisNode => "</em>",
                    MarkdownStrikeNode => "</del>",
                    _ => string.Empty,
                });
                continue;
            }
            switch (inline)
            {
                case MarkdownTextNode text:
                    AppendEncoded(writer, text.Text);
                    break;
                case MarkdownEmphasisNode emphasis:
                    writer.Append(emphasis.Level == 2 ? "<strong>" : "<em>");
                    break;
                case MarkdownStrikeNode strike:
                    writer.Append("<del>");
                    break;
                case MarkdownCodeSpanNode code:
                    writer.Append("<code>");
                    AppendEncoded(writer, code.Code);
                    writer.Append("</code>");
                    break;
                case MarkdownLinkNode link:
                    var projection = resolveLink?.Invoke(link.Url, link.Image);
                    if (projection is { Url: null } unavailable)
                    {
                        writer.Append("<span class=\"okf-unresolved\" data-okf-target=\"");
                        AppendEncoded(writer, unavailable.OriginalTarget ?? link.Url);
                        writer.Append("\">");
                        if (link.Image)
                        {
                            AppendEncoded(writer, RenderLabelText(link.Label));
                            writer.Append("</span>");
                        }
                        else
                        {
                            linkClosings.Push("</span>");
                            deferredFootnotes.Push([]);
                        }
                        break;
                    }
                    var target = projection?.Url ?? link.Url;
                    if (link.Image)
                    {
                        writer.Append("<img src=\"");
                        var sourceStart = writer.Length;
                        AppendEncoded(writer, target);
                        MarkdownRenderOrigin.Capture(origins, sourceStart, writer.Length,
                            link.TargetRawSpan is { Length: > 0 } imageTarget ? imageTarget : link.Span,
                            tokenOnly: link.TargetRawSpan is not { Length: > 0 });
                        writer.Append("\" alt=\"");
                        AppendEncoded(writer, RenderLabelText(link.Label));
                        writer.Append('"');
                        if (link.Title is not null)
                        {
                            writer.Append(" title=\"");
                            AppendEncoded(writer, link.Title);
                            writer.Append('"');
                        }

                        writer.Append(" />");
                    }
                    else
                    {
                        linkClosings.Push("</a>");
                        deferredFootnotes.Push([]);
                        writer.Append("<a href=\"");
                        var targetStart = writer.Length;
                        AppendEncoded(writer, target);
                        MarkdownRenderOrigin.Capture(origins, targetStart, writer.Length,
                            link.TargetRawSpan is { Length: > 0 } linkTarget ? linkTarget : link.Span,
                            tokenOnly: link.TargetRawSpan is not { Length: > 0 });
                        writer.Append('"');
                        if (link.Title is not null)
                        {
                            writer.Append(" title=\"");
                            AppendEncoded(writer, link.Title);
                            writer.Append('"');
                        }

                        writer.Append('>');
                    }

                    break;
                case MarkdownAutolinkNode autolink:
                    var autolinkProjection = resolveLink?.Invoke(autolink.Href, false);
                    if (autolinkProjection is { Url: null } unavailableAutolink)
                    {
                        writer.Append("<span class=\"okf-unresolved\" data-okf-target=\"");
                        AppendEncoded(writer, unavailableAutolink.OriginalTarget ?? autolink.Href);
                        writer.Append("\">");
                        AppendEncoded(writer, autolink.Text);
                        writer.Append("</span>");
                        break;
                    }
                    writer.Append("<a href=\"");
                    var autolinkStart = writer.Length;
                    AppendEncoded(writer, autolinkProjection?.Url ?? autolink.Href);
                    MarkdownRenderOrigin.Capture(origins, autolinkStart, writer.Length, autolink.Span, tokenOnly: true);
                    writer.Append("\">");
                    AppendEncoded(writer, autolink.Text);
                    writer.Append("</a>");
                    break;
                case MarkdownMathInlineNode math:
                    writer.Append("<span class=\"math\">\\(");
                    AppendEncoded(writer, math.Formula);
                    writer.Append("\\)</span>");
                    break;
                case MarkdownLineBreakNode lineBreak:
                    writer.Append(lineBreak.Hard ? "<br />\n" : "\n");
                    break;
                case MarkdownFootnoteReferenceNode reference:
                    if (reference.Number is { } number && footnotes?.ReferenceId(number, reference.Occurrence) is not null
                        && deferredFootnotes.TryPeek(out var deferred))
                        deferred.Add(reference);
                    else
                        RenderFootnoteReference(reference, writer, footnotes);
                    break;
                case MarkdownHtmlInlineNode html:
                    AppendEncoded(writer, html.Text);
                    break;
                default:
                    throw new InvalidOperationException("Unresolved raw text reached the renderer.");
            }
        }
    }

    private static string RenderLabelText(IReadOnlyList<MarkdownInline> label) => MarkdownText.Label(label);

    private static void RenderFootnoteReference(MarkdownFootnoteReferenceNode reference, StringBuilder writer,
        MarkdownFootnoteRenderPlan? footnotes)
    {
        if (reference.Number is { } number && footnotes?.DefinitionId(number) is { } definitionId
            && footnotes.ReferenceId(number, reference.Occurrence) is { } referenceId)
        {
            writer.Append("<sup class=\"footnote-ref\" id=\"").Append(referenceId)
                .Append("\"><a href=\"#").Append(definitionId).Append("\" role=\"doc-noteref\">")
                .Append(MarkdownFootnoteRenderPlan.Number(number)).Append("</a></sup>");
        }
        else
        {
            writer.Append("[^");
            AppendEncoded(writer, reference.Label);
            writer.Append(']');
        }
    }

    private static void RenderFootnotes(StringBuilder writer, RenderState state)
    {
        if (state.Footnotes.Definitions.Count == 0)
            return;
        writer.Append("<section class=\"footnotes\" role=\"doc-endnotes\">\n<ol>\n");
        foreach (var definition in state.Footnotes.Definitions)
        {
            var number = definition.Number!.Value;
            writer.Append("<li id=\"").Append(state.Footnotes.DefinitionId(number)).Append("\" value=\"")
                .Append(MarkdownFootnoteRenderPlan.Number(number)).Append("\">\n");
            foreach (var child in definition.Children)
                RenderBlock(child, writer, state);
            var backlinks = state.Footnotes.ReferencesFor(number);
            if (backlinks.Count != 0)
            {
                writer.Append("<p class=\"footnote-backlinks\">");
                foreach (var reference in backlinks)
                {
                    writer.Append("<a href=\"#").Append(state.Footnotes.ReferenceId(number, reference.Occurrence))
                        .Append("\" role=\"doc-backlink\" aria-label=\"Back to reference ")
                        .Append(MarkdownFootnoteRenderPlan.Number(number)).Append('-')
                        .Append(MarkdownFootnoteRenderPlan.Number(reference.Occurrence)).Append("\">&#8617;</a> ");
                }
                writer.Append("</p>\n");
            }
            writer.Append("</li>\n");
        }
        writer.Append("</ol>\n</section>\n");
    }

    private static void AppendEncodedDiagram(StringBuilder writer, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var replacement = text[i] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                _ => null
            };
            if (replacement is null)
            {
                continue;
            }

            var length = i - start;
            if (length != 0)
            {
                if (length == 1)
                {
                    writer.Append(text[start]);
                }
                else
                {
                    writer.Append(text, start, length);
                }
            }
            writer.Append(replacement);
            start = i + 1;
        }
        var remaining = text.Length - start;
        if (remaining == 1)
        {
            writer.Append(text[start]);
        }
        else if (remaining > 1)
        {
            writer.Append(text, start, remaining);
        }
    }

    private static void AppendEncoded(StringBuilder writer, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var replacement = text[i] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                _ => null
            };
            if (replacement is null)
            {
                continue;
            }

            var length = i - start;
            if (length != 0)
            {
                if (length == 1)
                {
                    writer.Append(text[start]);
                }
                else
                {
                    writer.Append(text, start, length);
                }
            }
            writer.Append(replacement);
            start = i + 1;
        }
        var remaining = text.Length - start;
        if (remaining == 1)
        {
            writer.Append(text[start]);
        }
        else if (remaining > 1)
        {
            writer.Append(text, start, remaining);
        }
    }
}
