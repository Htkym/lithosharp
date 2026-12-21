using System.Text.Json;
using LithoSharp.Configuration;
using LithoSharp.Build;
using LithoSharp.Content.Compilation;
using LithoSharp.Mdx;

namespace LithoSharp.Tests;

/// <summary>
/// C08: MDX information mapped into the common semantic model, and docs
/// search/TOC wired to it. Dynamic React output stays out of static
/// inferences; final-DOM validation remains responsible for it.
/// </summary>
public sealed class MdxSemanticsTests
{
    private static JsonElement Element<T>(T value) =>
        JsonSerializer.SerializeToElement(value);

    private static MdxDocument Body(string text, int bodyStartLine = 1, int bodyStartOffset = 0) =>
        new(text, bodyStartLine, bodyStartOffset);

    [Test]
    public async Task FromWorker_MapsHeadingsLinksAndTitle()
    {
        var body = Body("intro\n\n## Section\n\nText.\n", bodyStartLine: 4);
        var semantics = MdxSemantics.FromWorker(
            "guide/intro.mdx",
            body,
            Element(new[] { new { depth = 2, text = "Section", line = 6, id = "section" } }),
            Element(new[]
            {
                new { url = "https://example.org/a", line = 8, image = false },
                new { url = "pic.png", line = 8, image = true },
            }),
            Element(Array.Empty<object>()),
            "Section\nText.");

        await Assert.That(semantics.Title).IsNull();
        await Assert.That(semantics.PlainText).IsEqualTo("Section\nText.");
        var heading = semantics.Headings.Single();
        await Assert.That(heading.Text).IsEqualTo("Section");
        await Assert.That(heading.Id).IsEqualTo("section");
        await Assert.That(heading.RawLevel).IsEqualTo(2);
        await Assert.That(heading.OutputLevel).IsEqualTo(2);
        // Worker line 6 is a file line; body starts at file line 4.
        await Assert.That(heading.Span.Start).IsEqualTo("intro\n\n".Length);
        await Assert.That(semantics.Links.Count).IsEqualTo(2);
        await Assert.That(semantics.Links[0].IsImage).IsFalse();
        await Assert.That(semantics.Links[1].IsImage).IsTrue();
        await Assert.That(semantics.Assets.Single().Url).IsEqualTo("pic.png");
        await Assert.That(semantics.Components.Count).IsEqualTo(0);
        await Assert.That(semantics.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(semantics.Source.FilePath).IsEqualTo("guide/intro.mdx");
    }

    [Test]
    public async Task FromWorker_TitleIsFirstH1WithoutDemotion()
    {
        var semantics = MdxSemantics.FromWorker(
            "doc.mdx",
            Body("# Title\n"),
            Element(new[] { new { depth = 1, text = "Title", line = 1 } }),
            Element(Array.Empty<object>()),
            Element(Array.Empty<object>()),
            "Title");

        await Assert.That(semantics.Title).IsEqualTo("Title");
        // MDX headings are not demoted: raw and output levels match.
        await Assert.That(semantics.Headings.Single().OutputLevel).IsEqualTo(1);
    }

    [Test]
    public async Task FromWorker_MapsIslandsAsComponents()
    {
        var semantics = MdxSemantics.FromWorker(
            "doc.mdx",
            Body("text\n"),
            Element(Array.Empty<object>()),
            Element(Array.Empty<object>()),
            Element(new[]
            {
                new { module = "./Counter.jsx", exportName = "default" },
                new { module = "", exportName = "broken" },
            }),
            "text");

        var component = semantics.Components.Single();
        await Assert.That(component.Name).IsEqualTo("./Counter.jsx#default");
    }

    [Test]
    public async Task FromWorker_IgnoresMalformedEntries()
    {
        var semantics = MdxSemantics.FromWorker(
            "doc.mdx",
            Body("a\nb\n"),
            Element(new object?[]
            {
                null,
                new { depth = 0, text = "shallow", line = 1 },
                new { depth = 9, text = "deep", line = 2 },
                new { depth = 2, text = "gone", line = 99 },
            }),
            Element(new object?[] { null, new { url = "https://example.org/a", line = 2 } }),
            Element(Array.Empty<object>()),
            null);

        // Invalid depths and nulls never surface; unknown lines keep their data
        // with an empty span instead of being dropped.
        await Assert.That(semantics.Headings.Count).IsEqualTo(1);
        await Assert.That(semantics.Headings[0].Text).IsEqualTo("gone");
        await Assert.That(semantics.Headings[0].Span.IsEmpty).IsTrue();
        await Assert.That(semantics.Links.Single().Url).IsEqualTo("https://example.org/a");
        await Assert.That(semantics.PlainText).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task FromWorker_SpanUsesOriginalFileOffset()
    {
        // Front matter "---\ntitle: T\n---\n" is 18 chars; body starts at offset 18.
        const string frontMatter = "---\ntitle: T\n---\n";
        var body = Body("intro\n\n## Section\n", bodyStartLine: 4, bodyStartOffset: frontMatter.Length);
        var semantics = MdxSemantics.FromWorker(
            "guide/intro.mdx",
            body,
            Element(new[] { new { depth = 2, text = "Section", line = 6, id = "section" } }),
            Element(Array.Empty<object>()),
            Element(Array.Empty<object>()),
            "intro\nSection");

        await Assert.That(semantics.Headings.Single().Span.Start).IsEqualTo(frontMatter.Length + "intro\n\n".Length);
    }
}
