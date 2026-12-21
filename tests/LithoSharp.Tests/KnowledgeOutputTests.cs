using System.Text;
using System.Text.Json;
using LithoSharp.Diagnostics;
using LithoSharp.OpenKnowledge;
using static LithoSharp.HtmlNode;

namespace LithoSharp.Tests;

public sealed class KnowledgeOutputTests
{
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task PublishedMirrorsAndPortableBundlesPreserveTheHomePageIndependently(bool agent, bool okf)
    {
        using var work = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Site = new() { Title = "Guide [test]", BaseUrl = "https://example.test/book/" },
            AgentReady = agent,
            Okf = okf,
            Pages =
            [
                new("index.md", "# Welcome\n\nRead [CSV](guide/import.md#csv)."),
                new("guide/import.md", "---\nsharpdeps:\n  symbols: [Demo.Import]\n---\n# 登録\n\n## CSV登録 {#csv}\n\n例 😊"),
                new("draft.md", "---\ndraft: true\n---\n# Hidden\n\nPrivate draft marker")
            ]
        };
        var paths = await site.BuildAsync(work.Root);
        string PathFor(string name) => Path.Combine(work.Root, "dist", name);
        string Read(string name) => File.ReadAllText(PathFor(name));
        await Assert.That(paths.Contains("knowledge/index.md")).IsEqualTo(okf);
        await Assert.That(paths.Contains("llms.txt")).IsEqualTo(agent);
        await Assert.That(paths.Contains("index.md")).IsEqualTo(agent);
        await Assert.That(paths.Contains("llms-full.txt")).IsEqualTo(agent);
        await Assert.That(paths.Contains("llms-index.json")).IsEqualTo(agent);
        await Assert.That(Read("index.html").Contains("rel=\"describedby\"", StringComparison.Ordinal)).IsEqualTo(agent);
        await Assert.That(Read("guide/import.html").Contains("type=\"text/markdown\"", StringComparison.Ordinal)).IsEqualTo(agent);
        await Assert.That(paths.Any(p => p.Contains("draft", StringComparison.Ordinal))).IsFalse();
        if (okf)
        {
            var bundle = await OkfBundle.ReadAsync(PathFor("knowledge"));
            await Assert.That(bundle.Diagnostics.Where(d => d.Severity == SiteDiagnosticSeverity.Error)).IsEmpty();
            await Assert.That(bundle.Documents.Single(d => d.Path == "index.md").RawText).Contains("Read [CSV]");
            await Assert.That(bundle.Documents.Single(d => d.IsConcept).RawText).Contains("CSV登録");
        }
        if (!agent)
            return;
        await Assert.That(Read("llms.txt")).Contains("https://example.test/book/guide/import.md");
        await Assert.That(Read("llms-full.txt")).Contains(Read("index.md"));
        await Assert.That(Read("llms-full.txt")).Contains(Read("guide/import.md"));
        await Assert.That(Read("llms-full.txt")).DoesNotContain("Private draft marker");
        using var metadata = JsonDocument.Parse(Read("llms-index.json"));
        var entry = metadata.RootElement.EnumerateArray().Single(e => e.GetProperty("url").GetString()!.EndsWith("guide/import.md", StringComparison.Ordinal));
        var bytes = Encoding.UTF8.GetBytes(Read("guide/import.md"));
        await Assert.That(entry.GetProperty("bytes").GetInt32()).IsEqualTo(bytes.Length);
        await Assert.That(entry.GetProperty("estimatedTokens").GetInt32()).IsEqualTo((bytes.Length + 2) / 3);
        await Assert.That(entry.GetProperty("headings")[0].GetProperty("id").GetString()).IsEqualTo("csv");
        await Assert.That(entry.GetProperty("symbols")[0].GetString()).IsEqualTo("Demo.Import");
    }

    [Test]
    public async Task MirrorsUsePublicRoutesAndTheSameComponentTreeAsHtml()
    {
        using var work = new TemporaryWorkspace();
        var calls = 0;
        var site = new DocsSite
        {
            Site = new() { BaseUrl = "https://example.test/product/" },
            Component = (name, props) =>
            {
                Interlocked.Increment(ref calls);
                return new HtmlNode("strong", $"{name} {props["version"]}");
            },
            Pages =
            [
                new("ja/start.md", """
                    # Start

                    [画面](../en/target.md?x=%26&repeat=%2520#概要)

                    :::component name="badge" version="6"
                    :::

                    Following **paragraph**
                    """),
                new GuideSource("en/target.md", "# Target\n\n## 概要") { Route = "renamed/" }
            ]
        };
        await site.BuildAsync(work.Root);
        var path = Path.Combine(work.Root, "dist", "ja", "start");
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(File.ReadAllText(path + ".html")).Contains("<strong>badge 6</strong>");
        var body = File.ReadAllText(path + ".md");
        await Assert.That(body).Contains("[画面](https://example.test/product/renamed/?x=%26&repeat=%2520#%E6%A6%82%E8%A6%81)");
        await Assert.That(body).Contains("**badge 6**");
        await Assert.That(body).Contains("Following **paragraph**");
        await Assert.That(body).DoesNotContain("target.md");
        await Assert.That(body).DoesNotContain(":::component");
    }

    [Test]
    [Arguments("missing.md")]
    [Arguments("draft.md")]
    [Arguments("index.md#unknown")]
    [Arguments("javascript:alert")]
    [Arguments("https://user:secret@example.test/private")]
    public async Task UnsafeOrUnpublishedDestinationsCannotReachTheMirrors(string destination)
    {
        using var work = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Pages =
            [
                new("index.md", "# Title\n\n[link](" + destination + ")"),
                new("draft.md", "---\ndraft: true\n---\n# Secret")
            ]
        };
        var error = await Assert.That(() => site.BuildAsync(work.Root)).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains("index.md(3,");
        await Assert.That(Directory.Exists(Path.Combine(work.Root, "dist"))).IsFalse();
    }

    [Test]
    public async Task StructuredComponentsAreReadableInBothOutputsAndCodeCannotCloseItsOwnFence()
    {
        using var work = new TemporaryWorkspace();
        var appendix = Element("section",
            Element("aside", new HtmlNode("strong", "Note"), new HtmlNode("p", "Keep [this].")),
            new HtmlNode("button", "Windows").With(("role", "tab")),
            Element("table", Element("tr", new HtmlNode("th", "Version")), Element("tr", new HtmlNode("td", "X|Y"))),
            Element("pre", new HtmlNode("code", "before\n\u0060\u0060\u0060\nend")),
            new HtmlNode("p", "Following text"));
        await new DocsSite
        {
            Pages = [new GuideSource("example.md", "# Example") { Appendix = appendix }],
            Okf = true
        }.BuildAsync(work.Root);
        foreach (var name in new[] { "example.md", "knowledge/example.md" })
        {
            var body = File.ReadAllText(Path.Combine(work.Root, "dist", name));
            await Assert.That(body).Contains("> **Note**");
            await Assert.That(body).Contains("**Windows**");
            await Assert.That(body).Contains("| Version |");
            await Assert.That(body).Contains("| X\\|Y |");
            await Assert.That(body).Contains("\u0060\u0060\u0060\u0060\nbefore\n\u0060\u0060\u0060\nend\n\u0060\u0060\u0060\u0060\n\nFollowing text");
        }
    }
}
