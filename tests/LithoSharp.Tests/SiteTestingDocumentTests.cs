using LithoSharp.Testing;

namespace LithoSharp.Tests;

public sealed class SiteTestingDocumentTests
{
    [Test]
    public async Task AssertionsMatchEncodedTextMetaAttributesAndUrls()
    {
        using var document = SiteTestDocument.Parse("<html><head><meta name='description' content='line 1\nline 2'><meta property='og:title' content=\"A 'quoted' value\"></head><body><a href=\"/docs?a=1&amp;b=2\">link</a><img src='/image.png'><p>&lt;safe&gt;</p></body></html>");
        document.AssertElement("p");
        document.AssertText("p", "<safe>");
        document.AssertMeta("description", "line 1\nline 2");
        document.AssertMeta("og:title", "A 'quoted' value", property: true);
        document.AssertLink("/docs?a=1&b=2");
        document.AssertImage("/image.png");
        await Assert.That(document.Snapshot.Title).IsEqualTo("");
    }

    [Test]
    public void RenderedNodesAndEmptyDocumentsExposeSnapshots()
    {
        using var article = SiteTestDocument.Render(HtmlNode.Element("main", new HtmlNode("p", "<component>")));
        article.AssertText("p", "<component>");
        using var empty = SiteTestDocument.Parse("");
        _ = empty.Snapshot;
    }

    [Test]
    public async Task MismatchesAndInvalidInputsFailClearly()
    {
        using var document = SiteTestDocument.Parse("<p class='actual'>actual text</p>");
        await Assert.That(() => document.AssertElement("missing")).Throws<SiteTestException>();
        await Assert.That(() => document.AssertAttribute("p", "class", "x")).Throws<SiteTestException>();
        await Assert.That(() => document.AssertMeta("description", "x")).Throws<SiteTestException>();
        await Assert.That(() => SiteTestDocument.Parse(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => document.AssertElement(" ")).Throws<ArgumentException>();
        await Assert.That(() => document.AssertAttribute("p", null!, "x")).Throws<ArgumentNullException>();
        await Assert.That(() => document.AssertText("p", "x")).Throws<SiteTestException>();
        await Assert.That(() => SiteTestDocument.Render(null!)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task DisposeRejectsFurtherAssertions()
    {
        var document = SiteTestDocument.Parse("<p>x</p>");
        document.Dispose();
        await Assert.That(() => document.AssertElement("p")).Throws<ObjectDisposedException>();
        await Assert.That(() => _ = document.Snapshot).Throws<ObjectDisposedException>();
    }
}
