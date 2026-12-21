using Syntamark;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;

namespace LithoSharp.Tests;

/// <summary>V110-09 advisory: opt-in definition-list, generic-attribute, and grid-table
/// diagnostics share canonical source candidates (fence/inline-code/escape exclusion).</summary>
public sealed class LithoCompatibilityAdvisoryTests
{
    private static DocumentInfo Inspect(string body, bool advisory) =>
        DocumentInspection.Inspect("a.md", $"---\ntitle: Test\n---\n{body}", new DocumentInspectionOptions
        {
            EnableCompatibilityAdvisory = advisory,
        });

    [Test]
    [Arguments("Term\n\n: definition body\n", "LIT003")]
    [Arguments("Term\n: definition body\n", "LIT003")]
    [Arguments("## A {#x}\n", "LIT004")]
    [Arguments("See {#id .class} here.\n", "LIT004")]
    [Arguments("+---+---+\n| a | b |\n+---+---+\n", "LIT005")]
    public async Task AdvisoryOn_ReportsEachCategory(string body, string id)
    {
        var info = Inspect(body, advisory: true);

        await Assert.That(info.Diagnostics.Count(item => item.Id == id)).IsEqualTo(1);
    }

    [Test]
    [Arguments("- a\n- b\n", "LIT003")]
    [Arguments("Term\n\nNot a definition\n", "LIT003")]
    [Arguments(":::note\nbody\n:::\n", "LIT003")]
    [Arguments("[link](https://example.org/a)\n", "LIT004")]
    [Arguments("{#}\n", "LIT004")]
    [Arguments("{#unclosed here\n", "LIT004")]
    [Arguments("| A | B |\n| --- | --- |\n| 1 | 2 |\n", "LIT005")]
    [Arguments("a+b+c\n", "LIT005")]
    [Arguments("+---+\n", "LIT005")]
    public async Task AdvisoryOn_NegativeStaysSilent(string body, string id)
    {
        var info = Inspect(body, advisory: true);

        await Assert.That(info.Diagnostics.Any(item => item.Id == id)).IsFalse();
    }

    [Test]
    [Arguments("```text\nTerm\n\n: hidden\n```\n", "LIT003")]
    [Arguments("```text\n{#x}\n```\n", "LIT004")]
    [Arguments("```text\n+---+\n| a |\n+---+\n```\n", "LIT005")]
    [Arguments("`Term : hidden` and `{#x}` and `+---+`\n", "LIT003")]
    [Arguments("``Term : hidden``\n", "LIT003")]
    [Arguments("``{#x}``\n", "LIT004")]
    public async Task AdvisoryOn_CodeStaysSilent(string body, string id)
    {
        var info = Inspect(body, advisory: true);

        await Assert.That(info.Diagnostics.Any(item => item.Id == id)).IsFalse();
    }

    [Test]
    public async Task AdvisoryOn_EscapedMarkersStaySilent()
    {
        var attribute = Inspect("\\{#x}\n", advisory: true);
        await Assert.That(attribute.Diagnostics.Any(item => item.Id == "LIT004")).IsFalse();

        var grid = Inspect("\\+---+\n| a |\n\\+---+\n", advisory: true);
        await Assert.That(grid.Diagnostics.Any(item => item.Id == "LIT005")).IsFalse();
    }

    [Test]
    [Arguments("Term\n\n: \n", "LIT003")]
    [Arguments("Term\n\n:: directive\n", "LIT003")]
    [Arguments("{#}\n", "LIT004")]
    [Arguments("+---+\nplain text\n", "LIT005")]
    public async Task PartialInput_StaysSilent(string body, string id)
    {
        var info = Inspect(body, advisory: true);

        await Assert.That(info.Diagnostics.Any(item => item.Id == id)).IsFalse();
    }

    [Test]
    public async Task AdvisoryOn_NewlinesAndUnicode()
    {
        var crlf = DocumentInspection.Inspect("a.md", "---\r\ntitle: Test\r\n---\r\nTerm\r\n\r\n: def\r\n",
            new DocumentInspectionOptions { EnableCompatibilityAdvisory = true });
        await Assert.That(crlf.Diagnostics.Any(item => item.Id == "LIT003")).IsTrue();

        var japanese = Inspect("用語\n\n: 定義文\n", advisory: true);
        await Assert.That(japanese.Diagnostics.Count(item => item.Id == "LIT003")).IsEqualTo(1);

        var emoji = Inspect("## \U0001F600 smile {#emoji}\n", advisory: true);
        await Assert.That(emoji.Diagnostics.Count(item => item.Id == "LIT004")).IsEqualTo(1);

        var surrogate = Inspect("## \ud800 head {#x}\n", advisory: true);
        await Assert.That(surrogate.Diagnostics.Any(item => item.Id == "LIT004")).IsFalse();
        await Assert.That(surrogate.Diagnostics.Any(item =>
            item.Id == MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId && item.Severity == SiteDiagnosticSeverity.Error)).IsTrue();
    }

    [Test]
    public async Task AdvisoryOn_ReportsOriginalFilePosition()
    {
        var info = Inspect("Intro.\n\nTerm\n\n: definition\n", advisory: true);
        var diagnostic = info.Diagnostics.Single(item => item.Id == "LIT003");

        // Front matter occupies lines 1-3; body starts at line 4.
        await Assert.That(diagnostic.Location?.Line).IsEqualTo(8);
        await Assert.That(diagnostic.Location?.Column).IsEqualTo(1);
    }

    [Test]
    public async Task Inspection_UsesBodyFactsAndOriginalUtf16Positions()
    {
        const string raw = "\uFEFF---\r\ntitle: \"[^yaml] $z$\"\r\n---\r\n\U0001F600 [^a] and [^b]\r\n\r\n> Inline $x$ here.\r\n";
        var diagnostics = DocumentInspection.Inspect("a.md", raw).Diagnostics;
        var missing = diagnostics.Where(item => item.Id == "LMD031").ToArray();
        await Assert.That(missing.Select(item => item.Location!.Column)).IsEquivalentTo(new int?[] { 6, 15 });
        var footnote = missing[0];
        var browser = diagnostics.Single(item => item.Id == "LIT002");

        await Assert.That(footnote.Severity).IsEqualTo(SiteDiagnosticSeverity.Warning);
        await Assert.That(footnote.Location?.Line).IsEqualTo(4);
        await Assert.That(footnote.Location?.Column).IsEqualTo(6);
        await Assert.That(browser.Severity).IsEqualTo(SiteDiagnosticSeverity.Info);
        await Assert.That(browser.Location?.Line).IsEqualTo(6);
        await Assert.That(browser.Location?.Column).IsEqualTo(10);
    }

    [Test]
    public async Task Inspection_DoesNotRediscoverMarkersInYamlOrCode()
    {
        const string raw = "---\ntitle: \"[^yaml] $x$\"\n---\n`[^code] $y$`\n\n```mermaid-example\n[^fence] $z$\n```\n";

        await Assert.That(DocumentInspection.Inspect("a.md", raw).Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Inspection_DiagramMetadataKeepsBrowserAssetWarning()
    {
        const string raw = "---\ntitle: Test\n---\n```mermaid title=\"Graph\"\ngraph TD;\n```\n";
        var diagnostic = DocumentInspection.Inspect("a.md", raw).Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("LIT002");
        await Assert.That(diagnostic.Location?.Line).IsEqualTo(4);
    }

    [Test]
    public async Task Inspection_UnavailableFactsReportAnError()
    {
        foreach (var raw in new[] { "\ud800", new string('x', 8 * 1024 * 1024 + 1) })
        {
            var info = Inspect(raw, advisory: false);
            var diagnostic = info.Diagnostics.Single();

            await Assert.That(diagnostic.Id).IsEqualTo(MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId);
            await Assert.That(diagnostic.Severity).IsEqualTo(SiteDiagnosticSeverity.Error);
            await Assert.That(diagnostic.Location!.FilePath).IsEqualTo("a.md");
            await Assert.That((diagnostic.Location.Line, diagnostic.Location.Column,
                    diagnostic.Location.EndLine, diagnostic.Location.EndColumn))
                .IsEqualTo(raw.Length == 1
                    ? ((int?)4, (int?)1, (int?)4, (int?)2)
                    : ((int?)null, (int?)null, (int?)null, (int?)null));
            await Assert.That(info.FrontMatter["title"]).IsEqualTo("Test");
            await Assert.That(info.Headings).IsEmpty();
            await Assert.That(info.Links).IsEmpty();
        }
    }

    [Test]
    public async Task AdvisoryOn_EmitsAtMostOnePerCategory()
    {
        var info = Inspect("Term one\n\n: first\n\nTerm two\n\n: second\n", advisory: true);

        await Assert.That(info.Diagnostics.Count(item => item.Id == "LIT003")).IsEqualTo(1);
    }

    [Test]
    public async Task AdvisoryOff_KeepsDefaultBehaviorAndBytes()
    {
        const string body = "Term\n\n: definition\n\n## A {#x}\n\n+---+---+\n| a | b |\n+---+---+\n";
        var compiler = new LithoMarkdownCompiler();
        var htmlOff = compiler.Compile(body).Html;
        var analyzedOff = compiler.Analyze(body);
        var infoOff = Inspect(body, advisory: false);
        var infoOn = Inspect(body, advisory: true);

        await Assert.That(analyzedOff.Semantics!.Diagnostics.Any(item => item.Id is "LIT003" or "LIT004" or "LIT005")).IsFalse();
        await Assert.That(infoOff.Diagnostics.Any(item => item.Id is "LIT003" or "LIT004" or "LIT005")).IsFalse();
        await Assert.That(infoOn.Diagnostics.Count(item => item.Id == "LIT003")).IsEqualTo(1);
        await Assert.That(infoOn.Diagnostics.Count(item => item.Id == "LIT004")).IsEqualTo(1);
        await Assert.That(infoOn.Diagnostics.Count(item => item.Id == "LIT005")).IsEqualTo(1);
        // Advisory never changes rendering.
        await Assert.That(compiler.Compile(body).Html).IsEqualTo(htmlOff);
        await Assert.That(infoOn.Diagnostics.Any(item => item.Id == "LIT001")).IsFalse();
    }

    [Test]
    public async Task AdvisoryOn_ReportsMissingFootnoteAndUnsupportedDefinitionList()
    {
        var info = Inspect("See [^a] here.\n\nTerm\n\n: def\n", advisory: true);

        await Assert.That(info.Diagnostics.Count(item => item.Id == "LMD031")).IsEqualTo(1);
        await Assert.That(info.Diagnostics.Count(item => item.Id == "LIT003")).IsEqualTo(1);
    }

    [Test]
    public async Task AdvisoryAnalysis_PathologicalInputCompletes()
    {
        var body = string.Concat(Enumerable.Repeat("Paragraph with stable text.\n\n", 20000));
        var analysis = MarkdownAnalysisAdapter.InspectDocument(body, "a.md", default);
        var diagnostics = LithoLimits.MapDiagnostics(analysis, "a.md", includeCompatibilityAdvisories: true);

        await Assert.That(MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, "a.md")).IsNull();
        await Assert.That(diagnostics.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AdvisoryAnalysis_CancelledTokenThrows()
    {
        const string body = "Term\n\n: def\n";
        var analysis = MarkdownAnalysisAdapter.InspectDocument(body, "a.md", default);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.That(() => MarkdownAnalysisAdapter.InspectDocument(body, "a.md", cancelled.Token))
            .Throws<OperationCanceledException>();
        await Assert.That(() => LithoLimits.MapDiagnostics(analysis, "a.md",
                includeCompatibilityAdvisories: true, cancellationToken: cancelled.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    [Arguments("on", true, true)]
    [Arguments("off", false, true)]
    [Arguments("ON", false, false)]
    [Arguments("bogus", false, false)]
    [Arguments(null, false, false)]
    public async Task AdvisoryOption_Contract(string? value, bool enabled, bool known)
    {
        var parsed = CompatibilityAdvisoryOption.TryParse(value, out var actual);

        await Assert.That(parsed).IsEqualTo(known);
        await Assert.That(actual).IsEqualTo(enabled);
        await Assert.That(CompatibilityAdvisoryOption.On).IsEqualTo("on");
        await Assert.That(CompatibilityAdvisoryOption.Off).IsEqualTo("off");
    }
}
