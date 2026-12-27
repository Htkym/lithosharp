using System.Text.Json;
using LithoSharp.OpenKnowledge;

namespace LithoSharp.Tests;

public sealed class KnowledgeExportTests
{
    [Test]
    public async Task MirrorsAndPublishedHtmlCannotShadowExportedConcepts()
    {
        using var work = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Okf = true,
            Pages =
            [
                new("a.md", "# Original"),
                new("knowledge/a.md", "# Mounted\n\n[Original](../a.md)"),
                new("mirrors/knowledge/a.md", "# Other")
            ]
        };
        var paths = await site.BuildAsync(work.Root);
        await Assert.That(paths).Contains("mirrors/knowledge/a.md");
        await Assert.That(paths).Contains("mirrors/mirrors/knowledge/a.md");
        var bundle = await OkfBundle.ReadAsync(Path.Combine(work.Root, "dist", "knowledge"), new() { StrictLint = true });
        await Assert.That(bundle.IsSuccess).IsTrue();
        await Assert.That(bundle.Links.Single(l => l.IsConceptEdge).TargetPath).IsEqualTo("a-2.md");
    }

    [Test]
    [Arguments("html")]
    [Arguments("clean")]
    public async Task PortableConceptsPreserveLinksCodeAndMetadataAcrossRoutes(string style)
    {
        using var work = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Site = new() { BaseUrl = "https://example.org/docs/" },
            UrlStyle = style,
            Okf = true,
            Pages =
            [
                new("knowledge/index.md", "# Start\n\n[Save](../notes/Order%20Store.md?q=1#saving)\n\n`OrderStore.SaveAsync`[^cite]\n\n[^cite]: Source"),
                new GuideSource("notes/Order Store.md", """
                    ---
                    description: 'Read "orders" & write'
                    sharpdeps:
                      symbols: [Shop.OrderStore, OrderStore.SaveAsync]
                    ---
                    # Orders

                    ## Saving

                    [Alternate](#custom)

                    ### Other methods {#custom}

                    [Home](../knowledge/index.md) [External](https://other.test/docs/knowledge/index.html)

                    `[literal](https://example.org/docs/knowledge/index.html)`
                    """)
                {
                    Route = "save/",
                    Appendix = new HtmlNode("code", "Save<T>()")
                }
            ]
        };
        await site.BuildAsync(work.Root);
        var output = Path.Combine(work.Root, "dist");
        var bundle = await OkfBundle.ReadAsync(Path.Combine(output, "knowledge"), new() { StrictLint = true });
        await Assert.That(bundle.Diagnostics.Select(d => d.Message)).IsEmpty();
        await Assert.That(bundle.IsSuccess && bundle.IsComplete).IsTrue();
        var edge = bundle.Links.Single(l => l.SourcePath == "knowledge/overview.md" && l.IsConceptEdge);
        await Assert.That(edge.OriginalTarget).IsEqualTo("../notes/Order%20Store.md?q=1#saving");
        var note = bundle.Documents.Single(d => d.Path == edge.TargetPath);
        await Assert.That(note.Metadata!.Description).IsEqualTo("Read \"orders\" & write");
        await Assert.That(note.RawText).Contains("sharpdeps:\n  symbols:\n    - \"Shop.OrderStore\"\n    - \"OrderStore.SaveAsync\"");
        await Assert.That(note.RawText).Contains("[Alternate](#other-methods)");
        await Assert.That(note.RawText).Contains("[Home](../knowledge/overview.md)");
        await Assert.That(note.RawText).Contains("[External](https://other.test/docs/knowledge/index.html)");
        await Assert.That(note.RawText).Contains("`[literal](https://example.org/docs/knowledge/index.html)`");
        await Assert.That(note.RawText).Contains("`Save<T>()`");
        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "llms-index.json")));
        var start = index.RootElement.EnumerateArray().Single(e => e.GetProperty("sourcePath").GetString() == "knowledge/index.md");
        var mirror = start.GetProperty("mirror").GetString()!;
        await Assert.That(mirror.StartsWith("knowledge/", StringComparison.Ordinal)).IsFalse();
        var text = File.ReadAllText(Path.Combine(output, mirror));
        await Assert.That(text).Contains("[Save](https://example.org/docs/save/?q=1#saving)");
        await Assert.That(text).Contains("`OrderStore.SaveAsync`");
    }
}
