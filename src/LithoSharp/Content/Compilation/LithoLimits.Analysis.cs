using Syntamark;
using SiteDiagnostics = LithoSharp.Diagnostics;

namespace LithoSharp.Content.Compilation;

internal static partial class LithoLimits
{
    internal static IReadOnlyList<SiteDiagnostics.SiteDiagnostic> MapDiagnostics(
        MarkdownAnalysisResult analysis, string? filePath, int bodyStartLine = 1,
        bool includeCompatibilityAdvisories = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        cancellationToken.ThrowIfCancellationRequested();
        var browserOffset = BrowserAssetOffset(analysis, cancellationToken);
        if (browserOffset is null && analysis.Diagnostics.Count == 0 && analysis.UnsupportedSyntax is not { Count: > 0 })
            return [];
        var result = new List<SiteDiagnostics.SiteDiagnostic>();
        var advisories = new List<(int Offset, SiteDiagnostics.SiteDiagnostic Diagnostic)>();
        var seen = new HashSet<MarkdownUnsupportedSyntaxKind>();
        TextCoordinateIndex? source = null;
        foreach (var diagnostic in analysis.Diagnostics.Where(static item => item.Origin == "footnote"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SiteDiagnostics.SiteSourceLocation? location = null;
            if (!string.IsNullOrWhiteSpace(filePath) && diagnostic.RawSpan is { } range)
            {
                source ??= analysis.Document.Coordinates;
                var (line, column) = source.GetLinePosition(range.Start);
                var (endLine, endColumn) = source.GetLinePosition(range.End);
                location = new SiteDiagnostics.SiteSourceLocation(filePath, bodyStartLine + line - 1, column,
                    bodyStartLine + endLine - 1, endColumn);
            }
            result.Add(new SiteDiagnostics.SiteDiagnostic(diagnostic.Id, diagnostic.Severity switch
            {
                MarkdownDiagnosticSeverity.Error => SiteDiagnostics.SiteDiagnosticSeverity.Error,
                MarkdownDiagnosticSeverity.Warning => SiteDiagnostics.SiteDiagnosticSeverity.Warning,
                _ => SiteDiagnostics.SiteDiagnosticSeverity.Info,
            }, diagnostic.Message, location));
        }
        if (analysis.GetAvailability(MarkdownAnalysisParts.UnsupportedSyntax) is MarkdownAnalysisAvailability.Complete or MarkdownAnalysisAvailability.Partial
            && analysis.UnsupportedSyntax is { } candidates)
        {
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source ??= analysis.Document.Coordinates;
                var diagnostic = UnsupportedDiagnostic(candidate, source, filePath, bodyStartLine);
                if (diagnostic is null || !seen.Add(candidate.Kind))
                    continue;
                if (candidate.Kind == MarkdownUnsupportedSyntaxKind.Footnote)
                    result.Add(diagnostic);
                else if (includeCompatibilityAdvisories)
                    advisories.Add((candidate.RawSpan.Start, diagnostic));
            }
        }

        if (browserOffset is { } offset)
            result.Add(BrowserAsset(analysis.RawText, filePath, offset, bodyStartLine));
        advisories.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
        result.AddRange(advisories.Select(static item => item.Diagnostic));
        return result;
    }

    private static SiteDiagnostics.SiteDiagnostic? UnsupportedDiagnostic(
        MarkdownUnsupportedSyntaxCandidate candidate, TextCoordinateIndex source, string? filePath, int bodyStartLine)
    {
        var descriptor = candidate.Kind switch
        {
            MarkdownUnsupportedSyntaxKind.Footnote when candidate.Reason is "footnoteReference" or "footnoteDefinition" =>
                (UnsupportedFootnoteDiagnosticId, SiteDiagnostics.SiteDiagnosticSeverity.Warning,
                "Footnote syntax stays literal text in the Litho compiler (U01-footnotes); previously it rendered footnote links. Use an explicit link or section instead."),
            MarkdownUnsupportedSyntaxKind.DefinitionList when candidate.Reason == "definitionListMarker" =>
                (UnsupportedDefinitionListDiagnosticId, SiteDiagnostics.SiteDiagnosticSeverity.Info,
                "Definition list syntax stays literal paragraphs in the Litho compiler (U02-definition-lists). Use a bullet list or a GFM pipe table instead."),
            MarkdownUnsupportedSyntaxKind.GenericAttribute when candidate.Reason == "genericAttribute" =>
                (UnsupportedGenericAttributeDiagnosticId, SiteDiagnostics.SiteDiagnosticSeverity.Info,
                "Generic attribute syntax stays literal text in the Litho compiler (U13-generic-attributes). Remove the attribute or use a supported heading and link form instead."),
            MarkdownUnsupportedSyntaxKind.GridTable when candidate.Reason == "gridTableBorder" =>
                (UnsupportedGridTableDiagnosticId, SiteDiagnostics.SiteDiagnosticSeverity.Info,
                "Grid table syntax stays literal paragraphs in the Litho compiler (U12-grid-tables). Use a GFM pipe table instead."),
            _ => ((string?)null, SiteDiagnostics.SiteDiagnosticSeverity.Info, string.Empty),
        };
        if (descriptor.Item1 is null)
            return null;
        SiteDiagnostics.SiteSourceLocation? location = null;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var (line, column) = source.GetLinePosition(candidate.RawSpan.Start);
            location = new SiteDiagnostics.SiteSourceLocation(filePath, bodyStartLine + line - 1, column);
        }
        return new SiteDiagnostics.SiteDiagnostic(descriptor.Item1, descriptor.Item2, descriptor.Item3, location);
    }

    private static int? BrowserAssetOffset(MarkdownAnalysisResult analysis, CancellationToken cancellationToken)
    {
        int? offset = null;
        void Consider(int start) => offset = offset is { } previous ? Math.Min(previous, start) : start;
        if (analysis.Root is { } root)
        {
            var raw = analysis.RawText;
            if (raw.Contains('$') || raw.Contains("mermaid", StringComparison.Ordinal) || raw.Contains("nomnoml", StringComparison.Ordinal))
                foreach (var node in root.DescendantsAndSelf(cancellationToken))
                    if (node is MarkdownMathNode or MarkdownMathInlineNode or MarkdownCodeNode { Fenced: true, Info: "mermaid" or "nomnoml" })
                        Consider(node.Span.Start);
            return offset;
        }
        if (analysis.GetAvailability(MarkdownAnalysisParts.Fences) is MarkdownAnalysisAvailability.Complete or MarkdownAnalysisAvailability.Partial
            && analysis.Fences is { } fences)
            foreach (var fence in fences)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fence.Info?.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is "mermaid" or "nomnoml")
                    Consider(fence.RawSpan.Start);
            }
        return offset;
    }
}
