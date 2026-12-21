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

    internal static ParagraphInspection? TryApply(DocumentInfo? document, ParagraphInspection? previous,
        DocumentChangeSet changes, string updated)
    {
        if (changes.Changes is not [var edit] || edit.Text.Length > 4096 || edit.Length > 4096
            || !SimpleText(edit.Text) || !SimpleText(changes.PreviousText.AsSpan(edit.Start, edit.Length)))
            return null;
        var baseline = document ?? previous?.Baseline;
        if (baseline?.MarkdownSyntax is not { Status: MdParseStatus.Complete, Blocks: { Count: > 1 } blocks } analysis
            || edit.Start < baseline.BodyStartOffset || baseline.MarkdownComponents.Count != 0
            || analysis.Links?.Any(link => link.Kind == MdLinkKind.ReferenceDefinition) == true)
            return null;

        var before = changes.PreviousText.AsSpan();
        var start = before[..edit.Start].LastIndexOfAny('\r', '\n') + 1;
        var length = before[start..].IndexOfAny('\r', '\n');
        if (length is < 1 or > 4096 || !Isolated(before, start, start + length)
            || edit.Start + edit.Length > start + length || previous is not null && previous.start != start)
            return null;
        var original = before.Slice(start, length);
        var current = updated.AsSpan(start, length + edit.Text.Length - edit.Length);
        if (current.IsEmpty || original.Contains("]:", StringComparison.Ordinal) || current.Contains("]:", StringComparison.Ordinal)
            || original.Contains("[^", StringComparison.Ordinal) || current.Contains("[^", StringComparison.Ordinal))
            return null;
        var line = previous?.Line ?? LineNumber(before[..start]);
        if (previous is null && (!blocks.Any(block => block is LithoParagraph && block.Span.Start == start - baseline.BodyStartOffset
            && block.Span.Length == length) || baseline.Diagnostics.Any(diagnostic => diagnostic.Location?.Line == line)))
            return null;
        var options = MarkdownAnalysisAdapter.EditorBodyOptionsFor(new MarkdownOptions { ProfileId = analysis.ProfileId });
        var session = previous?.session ?? MdParseSession.CreateForAnalysis(original.ToString(), analysis.RequestedParts,
            analysis.ScopeId, analysis.SourceId, null, options, default);
        if (!original.SequenceEqual(session.Analysis.RawText))
            return null;
        var next = session.ApplyEdits(session.Analysis.TextHash,
            [new MdTextEdit(new MdRawRange(edit.Start - start, edit.Length), edit.Text)], null, options, default);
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
