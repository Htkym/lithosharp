using Syntamark.Compilation;
namespace LithoSharp.Content.Compilation;

internal sealed partial class LithoMarkdownCompiler : IMarkdownCompiler
{
    private int _parseCount;
    private readonly MdOptions bodyOptions;
    private readonly MdAnalysisParts bodyParts;

    internal const string ImplementationVersion = "5";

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

        Fingerprint = $"lithosharp/{ImplementationVersion}/spec={SpecVersion}/parser={MdParserVersion.Value}/runtime={typeof(LithoBlockParser).Module.ModuleVersionId:N}/profile={Options.Markdown.ProfileId}/options={bodyOptions.Hash}/syntax={Options.SyntaxProfile}/output={Options.OutputProfile}/components={Options.Markdown.Components?.Fingerprint ?? "none"}"
            + (Options.RetainAgentReadyFacts ? $"/agent-ready=1/parts={(int)bodyParts}" : string.Empty);
    }

    public string Frontend => "lithosharp";

    public MarkdownCompilerOptions Options { get; }

    public string Fingerprint { get; }

    public int ParseCount => Volatile.Read(ref _parseCount);

    public MarkdownCompilationResult Compile(string markdown)
    {
        if (Options.Markdown.ProfileId == MarkdownOptions.DocumentationProfile)
            return CompileComponents(markdown, null);
        var prepared = PrepareTree(Parse(markdown), default, Options.Markdown.ProfileId);
        return new MarkdownCompilationResult(RenderHtml(prepared));
    }

    public MarkdownCompilationResult Compile(string markdown, ComponentRenderingContext context) =>
        Options.Markdown.ProfileId != MarkdownOptions.DocumentationProfile ? Compile(markdown)
            : CompileComponents(markdown, context, context.Cancellation);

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
        var prepared = PrepareTree(analysis.Blocks ?? [], cancellationToken, Options.Markdown.ProfileId);
        var (syntax, semantics) = Map(prepared, analysis, resolved, cancellationToken);
        var componentPlan = Options.Markdown.ProfileId == MarkdownOptions.DocumentationProfile
            ? MarkdownComponentRendering.Prepare(analysis, resolved, Options.Markdown.Components ?? MarkdownComponentRegistry.Empty,
                context, renderHtml, cancellationToken, Options.RetainAgentReadyFacts && context?.SuppressPublicMarkdown != true) : null;
        if (componentPlan is not null)
            semantics = semantics with { Components = componentPlan.Components, Diagnostics = semantics.Diagnostics.Concat(componentPlan.Diagnostics).ToArray() };
        var origins = renderHtml ? new List<MarkdownRenderOrigin>() : null;
        return new MarkdownCompilationResult(renderHtml
            ? LithoHtmlRenderer.RenderHtml(prepared.Blocks, prepared.HeadingIds, resolveLink,
                componentPlan?.HtmlByDirectiveStart, prepared.Footnotes, origins) : string.Empty, syntax, semantics)
        {
            RenderOrigins = origins is null ? [] : Array.AsReadOnly(origins.ToArray()),
            BodyAnalysis = Options.RetainAgentReadyFacts ? new MarkdownBodyAnalysisSnapshot(analysis) : null,
            PublicMarkdownFailures = componentPlan?.PublicMarkdownFailures ?? new HashSet<int>(),
            PublicMarkdownComponents = componentPlan?.PublicMarkdownByDirectiveStart ?? new Dictionary<int, string?>(),
        };
    }

    private readonly record struct PreparedTree(
        IReadOnlyList<LithoBlock> Blocks,
        List<string> HeadingTexts,
        IReadOnlyList<string> HeadingIds,
        MarkdownFootnoteRenderPlan Footnotes);

    private static PreparedTree PrepareTree(IReadOnlyList<LithoBlock> blocks, CancellationToken cancellationToken,
        string profileId)
    {
        var texts = new List<string>();
        CollectHeadingTexts(blocks, texts, cancellationToken, profileId);
        var ids = AssignIds(texts);
        return new PreparedTree(blocks, texts, ids, MarkdownFootnoteRenderPlan.Create(blocks, ids, cancellationToken));
    }

    private static string RenderHtml(PreparedTree prepared) =>
        LithoHtmlRenderer.RenderHtml(prepared.Blocks, prepared.HeadingIds, footnotes: prepared.Footnotes);

    public string RenderPlainText(string markdown) =>
        LithoLegacyTextPolicy.Plain(Parse(markdown));

    public IReadOnlyList<LithoBlock> Parse(string markdown, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        Interlocked.Increment(ref _parseCount);
        if (Options.Markdown.ProfileId == MarkdownOptions.LegacyProfile)
            return LithoBlockParser.ParseBlocks(markdown, cancellationToken).Blocks;
        var options = new MdOptions(MdInputKind.Body, maxInputUtf16: 8 * 1024 * 1024,
            maxOutputItems: 1024 * 1024, maxScanUnits: 512 * 1024 * 1024, profileId: Options.Markdown.ProfileId);
        var analysis = MarkdownAnalysisAdapter.AnalyzeBody(markdown, null, options, MdAnalysisParts.None, cancellationToken);
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, null) is { } incomplete)
            throw new Quality.SiteQualityValidationException(new Quality.SiteQualityReport([incomplete]));
        return analysis.Blocks ?? [];
    }

    internal (IReadOnlyList<LithoBlock> Tree, IReadOnlyList<string> HeadingIds) PrepareRender(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var tree = Parse(markdown);
        var texts = new List<string>();
        CollectHeadingTexts(tree, texts, CancellationToken.None, Options.Markdown.ProfileId);
        return (tree, AssignIds(texts));
    }

    internal static string RenderTree(IReadOnlyList<LithoBlock> tree, IReadOnlyList<string> headingIds)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(headingIds);
        return LithoHtmlRenderer.RenderHtml(tree, headingIds);
    }

    private static IReadOnlyList<string> AssignIds(List<string> texts) => LithoSlug.Assign(texts);

    private static void CollectHeadingTexts(IReadOnlyList<LithoBlock> blocks, List<string> texts, CancellationToken cancellationToken,
        string profileId)
    {
        foreach (var heading in WalkHeadings(blocks))
        {
            cancellationToken.ThrowIfCancellationRequested();
            texts.Add(MarkdownAnalysisAdapter.HeadingText(heading, profileId, cancellationToken));
        }
    }

    internal static IEnumerable<LithoHeading> WalkHeadings(IReadOnlyList<LithoBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case LithoHeading heading:
                    yield return heading;
                    break;
                case LithoQuote quote:
                    foreach (var nested in WalkHeadings(quote.Children))
                    {
                        yield return nested;
                    }

                    break;
                case LithoFootnoteDefinition { IsDuplicate: false, Number: not null } footnote:
                    foreach (var nested in WalkHeadings(footnote.Children))
                        yield return nested;
                    break;
                case LithoAdmonition admonition:
                    foreach (var nested in WalkHeadings(admonition.Children))
                    {
                        yield return nested;
                    }

                    break;
                case LithoDirective directive:
                    foreach (var nested in WalkHeadings(directive.Children))
                    {
                        yield return nested;
                    }

                    break;
                case LithoList list:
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
