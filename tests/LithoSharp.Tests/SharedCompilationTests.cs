using Syntamark.Compilation;
using System.Text.Json;
using LithoSharp;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;

namespace LithoSharp.Tests;

/// <summary>
/// C03: one parse feeds HTML, search text, TOC, links, and assets.
/// </summary>
public sealed class SharedCompilationTests
{
    private static SiteSettings TestSite() => new()
    {
        Title = "Shared Site",
        Description = "One-parse tests.",
        BaseUrl = "https://example.test/",
        Language = "en",
        TimeZone = "UTC",
    };

    [Test]
    public async Task SingleAnalyze_ServesAllConsumersWithOneParse()
    {
        var compiler = new LithoMarkdownCompiler();
        const string body = "# Title\n\nBody with [link](https://example.org/a) and ![img](pic.png).\n";

        var analyzed = compiler.Analyze(body);

        await Assert.That(compiler.ParseCount).IsEqualTo(1);
        await Assert.That(analyzed.Html).Contains("<h1");
        await Assert.That(analyzed.Semantics!.Headings.Count).IsEqualTo(1);
        await Assert.That(analyzed.Semantics.PlainText).Contains("Body with link and");
        await Assert.That(analyzed.Semantics.Links.Count).IsEqualTo(2);
        await Assert.That(analyzed.Semantics.Assets.Count).IsEqualTo(1);
        await Assert.That(compiler.ParseCount).IsEqualTo(1);

        // The pre-C03 split path parses once per consumer.
        _ = compiler.Compile(body);
        _ = compiler.RenderPlainText(body);
        await Assert.That(compiler.ParseCount).IsEqualTo(3);
    }
}
