using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using Syntamark.Compilation;

namespace LithoSharp.Inspection;

internal sealed class ParagraphInspection
{
    private readonly int start;
    private readonly MdAnalysisSession session;

    private ParagraphInspection(DocumentInfo baseline, int start, int line, MdAnalysisSession session)
    {
        Baseline = baseline;
        this.start = start;
        this.session = session;
        Line = line;
        Links = MarkdownAnalysisAdapter.InspectionLinks(session.Analysis, default)
            .Select(link => new DocumentLinkInfo(link.RawText, link.Url, link.Title, link.IsImage,
                new(baseline.SourcePath, line, link.Span.Start + 1, line, link.Span.End + 1))).ToArray();
        Metrics = new("ParagraphDelta", "None", baseline.MarkdownSyntax!.Blocks!.Count - 1, 0, 1,
            session.ScanUnits, session.OutputItems);
    }

    internal DocumentInfo Baseline { get; }
    internal int Line { get; }
    internal IReadOnlyList<DocumentLinkInfo> Links { get; }
    internal DocumentIncrementalAnalysis Metrics { get; }

    internal static ParagraphInspection? TryApply(DocumentInfo baseline, ParagraphInspection? previous, string source,
        int start, string original, string updated, DocumentTextChange edit)
    {
        if (original.Length is < 1 or > 4096 || updated.Length > 4096
            || !SimpleText(edit.Text) || !SimpleText(original.AsSpan(edit.Start, edit.Length))
            || baseline.MarkdownSyntax is not { Status: MdParseStatus.Complete, Blocks: { Count: > 1 } blocks } analysis
            || start < baseline.BodyStartOffset || baseline.MarkdownComponents.Count != 0
            || previous is not null && previous.start != start
            || previous is null && analysis.Links?.Any(link => link.Kind == MdLinkKind.ReferenceDefinition) == true)
            return null;

        var current = updated.AsSpan();
        if (current.IsEmpty || original.Contains("]:", StringComparison.Ordinal) || current.Contains("]:", StringComparison.Ordinal)
            || original.Contains("[^", StringComparison.Ordinal) || current.Contains("[^", StringComparison.Ordinal))
            return null;
        var line = previous?.Line ?? LineNumber(source.AsSpan(0, start));
        if (previous is null && (!Isolated(source, start, start + original.Length)
            || !blocks.Any(block => block is LithoParagraph && block.Span.Start == start - baseline.BodyStartOffset
                && block.Span.Length == original.Length)
            || baseline.Diagnostics.Any(diagnostic => diagnostic.Location?.Line == line)))
            return null;
        var options = MarkdownAnalysisAdapter.EditorBodyOptionsFor(new MarkdownOptions { ProfileId = analysis.ProfileId });
        var session = previous?.session ?? MdParseSession.CreateForAnalysis(original, analysis.RequestedParts,
            analysis.ScopeId, analysis.SourceId, null, options, default);
        if (original != session.Analysis.RawText)
            return null;
        var next = session.ApplyEdits(session.Analysis.TextHash,
            [new MdTextEdit(new MdRawRange(edit.Start, edit.Length), edit.Text)], null, options, default);
        if (!current.SequenceEqual(next.Analysis.RawText) || next.Analysis is not { Status: MdParseStatus.Complete, Blocks: [LithoParagraph] }
            || next.Analysis.Links?.Any(link => link.Kind == MdLinkKind.ReferenceDefinition) == true
            || LithoLimits.MapDiagnostics(next.Analysis, baseline.SourcePath, line).Count != 0)
            return null;
        return new ParagraphInspection(baseline, start, line, next);
    }

    private static bool SimpleText(ReadOnlySpan<char> text)
    {
        foreach (var ch in text)
            if (!char.IsLetterOrDigit(ch) && ch is not ('-' or '.' or '/' or '_'))
                return false;
        return true;
    }

    private static int LineNumber(ReadOnlySpan<char> text) =>
        1 + text.Count('\n') + text.Count('\r') - text.Count("\r\n");

    private static bool Isolated(ReadOnlySpan<char> text, int start, int end)
    {
        var before = start - (text[..start].EndsWith("\r\n") ? 2 : 1);
        var after = end + (text[end..].StartsWith("\r\n") ? 2 : 1);
        return (before <= 0 || text[before - 1] is '\r' or '\n')
            && (after == text.Length || text[after] is '\r' or '\n');
    }
}
