using Syntamark;
namespace LithoSharp.Content.Compilation;

internal sealed partial class LithoMarkdownCompiler
{
    private static (DocumentSyntax Syntax, DocumentSemantics Semantics) Map(
        PreparedTree prepared,
        MarkdownAnalysisResult analysis,
        DocumentSource source,
        CancellationToken cancellationToken)
    {
        var document = prepared.Blocks;
        var blocks = new List<SyntaxBlock>();
        var headings = new List<DocumentHeading>();
        var links = new List<DocumentLink>();
        var assets = new List<DocumentAsset>();
        var diagnostics = LithoLimits.MapDiagnostics(analysis, source.FilePath, source.BodyStartLine,
            cancellationToken: cancellationToken).ToList();
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, source.FilePath, source.BodyStartLine) is { } incomplete)
        {
            diagnostics.Add(incomplete);
        }

        var headingIndex = new Counter();
        MapInto(document, analysis.RawText, source.BodyStartOffset, blocks, headings, links, assets, prepared, headingIndex,
            cancellationToken);
        foreach (var reference in prepared.Footnotes.References)
            links.Add(new DocumentLink(Slice(analysis.RawText, reference.Span),
                "#" + prepared.Footnotes.DefinitionId(reference.Number!.Value), null, false, reference.Span.Shift(source.BodyStartOffset)));
        links.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        return (
            new DocumentSyntax(blocks),
            new DocumentSemantics(
                source,
                DocumentSemantics.TitleOf(headings),
                MarkdownText.Plain(document),
                headings,
                links,
                assets,
                Components: [],
                Diagnostics: diagnostics));
    }

    private sealed class Counter
    {
        public int Value;
    }

    private static void MapInto(
        IReadOnlyList<MarkdownBlock> blocks,
        string body,
        int shift,
        List<SyntaxBlock> syntax,
        List<DocumentHeading> headings,
        List<DocumentLink> links,
        List<DocumentAsset> assets,
        PreparedTree prepared,
        Counter headingIndex,
        CancellationToken cancellationToken)
    {
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (block)
            {
                case MarkdownHeadingNode heading:
                    syntax.Add(new SyntaxBlock(BlockKind.Heading, heading.Span.Shift(shift), heading.Level));
                    break;
                case MarkdownParagraphNode paragraph:
                    syntax.Add(new SyntaxBlock(BlockKind.Paragraph, paragraph.Span.Shift(shift), 0));
                    break;
                case MarkdownCodeNode code:
                    syntax.Add(new SyntaxBlock(BlockKind.Code, code.Span.Shift(shift), 0));
                    break;
                case MarkdownQuoteNode quote:
                    syntax.Add(new SyntaxBlock(BlockKind.Quote, quote.Span.Shift(shift), 0));
                    break;
                case MarkdownAdmonitionNode admonition:
                    syntax.Add(new SyntaxBlock(BlockKind.Admonition, admonition.Span.Shift(shift), 0));
                    break;
                case MarkdownDirectiveNode directive:
                    syntax.Add(new SyntaxBlock(BlockKind.Directive, directive.Span.Shift(shift), 0));
                    break;
                case MarkdownMathNode math:
                    syntax.Add(new SyntaxBlock(BlockKind.Math, math.Span.Shift(shift), 0));
                    break;
                case MarkdownListNode list:
                    syntax.Add(new SyntaxBlock(BlockKind.List, list.Span.Shift(shift), 0));
                    break;
                case MarkdownTableNode table:
                    syntax.Add(new SyntaxBlock(BlockKind.Table, table.Span.Shift(shift), 0));
                    break;
                case MarkdownBreakNode:
                    syntax.Add(new SyntaxBlock(BlockKind.ThematicBreak, block.Span.Shift(shift), 0));
                    break;
            }

            CollectSemantics(block, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
        }
    }

    private static void CollectSemantics(
        MarkdownBlock block,
        string body,
        int shift,
        List<DocumentHeading> headings,
        List<DocumentLink> links,
        List<DocumentAsset> assets,
        PreparedTree prepared,
        Counter headingIndex,
        CancellationToken cancellationToken)
    {
        switch (block)
        {
            case MarkdownHeadingNode heading:
                {
                    var ordinal = headingIndex.Value++;
                    var id = ordinal < prepared.HeadingIds.Count ? prepared.HeadingIds[ordinal] : "section";
                    var text = ordinal < prepared.HeadingTexts.Count ? prepared.HeadingTexts[ordinal] : string.Empty;
                    headings.Add(new DocumentHeading(
                        text,
                        id,
                        heading.Level,
                        heading.Level == 1 ? 2 : heading.Level,
                        heading.Span.Shift(shift)));
                    MapInlines(heading.Inlines, body, shift, links, assets, cancellationToken);
                    break;
                }

            case MarkdownParagraphNode paragraph:
                MapInlines(paragraph.Inlines, body, shift, links, assets, cancellationToken);
                break;
            case MarkdownQuoteNode quote:
                foreach (var child in quote.Children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CollectSemantics(child, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
                }

                break;
            case MarkdownAdmonitionNode admonition:
                foreach (var child in admonition.Children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CollectSemantics(child, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
                }

                break;
            case MarkdownDirectiveNode directive:
                foreach (var child in directive.Children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CollectSemantics(child, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
                }

                break;
            case MarkdownFootnoteDefinitionNode { IsDuplicate: false, Number: not null } footnote:
                foreach (var child in footnote.Children)
                    CollectSemantics(child, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
                break;
            case MarkdownListNode list:
                foreach (var item in list.Items)
                {
                    foreach (var child in item.Children)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CollectSemantics(child, body, shift, headings, links, assets, prepared, headingIndex, cancellationToken);
                    }
                }

                break;
            case MarkdownTableNode table:
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row)
                    {
                        MapInlines(cell, body, shift, links, assets, cancellationToken);
                    }
                }

                break;
        }
    }

    private static void MapInlines(
        IReadOnlyList<MarkdownInline> inlines,
        string body,
        int shift,
        List<DocumentLink> links,
        List<DocumentAsset> assets,
        CancellationToken cancellationToken)
    {
        foreach (var (inline, exit) in MarkdownInline.Walk(inlines, cancellationToken: cancellationToken))
        {
            if (exit)
                continue;
            switch (inline)
            {
                case MarkdownLinkNode link:
                    {
                        links.Add(new DocumentLink(
                            Slice(body, link.Span),
                            link.Url,
                            link.Title,
                            link.Image,
                            link.Span.Shift(shift)));
                        if (link.Image)
                        {
                            assets.Add(new DocumentAsset(link.Url, link.Span.Shift(shift)));
                        }

                        break;
                    }

                case MarkdownAutolinkNode autolink:
                    links.Add(new DocumentLink(
                        autolink.Text, autolink.Href, null, false, autolink.Span.Shift(shift)));
                    break;
            }
        }
    }

    private static string Slice(string body, SourceSpan span)
    {
        if (span.IsEmpty || span.Start >= body.Length)
        {
            return string.Empty;
        }

        return body.Substring(span.Start, Math.Min(span.Length, body.Length - span.Start));
    }

}
