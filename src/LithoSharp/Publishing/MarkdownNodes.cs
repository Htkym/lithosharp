using LithoSharp.Content.Compilation;
using Syntamark.Compilation;
using static LithoSharp.HtmlNode;

namespace LithoSharp;

internal sealed class MarkdownNodes(DocsSite site, GuidePage page, RouteGraph routes, IReadOnlyDictionary<LithoCode, string> excerpts)
{
    internal IEnumerable<HtmlNode> Convert(IReadOnlyList<LithoBlock> blocks, bool strip)
    {
        foreach (var block in blocks)
        {
            if (strip && ReferenceEquals(block, page.Blocks[0]))
                continue;
            var node = block switch
            {
                LithoHeading h => HeadingNode(h),
                LithoParagraph p => Element("p", Inline(p.Inlines)),
                LithoBreak => new("hr"),
                LithoCode code => Element("pre", new HtmlNode("code", excerpts.GetValueOrDefault(code) ?? code.Text)
                    .With(("class", string.IsNullOrEmpty(code.Info) ? null : "language-" + code.Info))),
                LithoHtmlBlock raw => Text(raw.Text),
                LithoQuote quote => Element("blockquote", Convert(quote.Children, false).ToArray()),
                LithoAdmonition notice => Element("aside", [new("strong", notice.Title), .. Convert(notice.Children, false)])
                    .With(("role", "note"), ("class", "mdx-admonition mdx-" + notice.Kind)),
                LithoDirective { Name: "component" } directive => Component(directive),
                LithoDirective directive => Element("div", Convert(directive.Children, false).ToArray())
                    .With(("class", directive.Name)),
                LithoList list => Element(list.Ordered ? "ol" : "ul", list.Items.Select(item =>
                    Element("li", [.. item.Checked is bool check ? new[] { new HtmlNode("input").With(
                        ("type", "checkbox"), ("disabled", ""), ("checked", check ? "" : null)) } : [],
                        .. Convert(item.Children, false)])).ToArray())
                    .With(("start", list.Ordered && list.Start != 1 ? list.Start.ToString() : null)),
                LithoMath math => new HtmlNode("div", math.Content).With(("class", "math")),
                LithoTable t => Element("table", t.Rows.Select((row, i) =>
                    Element("tr", row.Select((cell, column) => Element(i == 0 ? "th" : "td", Inline(cell))
                        .With(("align", t.Align.ElementAtOrDefault(column)))).ToArray())).ToArray()),
                LithoFootnoteDefinition foot => Element("aside", Convert(foot.Children, false).ToArray())
                    .With(("class", "footnote"), ("id", $"fn-{foot.Number}")),
                _ => throw new InvalidDataException($"{page.Path}: Unsupported Markdown block.")
            };
            if (block is LithoHeading heading)
            {
                var id = page.Headings[heading].Id;
                var aliases = page.Source?.AnchorAliases.AsEnumerable() ?? [];
                foreach (var alias in aliases.Concat(page.OldIds).Where(kv => kv.Value == id)
                    .Select(kv => kv.Key).Except(page.Aliases, StringComparer.Ordinal))
                    yield return new HtmlNode("span").With(("id", alias), ("aria-hidden", "true"));
            }
            yield return node.Located(block.Span.Start, block.Span.Length);
        }
    }

    private HtmlNode Link(LithoLink link, int offset)
    {
        var url = link.Url;
        if (page.Source?.LinkTargets?.TryGetValue(url, out var captured) == true)
        {
            if (captured is null)
                return new HtmlNode("span", link.Image ? LithoLegacyTextPolicy.Label(link.Label) : null)
                    .With(("class", "okf-unresolved"), ("data-okf-target", url));
            url = captured;
        }
        else
            url = routes.Link(page, url, offset);
        return link.Image
            ? new HtmlNode("img").With(("src", url), ("title", link.Title), ("alt", LithoLegacyTextPolicy.Label(link.Label)))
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

    private HtmlNode Component(LithoDirective node)
    {
        if (node.Children.Count != 0 || page.Directives is null || !page.Directives.TryGetValue(node.Span.Start, out var item) || site.Component is null)
            throw new InvalidDataException($"{page.Position(node.Span.Start)}: Invalid or unregistered component.");
        return site.Component(item.Name, item.Attributes);
    }

    private HtmlNode HeadingNode(LithoHeading h)
    {
        var heading = page.Headings[h];
        var content = Inline(h.Inlines);
        if (content.LastOrDefault() is { Tag: "", Value: { } last } && last.EndsWith(" {#" + heading.Id + "}", StringComparison.Ordinal))
            content[^1] = Text(last[..^(heading.Id.Length + 4)]);
        return Element("h" + Math.Max(2, (int)h.Level), content).With(("id", heading.Id));
    }

    private HtmlNode[] Inline(IReadOnlyList<LithoInline> inlines)
    {
        var nodes = new List<HtmlNode>(inlines.Count);
        var stack = new Stack<(HtmlNode Node, List<HtmlNode> Parent)>();
        foreach (var (inline, exit) in LithoInline.Walk(inlines, includeImageLabels: false))
        {
            if (exit)
            {
                var (container, parent) = stack.Pop();
                parent.Add(container.Nest(nodes.ToArray()));
                nodes = parent;
                continue;
            }
            var offset = inline is LithoLink { LinkSyntax.Target: { Length: > 0 } target } ? target.Start : inline.Span.Start;
            var node = inline switch
            {
                LithoText t => Text(t.Text),
                LithoCodeSpan c => new HtmlNode("code", c.Code),
                LithoEmphasis e => new(e.Level == 2 ? "strong" : "em"),
                LithoStrike => new("del"),
                LithoLineBreak b => b.Hard ? new("br") : Text("\n"),
                LithoLink l => Link(l, offset),
                LithoAutolink a => Anchor(routes.Link(page, a.Href, offset), text: a.Text),
                LithoMathInline math => new HtmlNode("span", math.Content).With(("class", "math")),
                LithoFootnoteReference foot => new HtmlNode("a", foot.Label).With(("href", "#fn-" + foot.Number)),
                LithoHtmlInline html => Text(html.Text),
                _ => throw new InvalidDataException($"{page.Position(offset)}: Unsupported Markdown inline.")
            };
            node = node.Located(offset, inline.Span.Length);
            if (inline is LithoEmphasis or LithoStrike or LithoLink { Image: false })
            {
                stack.Push((node, nodes));
                nodes = [];
            }
            else
                nodes.Add(node);
        }
        return nodes.ToArray();
    }
}
