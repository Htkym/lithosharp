using LithoSharp.Content.Compilation;
using Syntamark;
using static LithoSharp.HtmlNode;

namespace LithoSharp;

internal sealed class MarkdownNodes(DocsSite site, GuidePage page, RouteGraph routes, IReadOnlyDictionary<MarkdownCodeNode, string> excerpts)
{
    private string? FenceHeader(MarkdownCodeNode code)
    {
        var block = page.Body.AsSpan(code.Span.Start, code.Span.Length).TrimStart();
        if (block.IsEmpty || block[0] != (char)96 && block[0] != '~')
            return code.Info;
        var end = block.IndexOfAny('\r', '\n');
        return end < 0 ? code.Info : block[..end].TrimStart(block[0]).Trim().ToString();
    }

    private MarkdownFootnoteRenderPlan Footnotes => field ??= MarkdownFootnoteRenderPlan.Create(page.Blocks,
        page.Headings.Values.Select(h => h.Id).Concat(page.AliasIds).Concat(page.Aliases).ToArray(), default);

    internal IEnumerable<HtmlNode> Convert(IReadOnlyList<MarkdownBlock> blocks, bool strip)
    {
        foreach (var block in blocks)
        {
            if (strip && ReferenceEquals(block, page.Blocks[0])
                || block is MarkdownFootnoteDefinitionNode { IsDuplicate: true } or MarkdownFootnoteDefinitionNode { Number: null })
                continue;
            var node = block switch
            {
                MarkdownHeadingNode h => HeadingNode(h),
                MarkdownParagraphNode p => Element("p", Inline(p.Inlines)),
                MarkdownBreakNode => new("hr"),
                MarkdownCodeNode code => Element("pre", CodeHighlighter.Highlight(excerpts.GetValueOrDefault(code) ?? code.Text, FenceHeader(code))),
                MarkdownHtmlBlockNode raw => Text(raw.Text),
                MarkdownQuoteNode quote => Element("blockquote", Convert(quote.Children, false).ToArray()),
                MarkdownAdmonitionNode notice => Element("aside", [new("strong", notice.Title), .. Convert(notice.Children, false)])
                    .With(("role", "note"), ("class", "mdx-admonition mdx-" + notice.Name)),
                MarkdownDirectiveNode { Name: "component" } directive => Component(directive),
                MarkdownDirectiveNode directive => Element("div", Convert(directive.Children, false).ToArray())
                    .With(("class", directive.Name)),
                MarkdownListNode list => Element(list.Ordered ? "ol" : "ul", list.Items.Select(item =>
                    Element("li", [.. item.Checked is bool check ? new[] { new HtmlNode("input").With(
                        ("type", "checkbox"), ("disabled", ""), ("checked", check ? "" : null)) } : [],
                        .. Convert(item.Children, false)])).ToArray())
                    .With(("start", list.Ordered && list.Start != 1 ? list.Start.ToString() : null)),
                MarkdownMathNode math => new HtmlNode("div", math.Formula).With(("class", "math")),
                MarkdownTableNode t => Element("table", t.Rows.Select((row, i) =>
                    Element("tr", row.Select((cell, column) => Element(i == 0 ? "th" : "td", Inline(cell))
                        .With(("align", t.Align.ElementAtOrDefault(column)))).ToArray())).ToArray()),
                MarkdownFootnoteDefinitionNode foot => Element("aside", Convert(foot.Children, false).ToArray())
                    .With(("class", "footnote"), ("id", Footnotes.DefinitionId(foot.Number!.Value))),
                _ => throw new InvalidDataException($"{page.Path}: Unsupported Markdown block.")
            };
            if (block is MarkdownHeadingNode heading)
            {
                var id = page.Headings[heading].Id;
                foreach (var alias in page.AliasesFor(id).Except(page.Aliases, StringComparer.Ordinal))
                    yield return new HtmlNode("span").With(("id", alias), ("aria-hidden", "true"));
            }
            yield return node.Located(block.Span.Start, block.Span.Length);
        }
    }

    private HtmlNode Link(MarkdownLinkNode link, int offset)
    {
        var url = link.Url;
        if (page.Source?.LinkTargets?.TryGetValue(url, out var captured) == true)
        {
            if (captured is null)
                return new HtmlNode("span", link.Image ? MarkdownText.Label(link.Label) : null)
                    .With(("class", "okf-unresolved"), ("data-okf-target", url));
            url = captured;
        }
        else
            url = routes.Link(page, url, offset);
        return link.Image
            ? new HtmlNode("img").With(("src", url), ("title", link.Title), ("alt", MarkdownText.Label(link.Label)))
            : Anchor(url, link.Title);
    }

    private HtmlNode Anchor(string url, string? title = null, string? text = null)
    {
        var origin = site.BaseUri;
        var external = Uri.TryCreate(origin, url, out var target) && target.Scheme is "http" or "https"
            && (target.Authority != origin.Authority || target.Scheme != origin.Scheme);
        return new HtmlNode("a", text).With(("href", url), ("title", title),
            ("target", external ? "_blank" : null), ("rel", external ? "noopener noreferrer" : null));
    }

    private HtmlNode Component(MarkdownDirectiveNode node)
    {
        if (node.Children.Count != 0 || page.Directives is null || !page.Directives.TryGetValue(node.Span.Start, out var item) || site.Component is null)
            throw new InvalidDataException($"{page.Position(node.Span.Start)}: Invalid or unregistered component.");
        return site.Component(item.Name, item.Attributes);
    }

    private HtmlNode HeadingNode(MarkdownHeadingNode h)
    {
        var heading = page.Headings[h];
        var content = Inline(h.Inlines);
        if (content.LastOrDefault() is { Tag: "", Value: { } last } && last.EndsWith(" {#" + heading.Id + "}", StringComparison.Ordinal))
            content[^1] = Text(last[..^(heading.Id.Length + 4)]);
        return Element("h" + Math.Max(2, heading.Level), content).With(("id", heading.Id));
    }

    private HtmlNode[] Inline(IReadOnlyList<MarkdownInline> inlines)
    {
        var nodes = new List<HtmlNode>(inlines.Count);
        var stack = new Stack<(HtmlNode Node, List<HtmlNode> Parent)>();
        List<HtmlNode>? deferred = null;
        var insideLink = false;
        foreach (var (inline, exit) in MarkdownInline.Walk(inlines, includeImageLabels: false))
        {
            if (exit)
            {
                var (container, parent) = stack.Pop();
                parent.Add(container.Nest(nodes.ToArray()));
                if (inline is MarkdownLinkNode)
                {
                    insideLink = false;
                    if (deferred is not null)
                    {
                        parent.AddRange(deferred);
                        deferred.Clear();
                    }
                }
                nodes = parent;
                continue;
            }
            var offset = inline is MarkdownLinkNode { TargetRawSpan: { Length: > 0 } target } ? target.Start : inline.Span.Start;
            var node = inline switch
            {
                MarkdownTextNode t => Text(t.Text),
                MarkdownCodeSpanNode c when !insideLink && page.ApiSymbols is null && routes.Symbol(c.Code) is { } symbol =>
                    Element("a", new HtmlNode("code", c.Code)).With(("href", symbol)),
                MarkdownCodeSpanNode c => new HtmlNode("code", c.Code),
                MarkdownEmphasisNode e => new(e.Level == 2 ? "strong" : "em"),
                MarkdownStrikeNode => new("del"),
                MarkdownLineBreakNode b => b.Hard ? new("br") : Text("\n"),
                MarkdownLinkNode l => Link(l, offset),
                MarkdownAutolinkNode a => Anchor(routes.Link(page, a.Href, offset), text: a.Text),
                MarkdownMathInlineNode math => new HtmlNode("span", math.Formula).With(("class", "math")),
                MarkdownFootnoteReferenceNode { Number: { } number } foot => new HtmlNode("a", foot.Label)
                    .With(("href", "#" + Footnotes.DefinitionId(number))),
                MarkdownFootnoteReferenceNode foot => Text(foot.GetRawText() ?? $"[^{foot.Label}]"),
                MarkdownHtmlInlineNode html => Text(html.Text),
                _ => throw new InvalidDataException($"{page.Position(offset)}: Unsupported Markdown inline.")
            };
            node = node.Located(offset, inline.Span.Length);
            if (insideLink && inline is MarkdownFootnoteReferenceNode { IsResolved: true })
                (deferred ??= []).Add(node);
            else if (inline is MarkdownEmphasisNode or MarkdownStrikeNode or MarkdownLinkNode { Image: false })
            {
                if (inline is MarkdownLinkNode)
                    insideLink = true;
                stack.Push((node, nodes));
                nodes = [];
            }
            else
                nodes.Add(node);
        }
        return nodes.ToArray();
    }
}
