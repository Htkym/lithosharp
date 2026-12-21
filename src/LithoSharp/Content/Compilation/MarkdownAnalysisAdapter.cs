using Syntamark;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content.Compilation;

internal static class MarkdownAnalysisAdapter
{
    internal const string IncompleteAnalysisDiagnosticId = "LSM013";
    private const string BodyScope = "lithosharp";
    private const MarkdownAnalysisParts BodyParts = MarkdownAnalysisParts.Syntax | MarkdownAnalysisParts.Headings
        | MarkdownAnalysisParts.UnsupportedSyntax;
    internal const MarkdownAnalysisParts InspectionParts = BodyParts | MarkdownAnalysisParts.FrontMatter
        | MarkdownAnalysisParts.Sections | MarkdownAnalysisParts.Links | MarkdownAnalysisParts.Fences;
    private static readonly MarkdownParseOptions BodyOptions = new(MarkdownInputKind.Body, profileId: MarkdownProfile.Documentation);
    private static readonly MarkdownParseOptions CommonMarkBodyOptions = new(MarkdownInputKind.Body, profileId: MarkdownProfile.CommonMark);
    private static readonly MarkdownParseOptions CommonMarkEditorOptions = CreateEditorOptions(MarkdownInputKind.Body, MarkdownProfile.CommonMark);
    private static readonly MarkdownParseOptions DocumentationEditorOptions = CreateEditorOptions(MarkdownInputKind.Body, MarkdownProfile.Documentation);
    private static readonly MarkdownParseOptions EditorOptions = CreateEditorOptions(MarkdownInputKind.Document, MarkdownProfile.Documentation);
    internal static string BodyOptionsHash => BodyOptions.Hash;

    internal static MarkdownParseOptions BodyOptionsFor(MarkdownOptions options)
    {
        options.Validate();
        return options.ProfileId == MarkdownProfile.CommonMark ? CommonMarkBodyOptions : BodyOptions;
    }

    internal static MarkdownAnalysisParts BodyPartsFor(MarkdownOptions options, bool retainAgentReadyFacts = false) => BodyParts
        | (options.ProfileId == MarkdownProfile.Documentation ? MarkdownAnalysisParts.Directives : MarkdownAnalysisParts.None)
        | (retainAgentReadyFacts ? MarkdownAnalysisParts.Links : MarkdownAnalysisParts.None);

    private static MarkdownParseOptions CreateEditorOptions(MarkdownInputKind kind, string profileId) => new(kind,
        kind == MarkdownInputKind.Document ? MarkdownFrontMatterRecovery.TreatAsBody : MarkdownFrontMatterRecovery.None,
        maxInputUtf16: 8 * 1024 * 1024, maxOutputItems: 1024 * 1024, maxScanUnits: 512 * 1024 * 1024, profileId: profileId);

    internal static MarkdownAnalysisResult InspectDocument(string raw, string sourcePath, CancellationToken cancellationToken) =>
        MarkdownParser.Analyze(raw, InspectionParts, BodyScope, sourcePath, null, EditorOptions, cancellationToken);

    internal static MarkdownAnalysisResult InspectBody(string body, string sourcePath, MarkdownOptions options,
        CancellationToken cancellationToken, string? sourceVersion = null, string scopeId = BodyScope,
        bool compatibilityAdvisories = false)
    {
        var parts = compatibilityAdvisories || body.Contains("[^", StringComparison.Ordinal)
            ? InspectionParts : InspectionParts & ~MarkdownAnalysisParts.UnsupportedSyntax;
        return MarkdownParser.Analyze(body, parts, scopeId, sourcePath, sourceVersion, EditorBodyOptionsFor(options), cancellationToken);
    }

    internal static MarkdownParseOptions EditorBodyOptionsFor(MarkdownOptions options)
    {
        options.Validate();
        return options.ProfileId == MarkdownProfile.CommonMark ? CommonMarkEditorOptions : DocumentationEditorOptions;
    }

    internal static MarkdownAnalysisResult AnalyzeBody(string body, string? sourcePath, CancellationToken cancellationToken) =>
        AnalyzeBody(body, sourcePath, BodyOptions, BodyParts | MarkdownAnalysisParts.Directives, null, cancellationToken);

    internal static MarkdownAnalysisResult AnalyzeBody(string body, string? sourcePath, MarkdownParseOptions options,
        MarkdownAnalysisParts parts, string? sourceVersion, CancellationToken cancellationToken) =>
        MarkdownParser.Analyze(body, parts, BodyScope, BodySourceId(sourcePath), sourceVersion, options, cancellationToken);

    internal static string AgentReadySourceVersion(string body) =>
        "agent-ready/" + MarkdownDocumentFingerprints.ExactBodyCacheHash(body);

    internal static MarkdownBodyAnalysisSnapshot AnalyzeOriginalBody(
        string body, string? sourcePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var options = body.Length <= BodyOptions.MaxInputUtf16 ? BodyOptions : DocumentationEditorOptions;
        return new MarkdownBodyAnalysisSnapshot(MarkdownParser.Analyze(body, BodyParts | MarkdownAnalysisParts.Directives, BodyScope,
            BodySourceId(sourcePath), null, options, cancellationToken));
    }

    /// <summary>Retains authoritative evidence only for the identical strict body request.</summary>
    internal static MarkdownBodyAnalysisSnapshot? RetainForBody(
        MarkdownBodyAnalysisSnapshot snapshot, string body, string? sourcePath)
        => RetainForBody(snapshot, body, sourcePath, BodyOptions, BodyParts | MarkdownAnalysisParts.Directives);

    internal static MarkdownBodyAnalysisSnapshot? RetainForBody(
        MarkdownBodyAnalysisSnapshot snapshot, string body, string? sourcePath, MarkdownParseOptions options, MarkdownAnalysisParts parts)
        => RetainForBody(snapshot, body, sourcePath, options, parts, null);

    internal static MarkdownBodyAnalysisSnapshot? RetainForBody(
        MarkdownBodyAnalysisSnapshot snapshot, string body, string? sourcePath, MarkdownParseOptions options, MarkdownAnalysisParts parts,
        string? sourceVersion)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(body);
        var analysis = snapshot.Analysis;
        if (!string.Equals(analysis.RawText, body, StringComparison.Ordinal)
            || !string.Equals(analysis.ParserVersion, SyntamarkInfo.ParserVersion, StringComparison.Ordinal)
            || !string.Equals(analysis.ProfileId, options.ProfileId, StringComparison.Ordinal)
            || !string.Equals(analysis.OptionsHash, options.Hash, StringComparison.Ordinal)
            || !string.Equals(analysis.ScopeId, BodyScope, StringComparison.Ordinal)
            || !string.Equals(analysis.SourceId, BodySourceId(sourcePath), StringComparison.Ordinal)
            || !string.Equals(analysis.SourceVersion, sourceVersion, StringComparison.Ordinal)
            || analysis.RequestedParts != parts)
            return null;

        if (analysis.Blocks is not null)
            return analysis.BodySpan is { Start: 0 } span && span.Length == body.Length ? snapshot : null;

        // A failed or resource-stopped request is reusable error evidence, not a
        // successful empty tree. Keeping it avoids retrying the identical request.
        return analysis.Diagnostics.Any(item => item.Origin is "input" or "resource") ? snapshot : null;
    }

    internal static IReadOnlyList<SiteDiagnostic> BodyDiagnostics(
        MarkdownBodyAnalysisSnapshot snapshot, string? sourcePath, int bodyStartLine = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var diagnostics = LithoLimits.MapDiagnostics(snapshot.Analysis, sourcePath, bodyStartLine,
            cancellationToken: cancellationToken).ToList();
        if (IncompleteDiagnostic(snapshot.Analysis, sourcePath, bodyStartLine) is { } incomplete)
            diagnostics.Add(incomplete);
        return Array.AsReadOnly(diagnostics.ToArray());
    }

    private static string BodySourceId(string? sourcePath) =>
        string.IsNullOrWhiteSpace(sourcePath) ? "body" : sourcePath;

    internal static SiteDiagnostic? IncompleteDiagnostic(MarkdownAnalysisResult analysis, string? sourcePath, int bodyStartLine = 1)
        => IncompleteDiagnostic(analysis.Document, sourcePath, bodyStartLine);

    internal static SiteDiagnostic? IncompleteDiagnostic(MarkdownDocument analysis, string? sourcePath, int bodyStartLine = 1)
    {
        var failure = analysis.Diagnostics.FirstOrDefault(item => item.Origin is "input" or "resource");
        if (analysis.Status != MarkdownParseStatus.Failed && failure is null && analysis.Coverage.RawPositions == MarkdownCoverageState.Complete)
            return null;
        SiteSourceLocation? location = null;
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            if (failure?.RawSpan is { } range)
            {
                var source = analysis.Coordinates;
                var (line, column) = source.GetLinePosition(range.Start);
                var (endLine, endColumn) = source.GetLinePosition(range.End);
                location = new SiteSourceLocation(sourcePath, bodyStartLine + line - 1, column,
                    bodyStartLine + endLine - 1, endColumn);
            }
            else
            {
                location = new SiteSourceLocation(sourcePath);
            }
        }
        return new SiteDiagnostic(IncompleteAnalysisDiagnosticId, SiteDiagnosticSeverity.Error,
            "Markdown analysis is incomplete; unavailable facts were not validated."
                + (failure is null ? string.Empty : " " + failure.Message), location);
    }

    internal static string HeadingId(MarkdownHeading heading, MarkdownDocument document)
    {
        if (heading.Slug.Length != 0)
            return heading.Slug;
        var reserved = document.Headings.Select(h => h.Slug).ToHashSet(StringComparer.Ordinal);
        var id = "section";
        for (var suffix = 1; reserved.Contains(id); suffix++)
            id = $"section-{suffix}";
        return id;
    }

    internal static IReadOnlyList<T> Published<T>(MarkdownSyntaxNode? root, MarkdownDocument document, IReadOnlyList<T> facts,
        Func<T, SourceSpan> span, CancellationToken token)
    {
        if (root is null || !document.RawText.Contains("[^", StringComparison.Ordinal))
            return facts;
        var hidden = root.DescendantsAndSelf(token).OfType<MarkdownFootnoteDefinitionNode>()
            .Where(d => d.IsDuplicate || !d.Number.HasValue).Select(d => d.Span).ToArray();
        if (hidden.Length == 0)
            return facts;
        var index = 0;
        var visible = new List<T>();
        foreach (var item in facts)
        {
            token.ThrowIfCancellationRequested();
            var start = span(item).Start;
            while (index < hidden.Length && hidden[index].End <= start)
                index++;
            if (index == hidden.Length || start < hidden[index].Start)
                visible.Add(item);
        }
        return visible;
    }

    internal static IReadOnlyList<DocumentHeading> InspectionHeadings(MarkdownAnalysisResult analysis, CancellationToken cancellationToken,
        int rawOffset = 0)
    {
        var result = new List<DocumentHeading>(analysis.Headings?.Count ?? 0);
        foreach (var heading in Published(analysis.Root, analysis.Document, analysis.Headings ?? [], static h => h.RawSpan, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new DocumentHeading(heading.Text.Text ?? string.Empty, HeadingId(heading, analysis.Document), heading.RawLevel,
                heading.RawLevel == 1 ? 2 : heading.RawLevel, heading.RawSpan.Shift(rawOffset))
            {
                LocalKey = heading.LocalKey,
            });
        }
        return result;
    }

    internal static IReadOnlyList<DocumentLink> InspectionLinks(MarkdownAnalysisResult analysis, CancellationToken cancellationToken,
        int rawOffset = 0)
    {
        var result = new List<DocumentLink>(analysis.Links?.Count ?? 0);
        foreach (var link in Published(analysis.Root, analysis.Document, analysis.Links ?? [], static l => l.RawSpan, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (link.Kind == MarkdownLinkKind.ReferenceDefinition || link.Target is null)
                continue;
            var raw = link.Kind == MarkdownLinkKind.Autolink ? link.Label.Text ?? string.Empty
                : analysis.RawText.Substring(link.RawSpan.Start, link.RawSpan.Length);
            result.Add(new DocumentLink(raw, link.Target, link.Title, link.Image,
                link.RawSpan.Shift(rawOffset)));
        }
        if (analysis.ProfileId == MarkdownOptions.DocumentationProfile && analysis.Blocks is { } blocks
            && analysis.RawText.Contains("[^", StringComparison.Ordinal))
        {
            var headings = InspectionHeadings(analysis, cancellationToken);
            var plan = MarkdownFootnoteRenderPlan.Create(blocks, headings.Select(static heading => heading.Id!).ToArray(), cancellationToken);
            foreach (var reference in plan.References)
            {
                var span = reference.Span;
                result.Add(new DocumentLink(analysis.RawText.Substring(span.Start, span.Length),
                    "#" + plan.DefinitionId(reference.Number!.Value), null, false,
                    span.Shift(rawOffset)));
            }
        }
        if (analysis.ProfileId == MarkdownOptions.DocumentationProfile)
            result.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        return result;
    }
}
