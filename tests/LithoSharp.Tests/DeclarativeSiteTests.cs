using System.Text.Json;
using LithoSharp.OpenKnowledge;

namespace LithoSharp.Tests;

public sealed class DeclarativeSiteTests
{
    [Test]
    public async Task NewTranslationInvalidatesThePreviewHeaderWhileBodyChangesDoNot()
    {
        using var work = new TemporaryWorkspace();
        var config = Path.Combine(work.Root, "lithosharp.json");
        File.WriteAllText(config, """{"locales":[{"code":"en","label":"English"},{"code":"ja","label":"日本語","prefix":"ja"}]}""");
        var content = Directory.CreateDirectory(Path.Combine(work.Root, "content"));
        var file = Path.Combine(content.FullName, "guide.md");
        File.WriteAllText(file, "# Guide");
        var build = new SiteBuild(preview: true);
        var initial = await build.RunAsync(new(config), default);
        File.AppendAllText(file, "\n\nMain text");
        var edited = await build.RunAsync(new(config), default);
        await Assert.That(edited.AssetRevision).IsEqualTo(initial.AssetRevision);
        File.WriteAllText(Path.Combine(content.CreateSubdirectory("ja").FullName, "guide.md"), "# ガイド");
        var translated = await build.RunAsync(new(config), default);
        await Assert.That(translated.AssetRevision).IsNotEqualTo(initial.AssetRevision);
        await Assert.That(System.Text.Encoding.UTF8.GetString(translated.Preview!["guide.html"])).Contains("hreflang=\"ja\"");
    }

    [Test]
    [Arguments("html")]
    [Arguments("clean")]
    public async Task PublishesRestAndTranslatedGuidesWithPortableConceptPaths(string style)
    {
        using var work = new TemporaryWorkspace();
        var config = Path.Combine(work.Root, "lithosharp.json");
        var api = Path.Combine(work.Root, "api.json");
        var content = Directory.CreateDirectory(Path.Combine(work.Root, "content"));
        File.WriteAllText(config, $$"""
            {
              "site":{"title":"Store","baseUrl":"https://example.org/docs/"},
              "urlStyle":"{{style}}", "okf":true, "api":{"openapi":["api.json"]},
              "sidebar":[{"title":"First","pages":["log.md","guide.md"]},{"title":"More","prefix":"ja","collapsed":true}],
              "locales":[{"code":"en","label":"English","prefix":""},{"code":"ja","label":"日本語","prefix":"ja/"}]
            }
            """);
        File.WriteAllText(api, """
            {"openapi":"3.1.0","paths":{"/items":{"get":{"summary":"List items","description":"Get <items>",
            "parameters":[{"name":"limit","in":"query","schema":{"type":"integer"}}],
            "responses":{"200":{"description":"OK","content":{"application/json":{"schema":{"$ref":"#/components/schemas/Item"}}}}}}}},
            "components":{"schemas":{"Item":{"type":"object","properties":{"name":{"type":"string"}}}}}}
            """);
        File.WriteAllText(Path.Combine(content.FullName, "guide.md"),
            "---\nsharpdeps:\n  symbols: [\"O:GET /items\"]\n---\n# Getting started\n\nSee " + (char)96 + "S:Item" + (char)96 + ".");
        File.WriteAllText(Path.Combine(content.CreateSubdirectory("ja").FullName, "guide.md"), "# 使い方");
        File.WriteAllText(Path.Combine(content.CreateSubdirectory("folder").FullName, "index.md"), "# Landing");
        File.WriteAllText(Path.Combine(content.FullName, "log.md"), "# Changelog");
        var request = new BuildRequest(config);
        var result = await new SiteBuild().RunAsync(request, default);
        var suffix = style == "clean" ? "/index.html" : ".html";
        var html = File.ReadAllText(Path.Combine(result.Directory, "guide" + suffix));
        await Assert.That(html).Contains("hreflang=\"ja\" href=\"https://example.org/docs/ja/guide" + (style == "clean" ? "/" : ".html") + "\"");
        await Assert.That(html).Contains(">日本語</a>");
        await Assert.That(html).Contains("<details><summary>More</summary>");
        await Assert.That(html.IndexOf(">Changelog</a>", StringComparison.Ordinal)).IsLessThan(html.IndexOf(">Getting started</a>", StringComparison.Ordinal));
        await Assert.That(html).Contains("O:GET /items");
        await Assert.That(html).Contains("><code>S:Item</code></a>");
        var log = File.ReadAllText(Path.Combine(result.Directory, "log" + suffix));
        await Assert.That(log).DoesNotContain("hreflang=");
        var knowledge = Path.Combine(result.Directory, "knowledge");
        var bundle = await OkfBundle.ReadAsync(knowledge, new() { StrictLint = true });
        await Assert.That(bundle.Diagnostics.Select(d => d.Message)).IsEmpty();
        var index = File.ReadAllText(Path.Combine(knowledge, "index.md"));
        foreach (var concept in new[] { "guide.md", "folder/overview.md", "log-article.md" })
            await Assert.That(index).Contains("](" + concept + ")");
        using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(result.Directory, "llms-index.json")));
        var definitions = metadata.RootElement.EnumerateArray().Where(row => row.TryGetProperty("apiSymbols", out _)).ToArray();
        await Assert.That(definitions.Length).IsEqualTo(2);
        var operation = definitions.Single(row => row.GetProperty("apiSymbols").TryGetProperty("O:GET /items", out _));
        using var search = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(result.Directory, "search-index.json")));
        var terms = search.RootElement.GetProperty("terms");
        foreach (var term in new[] { "o", "get", "items" })
            await Assert.That(terms.TryGetProperty(term, out _)).IsTrue();
        var mirror = Path.Combine(result.Directory, operation.GetProperty("mirror").GetString()!);
        await Assert.That(File.ReadAllText(mirror)).Contains("limit");
        var schema = definitions.Single(row => row.GetProperty("apiSymbols").TryGetProperty("S:Item", out _));
        var target = schema.GetProperty("publicUrl").GetString()!;
        await Assert.That(File.ReadAllText(mirror)).Contains("](" + target + ")");
        var published = Path.ChangeExtension(mirror, ".html");
        await Assert.That(File.ReadAllText(published)).Contains("href=\"" + new Uri(target).AbsolutePath + "\"><code>#/components/schemas/Item");
        await Assert.That(File.ReadAllText(published)).Contains("Conceptual Guides");
        File.WriteAllText(api, File.ReadAllText(api).Replace("List items", "List inventory", StringComparison.Ordinal));
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsFalse();
        await Assert.That(File.ReadAllText(published)).Contains("List inventory");
    }
}
