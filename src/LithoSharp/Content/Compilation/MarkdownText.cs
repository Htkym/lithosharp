using Syntamark;
using System.Text;

namespace LithoSharp.Content.Compilation;

internal static class MarkdownText
{
    internal static string Label(IReadOnlyList<MarkdownInline> inlines)
    {
        var writer = new StringBuilder();
        LabelInto(inlines, writer);
        return writer.ToString();
    }

    internal static string Plain(IReadOnlyList<MarkdownBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var writer = new StringBuilder();
        foreach (var block in blocks)
            BlockInto(block, writer);
        return writer.ToString();
    }

    private static void LabelInto(IReadOnlyList<MarkdownInline> inlines, StringBuilder writer)
    {
        foreach (var (inline, exit) in MarkdownInline.Walk(inlines))
            if (!exit)
                writer.Append(inline.Text);
    }

    private static void BlockInto(MarkdownBlock block, StringBuilder writer)
    {
        switch (block)
        {
            case MarkdownParagraphNode paragraph:
                LabelInto(paragraph.Inlines, writer);
                writer.Append('\n');
                break;
            case MarkdownHeadingNode heading:
                LabelInto(heading.Inlines, writer);
                writer.Append('\n');
                break;
            case MarkdownCodeNode code:
                writer.Append(code.Text.TrimEnd('\n'));
                writer.Append('\n');
                break;
            case MarkdownQuoteNode quote:
                foreach (var child in quote.Children)
                {
                    BlockInto(child, writer);
                }

                break;
            case MarkdownAdmonitionNode admonition:
                foreach (var child in admonition.Children)
                {
                    BlockInto(child, writer);
                }

                break;
            case MarkdownDirectiveNode directive:
                foreach (var child in directive.Children)
                {
                    BlockInto(child, writer);
                }

                break;
            case MarkdownFootnoteDefinitionNode { IsDuplicate: false, Number: not null } footnote:
                foreach (var child in footnote.Children)
                    BlockInto(child, writer);
                break;
            case MarkdownHtmlBlockNode html:
                writer.Append(html.Text);
                writer.Append('\n');
                break;
            case MarkdownMathNode math:
                writer.Append(math.Formula);
                writer.Append('\n');
                break;
            case MarkdownListNode list:
                foreach (var item in list.Items)
                {
                    if (item.Checked is true)
                    {
                        writer.Append("[x] ");
                    }
                    else if (item.Checked is false)
                    {
                        writer.Append("[ ] ");
                    }

                    foreach (var child in item.Children)
                    {
                        BlockInto(child, writer);
                    }
                }

                break;
            case MarkdownTableNode table:
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row)
                    {
                        LabelInto(cell, writer);
                        writer.Append(' ');
                    }
                }

                break;
            case MarkdownBreakNode:
                break;
        }
    }

}
