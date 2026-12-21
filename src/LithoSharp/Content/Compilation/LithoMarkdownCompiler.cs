using Syntamark;
namespace LithoSharp.Content.Compilation;

internal sealed partial class LithoMarkdownCompiler : IMarkdownCompiler
{
    private int _parseCount;
    private readonly MarkdownParseOptions bodyOptions;
    private readonly MarkdownAnalysisParts bodyParts;

    internal const string ImplementationVersion = "6";

    internal const string SpecVersion = "commonmark-0.31.2+gfm-0.29";

    public LithoMarkdownCompiler(MarkdownCompilerOptions? options = null)
    {
        Options = options ?? MarkdownCompilerOptions.Default;
        if (!string.Equals(Options.Frontend, "lithosharp", StringComparison.Ordinal))
        {
            Options = Options with { Frontend = "lithosharp" };
        }
        ArgumentNullException.ThrowIfNull(Options.Markdown);
        Options.Markdown.Validate();
        bodyOptions = MarkdownAnalysisAdapter.BodyOptionsFor(Options.Markdown);
        bodyParts = MarkdownAnalysisAdapter.BodyPartsFor(Options.Markdown, Options.RetainAgentReadyFacts);

        Fingerprint = $"lithosharp/{ImplementationVersion}/spec={SpecVersion}/parser={SyntamarkInfo.ParserVersion}/runtime={typeof(MarkdownParser).Module.ModuleVersionId:N}/profile={Options.Markdown.ProfileId}/options={bodyOptions.Hash}/syntax={Options.SyntaxProfile}/output={Options.OutputProfile}/components={Options.Markdown.Components?.Fingerprint ?? "none"}"
            + (Options.RetainAgentReadyFacts ? $"/agent-ready=1/parts={(int)bodyParts}" : string.Empty);
    }

    public string Frontend => "lithosharp";

    public MarkdownCompilerOptions Options { get; }

    public string Fingerprint { get; }

    public int ParseCount => Volatile.Read(ref _parseCount);

    public MarkdownCompilationResult Compile(string markdown) => CompileComponents(markdown, null);

    public MarkdownCompilationResult Compile(string markdown, ComponentRenderingContext context) =>
        CompileComponents(markdown, context, context.Cancellation);

    private MarkdownCompilationResult CompileComponents(string markdown, ComponentRenderingContext? context,
        CancellationToken cancellationToken = default)
    {
        var result = AnalyzeCore(markdown, null, cancellationToken, renderHtml: true, context: context);
        var errors = result.Semantics!.Diagnostics.Where(static item => item.Severity == Diagnostics.SiteDiagnosticSeverity.Error).ToArray();
        if (errors.Length != 0)
            throw new Quality.SiteQualityValidationException(new Quality.SiteQualityReport(errors));
        return new MarkdownCompilationResult(result.Html);
    }

    public MarkdownCompilationResult Analyze(string markdown, DocumentSource? source = null) =>
        AnalyzeCore(markdown, source, default, renderHtml: true);

    public MarkdownCompilationResult Analyze(string markdown, DocumentSource? source, CancellationToken cancellationToken) =>
        AnalyzeCore(markdown, source, cancellationToken, renderHtml: true);

    public MarkdownCompilationResult Analyze(string markdown, DocumentSource? source, CancellationToken cancellationToken,
        MarkdownBodyAnalysisSnapshot? retainedAnalysis) =>
        AnalyzeCore(markdown, source, cancellationToken, renderHtml: true, retainedAnalysis);

    public MarkdownCompilationResult Analyze(string markdown, DocumentSource? source, CancellationToken cancellationToken,
        MarkdownBodyAnalysisSnapshot? retainedAnalysis, ComponentRenderingContext? context) =>
        AnalyzeCore(markdown, source, cancellationToken, renderHtml: true, retainedAnalysis, context);

    internal MarkdownCompilationResult AnalyzeProjected(string markdown, DocumentSource? source, CancellationToken cancellationToken,
        Func<string, bool, MarkdownLinkProjection?> resolveLink) =>
        AnalyzeCore(markdown, source, cancellationToken, renderHtml: true, resolveLink: resolveLink);

    internal MarkdownCompilationResult AnalyzeForInspection(string markdown, DocumentSource? source, CancellationToken cancellationToken = default) =>
        AnalyzeCore(markdown, source, cancellationToken, renderHtml: false);

    private MarkdownCompilationResult AnalyzeCore(string markdown, DocumentSource? source, CancellationToken cancellationToken,
        bool renderHtml, MarkdownBodyAnalysisSnapshot? retainedAnalysis = null, ComponentRenderingContext? context = null,
        Func<string, bool, MarkdownLinkProjection?>? resolveLink = null)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = source ?? new DocumentSource(null, 0);
        var sourceVersion = Options.RetainAgentReadyFacts ? MarkdownAnalysisAdapter.AgentReadySourceVersion(markdown) : null;
        var analysis = retainedAnalysis is not null
            ? MarkdownAnalysisAdapter.RetainForBody(retainedAnalysis, markdown, resolved.FilePath, bodyOptions, bodyParts, sourceVersion)?.Analysis
            : null;
        if (analysis is null)
        {
            Interlocked.Increment(ref _parseCount);
            analysis = MarkdownAnalysisAdapter.AnalyzeBody(markdown, resolved.FilePath, bodyOptions, bodyParts, sourceVersion, cancellationToken);
        }
        var prepared = PrepareTree(analysis, cancellationToken);
        var (syntax, semantics) = Map(prepared, analysis, resolved, cancellationToken);
        var componentPlan = Options.Markdown.ProfileId == MarkdownOptions.DocumentationProfile && markdown.Contains(":::", StringComparison.Ordinal)
            ? MarkdownComponentRendering.Prepare(analysis, resolved, Options.Markdown.Components ?? MarkdownComponentRegistry.Empty,
                context, renderHtml, cancellationToken) : null;
        if (componentPlan is not null)
            semantics = semantics with { Components = componentPlan.Components, Diagnostics = semantics.Diagnostics.Concat(componentPlan.Diagnostics).ToArray() };
        var origins = renderHtml ? new List<MarkdownRenderOrigin>() : null;
        return new MarkdownCompilationResult(renderHtml
            ? LithoHtmlRenderer.RenderHtml(prepared.Blocks, prepared.HeadingIds, resolveLink,
                componentPlan?.HtmlByDirectiveStart, prepared.Footnotes, origins) : string.Empty, syntax, semantics)
        {
            RenderOrigins = origins is null ? [] : Array.AsReadOnly(origins.ToArray()),
            BodyAnalysis = Options.RetainAgentReadyFacts ? new MarkdownBodyAnalysisSnapshot(analysis) : null,
        };
    }

    private readonly record struct PreparedTree(
        IReadOnlyList<MarkdownBlock> Blocks,
        List<string> HeadingTexts,
        IReadOnlyList<string> HeadingIds,
        MarkdownFootnoteRenderPlan Footnotes);

    private static PreparedTree PrepareTree(MarkdownAnalysisResult analysis, CancellationToken cancellationToken)
    {
        var blocks = analysis.Blocks ?? [];
        var texts = new List<string>();
        var ids = new List<string>();
        foreach (var (_, fact) in HeadingFacts(blocks, analysis.Document))
        {
            cancellationToken.ThrowIfCancellationRequested();
            texts.Add(fact.Text.Text ?? string.Empty);
            ids.Add(MarkdownAnalysisAdapter.HeadingId(fact, analysis.Document));
        }
        return new PreparedTree(blocks, texts, ids, MarkdownFootnoteRenderPlan.Create(blocks, ids, cancellationToken));
    }

    public string RenderPlainText(string markdown) => MarkdownText.Plain(Parse(markdown));

    public IReadOnlyList<MarkdownBlock> Parse(string markdown, CancellationToken cancellationToken = default) =>
        ParseSyntax(markdown, cancellationToken).Blocks ?? [];

    private MarkdownAnalysisResult ParseSyntax(string markdown, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        Interlocked.Increment(ref _parseCount);
        var analysis = MarkdownAnalysisAdapter.AnalyzeBody(markdown, null, MarkdownAnalysisAdapter.EditorBodyOptionsFor(Options.Markdown),
            MarkdownAnalysisParts.Syntax | MarkdownAnalysisParts.Headings, null, cancellationToken);
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, null) is { } incomplete)
            throw new Quality.SiteQualityValidationException(new Quality.SiteQualityReport([incomplete]));
        return analysis;
    }

    internal (IReadOnlyList<MarkdownBlock> Tree, IReadOnlyList<string> HeadingIds) PrepareRender(string markdown)
    {
        var tree = PrepareTree(ParseSyntax(markdown, default), default);
        return (tree.Blocks, tree.HeadingIds);
    }

    internal static string RenderTree(IReadOnlyList<MarkdownBlock> tree, IReadOnlyList<string> headingIds)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(headingIds);
        return LithoHtmlRenderer.RenderHtml(tree, headingIds);
    }

    internal static IEnumerable<(MarkdownHeadingNode Node, MarkdownHeading Fact)> HeadingFacts(
        IReadOnlyList<MarkdownBlock> blocks, MarkdownDocument document)
    {
        var index = 0;
        foreach (var node in WalkHeadings(blocks))
        {
            while (index < document.Headings.Count && document.Headings[index].RawSpan.Start < node.Span.Start)
                index++;
            if (index == document.Headings.Count || document.Headings[index].RawSpan != node.Span)
                throw new InvalidDataException("The Markdown heading has no matching source span.");
            yield return (node, document.Headings[index++]);
        }
    }

    internal static IEnumerable<MarkdownHeadingNode> WalkHeadings(IReadOnlyList<MarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownHeadingNode heading:
                    yield return heading;
                    break;
                case MarkdownQuoteNode quote:
                    foreach (var nested in WalkHeadings(quote.Children))
                    {
                        yield return nested;
                    }

                    break;
                case MarkdownFootnoteDefinitionNode { IsDuplicate: false, Number: not null } footnote:
                    foreach (var nested in WalkHeadings(footnote.Children))
                        yield return nested;
                    break;
                case MarkdownAdmonitionNode admonition:
                    foreach (var nested in WalkHeadings(admonition.Children))
                    {
                        yield return nested;
                    }

                    break;
                case MarkdownDirectiveNode directive:
                    foreach (var nested in WalkHeadings(directive.Children))
                    {
                        yield return nested;
                    }

                    break;
                case MarkdownListNode list:
                    foreach (var item in list.Items)
                    {
                        foreach (var nested in WalkHeadings(item.Children))
                        {
                            yield return nested;
                        }
                    }

                    break;
            }
        }
    }
}
