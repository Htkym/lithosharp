using LithoSharp.Content.Compilation;
using Syntamark;

namespace LithoSharp.Tests;

public sealed class LithoTightItemRendererTests
{
    [Test]
    public async Task TightItemsPreserveEmptyChildrenAndParagraphLineFeeds()
    {
        MarkdownBlock[] blocks =
        [
            new MarkdownListNode(false, 1,
            [
                new MarkdownItemNode([], null, default),
                new MarkdownItemNode([new MarkdownParagraphNode([new MarkdownHtmlInlineNode("tail\n", default)], default), null!], null, default)
            ], true, default)
        ];

        await Assert.That(LithoHtmlRenderer.RenderHtml(blocks, []))
            .IsEqualTo("<ul>\n<li></li>\n<li>tail\n\n\n</li>\n</ul>\n");
    }

    [Test]
    public async Task TightBlockChildrenShareHeadingTraversalWithFollowingBlocks()
    {
        MarkdownBlock[] blocks =
        [
            new MarkdownListNode(false, 1,
            [
                new MarkdownItemNode(
                [
                    new MarkdownHeadingNode(2, [new MarkdownHtmlInlineNode("inside", default)], default),
                    new MarkdownQuoteNode([new MarkdownHeadingNode(3, [new MarkdownHtmlInlineNode("nested", default)], default)], default)
                ], null, default)
            ], true, default),
            new MarkdownHeadingNode(2, [new MarkdownHtmlInlineNode("after", default)], default)
        ];

        await Assert.That(LithoHtmlRenderer.RenderHtml(blocks, ["first", "nested", "last"]))
            .IsEqualTo("<ul>\n<li><h2 id=\"first\">inside</h2>\n"
                + "<blockquote>\n<h3 id=\"nested\">nested</h3>\n</blockquote>\n"
                + "</li>\n</ul>\n<h2 id=\"last\">after</h2>\n");
    }

    [Test]
    public async Task DistinctEqualHeadingsKeepTheirAssignedIds()
    {
        MarkdownInline[] inlines = [new MarkdownHtmlInlineNode("same", default)];
        var span = new SourceSpan(7, 4);
        MarkdownBlock[] blocks =
        [
            new MarkdownHeadingNode(2, inlines, span),
            new MarkdownHeadingNode(2, inlines, span)
        ];

        await Assert.That(LithoHtmlRenderer.RenderHtml(blocks, ["first", "second"]))
            .IsEqualTo("<h2 id=\"first\">same</h2>\n<h2 id=\"second\">same</h2>\n");
    }

    [Test]
    public async Task TightParagraphNullInlinesKeepTheArgumentName()
    {
        MarkdownBlock[] blocks =
        [
            new MarkdownListNode(false, 1,
                [new MarkdownItemNode([new MarkdownParagraphNode(null!, default)], null, default)], true, default)
        ];
        ArgumentNullException? failure = null;
        try
        {
            _ = LithoHtmlRenderer.RenderHtml(blocks, []);
        }
        catch (ArgumentNullException exception)
        {
            failure = exception;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.ParamName).IsEqualTo("inlines");
    }
}
