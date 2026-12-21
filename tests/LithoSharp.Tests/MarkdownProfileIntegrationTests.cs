using System.Text.RegularExpressions;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Inspection;
using Syntamark;

namespace LithoSharp.Tests;

public sealed class MarkdownProfileIntegrationTests
{
    [Test]
    public async Task DocumentAnalysisFootnoteLinksRetainFullOriginalOffsets()
    {
        const string raw = "\uFEFF---\r\ntitle: 😀\r\n---\r\n# Guide\r\n\r\nUse[^n].\r\n\r\n[^n]: Note.\r\n";
        var analysis = MarkdownParser.Analyze(raw, MarkdownAnalysisParts.Headings | MarkdownAnalysisParts.Links | MarkdownAnalysisParts.Syntax,
            "inspection", "guide.md", null,
            new MarkdownParseOptions(profileId: MarkdownOptions.DocumentationProfile), CancellationToken.None);
        var links = MarkdownAnalysisAdapter.InspectionLinks(analysis, CancellationToken.None);
        var reference = links.Single(static link => link.RawText == "[^n]");
        await Assert.That(reference.Url).IsEqualTo("#fn-1");
        await Assert.That(reference.Span.Start).IsEqualTo(raw.IndexOf("[^n]", StringComparison.Ordinal));
        await Assert.That(reference.Span.Length).IsEqualTo(4);
    }

    [Test]
    public async Task HeaderlessBomOffsetsAndHiddenFootnoteContentMatchPublishedHeadings()
    {
        var inspection = DocumentInspection.Inspect("guide.md", "\uFEFF# Main[^missing]\r\n\r\n[Go](#hidden)\r\n\r\n[^unused]: # Hidden\n\n    [private](secret.md)");
        await Assert.That(inspection.Headings.Count).IsEqualTo(1);
        await Assert.That(inspection.Headings[0].Location!.Column).IsEqualTo(2);
        await Assert.That(inspection.Links.Select(l => l.Url)).IsEquivalentTo(["#hidden"]);
        await Assert.That(inspection.Diagnostics.Single(d => d.Id == "LMD031").Location!.Column).IsEqualTo(10);
        var rendered = new LithoMarkdownCompiler().Analyze("## !!!\n\n## section\n");
        await Assert.That(rendered.Html).Contains("""id="section-1">!!!""");
        await Assert.That(rendered.Html).Contains("""id="section">section""");
    }

    [Test]
    public async Task FullDocumentDiagnosticsUseTheRawOffsetOnce()
    {
        const string raw = "\uFEFF---\r\ntitle: 😀\r\n---\r\n# Guide\r\n\r\n😀 $x$.\r\n";
        var analysis = MarkdownAnalysisAdapter.InspectDocument(raw, "guide.md", default);
        var diagnostic = LithoLimits.MapDiagnostics(analysis, "guide.md").Single();
        await Assert.That(diagnostic.Id).IsEqualTo("LIT002");
        await Assert.That((diagnostic.Location!.Line, diagnostic.Location.Column)).IsEqualTo(((int?)6, (int?)4));
    }

    [Test]
    public async Task OmittedFootnoteDefinitionsPreserveSourceAssignedHeadingIds()
    {
        const string body = "[^unused]: # Repeat\n\n# Repeat\n\nUse[^n].\n\n"
            + "[^n]: # Repeat\n\n[^n]: # Hidden\n\n# Hidden\n";
        var result = Compiler(MarkdownOptions.DocumentationProfile).Analyze(body);
        await Assert.That(result.Semantics!.Headings.Select(static heading => (heading.Text, heading.Id)))
            .IsEquivalentTo(new[] { ("Repeat", (string?)"repeat-1"), ("Repeat", "repeat-2"), ("Hidden", "hidden-1") });
        var renderedIds = Regex.Matches(result.Html, "<h[1-6] id=\"([^\"]+)\"")
            .Select(static match => match.Groups[1].Value).ToArray();
        await Assert.That(renderedIds).IsEquivalentTo(new[] { "repeat-1", "repeat-2", "hidden-1" });
        await Assert.That(result.Html).DoesNotContain("id=\"hidden-2\"");
    }

    [Test]
    public async Task FootnotesInLinkLabelsRenderAfterTheLinkWithoutNestedAnchors()
    {
        const string body = "[Link *label[^n]*](guide.html).\n\n[^n]: Note.\n";
        var result = Compiler(MarkdownOptions.DocumentationProfile).Analyze(body);
        await Assert.That(result.Html).Contains("<a href=\"guide.html\">Link <em>label</em></a><sup class=\"footnote-ref\"");
        await Assert.That(result.Html).Contains("href=\"#fn-1\" role=\"doc-noteref\">1</a>");
        await Assert.That(result.Semantics!.Links.Select(static link => link.Url))
            .IsEquivalentTo(new[] { "guide.html", "#fn-1" });
    }

    [Test]
    public async Task DocumentationFootnotesPreserveRepeatedUsesAndAvoidHeadingIdCollisions()
    {
        const string body = "# fn-1\n\nSee[^n] twice[^n] and missing[^missing].\n\n"
            + "[^n]: Note *body* with [guide](guide.html).\n\n[^n]: Duplicate text.\n";
        var compiler = Compiler(MarkdownOptions.DocumentationProfile);
        var result = compiler.Analyze(body, new DocumentSource("guide.md", 17) { BodyStartLine = 4 });
        await Assert.That(result.Html).Contains("id=\"fn-1\"");
        await Assert.That(result.Html).Contains("href=\"#fn-1-2\" role=\"doc-noteref\">1</a>");
        await Assert.That(result.Html).Contains("href=\"#fnref-1-2\" role=\"doc-backlink\"");
        await Assert.That(result.Html).Contains("missing[^missing]");
        await Assert.That(result.Html).Contains("Note <em>body</em> with <a href=\"guide.html\">guide</a>");
        await Assert.That(result.Html).DoesNotContain("Duplicate text.");
        await Assert.That(result.Semantics!.Diagnostics.Select(static item => item.Id))
            .IsEquivalentTo(new[] { "LMD030", "LMD031" });
        var unresolved = result.Semantics.Diagnostics.Single(static item => item.Id == "LMD031");
        await Assert.That(unresolved.Location!.Line).IsEqualTo(6);
        var references = result.Semantics.Links.Where(static item => item.RawText == "[^n]").ToArray();
        await Assert.That(references.Length).IsEqualTo(2);
        await Assert.That(references.All(static item => item.Url == "#fn-1-2")).IsTrue();
        await Assert.That(references[0].Span.Start).IsEqualTo(17 + body.IndexOf("[^n]", StringComparison.Ordinal));
        var ids = Regex.Matches(result.Html, " id=\"([^\"]+)\"").Select(static match => match.Groups[1].Value).ToArray();
        await Assert.That(ids.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(ids.Length);
        foreach (Match link in Regex.Matches(result.Html, " href=\"#([^\"]+)\""))
            await Assert.That(ids.Contains(link.Groups[1].Value, StringComparer.Ordinal)).IsTrue();
        await Assert.That(compiler.ParseCount).IsEqualTo(1);
    }

    [Test]
    public async Task DocumentationIsDefaultAndCommonMarkEscapesHtmlWithoutExtensions()
    {
        const string body = "---\n\n# Guide $x$\n\n~~strike~~ and [^n].\n\n[^n]: Note\n\n<div>\n# Inside HTML\n</div>\n";
        var documentation = new LithoMarkdownCompiler().Analyze(body);
        var explicitDocumentation = Compiler(MarkdownOptions.DocumentationProfile).Analyze(body);
        var commonMark = Compiler(MarkdownOptions.CommonMarkProfile).Analyze(body);
        await Assert.That(explicitDocumentation.Html).IsEqualTo(documentation.Html);
        await Assert.That(documentation.Html).Contains("<del>strike</del>");
        await Assert.That(documentation.Html).Contains("role=\"doc-noteref\"");
        await Assert.That(commonMark.Html).Contains("~~strike~~");
        await Assert.That(commonMark.Html).Contains("&lt;div&gt;");
        await Assert.That(commonMark.Html).DoesNotContain("<div>");
        await Assert.That(commonMark.Html).DoesNotContain("id=\"inside-html\"");
        await Assert.That(commonMark.Html).Contains("<hr />");
        var native = MarkdownParser.Analyze(body, MarkdownAnalysisParts.Headings, "test", "body", null,
            new MarkdownParseOptions(MarkdownInputKind.Body, profileId: MarkdownOptions.CommonMarkProfile), CancellationToken.None);
        await Assert.That(commonMark.Semantics!.Headings.Select(static heading => (heading.Text, heading.Id)))
            .IsEquivalentTo(native.Headings!.Select(static heading => (heading.Text.Text!, (string?)heading.Slug)));
        await Assert.That(Compiler(MarkdownOptions.DocumentationProfile).Fingerprint == Compiler(MarkdownOptions.CommonMarkProfile).Fingerprint).IsFalse();
        await Assert.That(() => Compiler("unknown/1")).Throws<ArgumentException>();
    }

    [Test]
    public async Task EditorProfileChangesInvalidateSameRevisionAndKeepOriginalLocations()
    {
        const string body = "---\r\n\r\n# Guide\r\n\r\nText[^n].\r\n\r\n[^n]: Note\r\n";
        const string header = "\uFEFF---\r\ntitle: Test\r\n---\r\n";
        var raw = header + body;
        await using var workspace = new DocumentWorkspace();
        var docs = await workspace.InspectVersionedAsync("guide.md", raw, 1, 1);
        var commonMark = await workspace.InspectVersionedAsync("guide.md", raw, 1, 1,
            new DocumentInspectionOptions { Markdown = new MarkdownOptions { ProfileId = MarkdownOptions.CommonMarkProfile } });
        await Assert.That(commonMark.Links.Any(static item => item.Url == "#fn-1")).IsFalse();
        await Assert.That(docs.Diagnostics.Any(static item => item.Id == "LMD031")).IsFalse();
        await Assert.That(docs.Links.Single(static item => item.RawText == "[^n]").Url).IsEqualTo("#fn-1");
        await Assert.That(commonMark.FrontMatter["title"]).IsEqualTo("Test");
        await Assert.That(commonMark.Headings.Single().Text).IsEqualTo("Guide");
        await Assert.That(commonMark.Headings.Single().Location!.Line).IsEqualTo(6);
        await Assert.That(commonMark.Diagnostics.Any(static item => item.Id is "LSM001" or "LSM002")).IsFalse();
        await Assert.That(ReferenceEquals(commonMark, docs)).IsFalse();
    }

    private static LithoMarkdownCompiler Compiler(string profile) => new(
        MarkdownCompilerOptions.Default with { Markdown = new MarkdownOptions { ProfileId = profile } });
}
