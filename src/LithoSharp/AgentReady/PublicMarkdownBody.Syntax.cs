using System.Runtime.CompilerServices;
using System.Text;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using Syntamark.Compilation;

namespace LithoSharp.AgentReady;

internal static partial class PublicMarkdownBody
{
    private static IReadOnlyDictionary<int, LithoAdmonition> Admonitions(MdAnalysisResult analysis, CancellationToken token)
    {
        var result = new Dictionary<int, LithoAdmonition>();
        var pending = new Stack<LithoBlock>((analysis.Blocks ?? []).Reverse());
        while (pending.TryPop(out var block))
        {
            token.ThrowIfCancellationRequested();
            if (block is LithoAdmonition admonition)
                result[admonition.Span.Start] = admonition;
            IEnumerable<LithoBlock> children = block switch
            {
                LithoAdmonition item => item.Children,
                LithoDirective item => item.Children,
                LithoQuote item => item.Children,
                LithoFootnoteDefinition item => item.Children,
                LithoList item => item.Items.SelectMany(child => child.Children),
                _ => [],
            };
            foreach (var child in children.Reverse())
                pending.Push(child);
        }
        return result;
    }

    private sealed record SyntaxMeaning(MdSyntaxKind Kind, string? Text, int? HeadingLevel, int? OrderedListStart,
        bool? IsTightList, bool? TaskChecked, string? CodeInfo, string? Target, string? Title,
        string? ReferenceLabel, string? FootnoteLabel, bool? FootnoteIsDuplicate);
    private sealed record PreservedNode(MdRawRange Span, SyntaxMeaning Meaning);

    private static SyntaxMeaning Meaning(MdSyntaxNode node) => new(node.Kind, node.Text, node.HeadingLevel,
        node.OrderedListStart, node.IsTightList, node.TaskChecked, node.CodeInfo, node.Target, node.Title,
        node.ReferenceLabel, node.FootnoteNormalizedLabel, node.FootnoteIsDuplicate);

    private static IReadOnlyList<PreservedNode> PreservedSyntax(MdAnalysisResult analysis,
        IReadOnlyList<MdSourceEdit> edits, CancellationToken token)
    {
        var ordered = edits.OrderBy(edit => edit.Target.Span.Start).ToArray();
        var deltas = new int[ordered.Length + 1];
        for (var index = 0; index < ordered.Length; index++)
            deltas[index + 1] = checked(deltas[index] + ordered[index].Replacement.Length - ordered[index].Target.Span.Length);
        var result = new List<PreservedNode>();
        foreach (var node in analysis.Root!.DescendantsAndSelf(token))
        {
            if (node.Kind == MdSyntaxKind.Document || node.RawSpan is not { Length: > 0 } span)
                continue;
            var low = 0;
            var high = ordered.Length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (ordered[middle].Target.Span.End <= span.Start)
                    low = middle + 1;
                else
                    high = middle;
            }
            if (low < ordered.Length && ordered[low].Target.Span.Start < span.End)
                continue;
            result.Add(new(new(checked(span.Start + deltas[low]), span.Length), Meaning(node)));
        }
        return result;
    }
    private sealed record FootnoteMeaning(string Label, bool Resolved, string? Binding);

    private static Dictionary<string, FootnoteMeaning> FootnoteMeanings(MdAnalysisResult analysis, MdSourceMap origins, CancellationToken token)
    {
        var facts = MdFootnotes.FromAnalysis(analysis, token);
        var definitions = facts.Definitions.Where(item => !item.IsDuplicate)
            .ToDictionary(item => item.NormalizedLabel, item => ReferenceOrigin(origins, item.LabelRawSpan, token), StringComparer.Ordinal);
        var meanings = new Dictionary<string, FootnoteMeaning>(StringComparer.Ordinal);
        foreach (var reference in facts.References)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceOrigin(origins, reference.RawSpan, token) is { } key)
                meanings[key] = new(reference.NormalizedLabel, reference.IsResolved,
                    reference.IsResolved ? definitions.GetValueOrDefault(reference.NormalizedLabel) : null);
        }
        return meanings;
    }

    private static string? ReferenceOrigin(MdSourceMap map, MdRawRange span, CancellationToken cancellationToken)
    {
        var mapped = map.Map(span, cancellationToken);
        if (mapped.Precision != MdMappingPrecision.Exact || mapped.Origins.Count != 1)
            return null;
        var origin = mapped.Origins[0];
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            origin.Source.SourceId,
            origin.Source.Version,
            origin.Source.TextHash,
            origin.Span.Start,
            origin.Span.Length
        });
    }

    private static bool Complete(MdAnalysisResult analysis, MarkdownOptions options) =>
        analysis.Status == MdParseStatus.Complete && analysis.ParserVersion == MdParserVersion.Value
        && analysis.ProfileId == options.ProfileId && analysis.OptionsHash == MarkdownAnalysisAdapter.BodyOptionsFor(options).Hash
        && analysis.SourceVersion == MarkdownAnalysisAdapter.AgentReadySourceVersion(analysis.RawText)
        && analysis.BodySpan is { Start: 0 } body && body.Length == analysis.RawText.Length
        && analysis.GetAvailability(MdAnalysisParts.Syntax) == MdAnalysisAvailability.Complete
        && analysis.GetAvailability(MdAnalysisParts.Links) == MdAnalysisAvailability.Complete
        && analysis.GetAvailability(MdAnalysisParts.UnsupportedSyntax) == MdAnalysisAvailability.Complete;

    private static PublicMarkdownBodyResult? CheckLiteralMarkup(MdAnalysisResult analysis, MdSourceSnapshot source,
        List<MdSourceEdit> edits, bool removeComments, CancellationToken cancellationToken)
    {
        var candidates = new SortedSet<int>();
        var opaque = new List<MdRawRange>();
        var literalRanges = new List<MdRawRange>();
        var unknownOpaque = false;
        foreach (var node in analysis.Root!.DescendantsAndSelf(cancellationToken))
        {
            if (node.Kind is MdSyntaxKind.FencedCodeBlock or MdSyntaxKind.IndentedCodeBlock or MdSyntaxKind.CodeSpan
                or MdSyntaxKind.MathBlock or MdSyntaxKind.MathInline or MdSyntaxKind.Autolink)
            {
                if (node.RawSpan is { } range)
                    opaque.Add(range);
                else
                    unknownOpaque = true;
            }
            if (node.Kind is MdSyntaxKind.Text or MdSyntaxKind.Emphasis or MdSyntaxKind.StrongEmphasis or MdSyntaxKind.Strikethrough
                && node.RawSpan is { } literalRange)
                literalRanges.Add(literalRange);
            if (node.Kind != MdSyntaxKind.Text || node.Text?.Contains('<') != true)
                continue;
            if (node.RawSpan is not { } span)
                return Unavailable("A literal markup source range is unavailable.");
            for (var at = span.Start; at < span.End; at++)
                if (source.Text[at] == '<')
                    candidates.Add(at);
        }
        if (candidates.Count == 0)
            return null;
        if (unknownOpaque)
            return Unavailable("An opaque source range is unavailable for literal markup checking.");
        foreach (var link in analysis.Links!)
            if (link.TargetRawSpan is { } span)
                opaque.Add(span);
        var blocked = new List<MdRawRange>();
        foreach (var span in opaque.Concat(edits.Select(edit => edit.Target.Span)).OrderBy(span => span.Start))
        {
            if (blocked.Count != 0 && span.Start <= blocked[^1].End)
                blocked[^1] = new(blocked[^1].Start, Math.Max(span.End, blocked[^1].End) - blocked[^1].Start);
            else
                blocked.Add(span);
        }
        var allowed = new List<MdRawRange>();
        foreach (var span in literalRanges.OrderBy(span => span.Start))
        {
            if (allowed.Count != 0 && span.Start <= allowed[^1].End)
                allowed[^1] = new(allowed[^1].Start, Math.Max(span.End, allowed[^1].End) - allowed[^1].Start);
            else
                allowed.Add(span);
        }
        var allowedIndex = 0;
        var blockedIndex = 0;
        var commentEnd = 0;
        foreach (var at in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (at < commentEnd)
                continue;
            while (blockedIndex < blocked.Count && blocked[blockedIndex].End <= at)
                blockedIndex++;
            if (blockedIndex < blocked.Count && blocked[blockedIndex].Start <= at)
                continue;
            var slashes = 0;
            for (var previous = at - 1; previous >= 0 && source.Text[previous] == '\\'; previous--)
                slashes++;
            if ((slashes & 1) != 0)
                continue;
            if (!CommonMarkHtml.TryReadInline(source.Text, at, out var length))
            {
                if (at + 1 < source.Text.Length && (char.IsAsciiLetter(source.Text[at + 1]) || source.Text[at + 1] is '!' or '/' or '?' or '>' or '{'))
                    return Unsupported("Unrecognized literal markup has no complete public Markdown representation.");
                continue;
            }
            if (!source.Text.AsSpan(at).StartsWith("<!--", StringComparison.Ordinal))
                return Unsupported("Literal HTML or JSX has no declared public Markdown alternative.");
            if (!removeComments)
                return Unsupported("A supplied public alternative still contains a comment.");
            var comment = new MdRawRange(at, length);
            if (blockedIndex < blocked.Count && blocked[blockedIndex].Start < comment.End)
                return Unavailable("A literal comment intersects an opaque or transformed source range.");
            while (allowedIndex < allowed.Count && allowed[allowedIndex].End <= at)
                allowedIndex++;
            if (allowedIndex == allowed.Count || allowed[allowedIndex].Start > at || allowed[allowedIndex].End < comment.End
                || source.Text.AsSpan(at, length).IndexOfAny('\r', '\n') >= 0)
                return Unavailable("A literal comment crosses an unverified inline or structural boundary.");
            var raw = source.Text.Substring(at, length);
            var replacement = string.Create(raw.Length, raw, static (output, input) =>
            {
                for (var index = 0; index < output.Length; index++)
                    output[index] = input[index] is '\r' or '\n' ? input[index] : ' ';
            });
            edits.Add(new(new(source, comment), raw, replacement));
            commentEnd = comment.End;
        }
        return null;
    }

    private static bool OnlyComments(string raw)
    {
        var index = 0;
        while (index < raw.Length)
        {
            if (char.IsWhiteSpace(raw[index]))
            {
                index++;
                continue;
            }
            if (!raw.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
                return false;
            if (!CommonMarkHtml.TryReadInline(raw, index, out var length))
                return false;
            index += length;
        }
        return true;
    }

    private static MdSourceMap Identity(MdSourceSnapshot output, MdSourceSnapshot input) => new(output,
        output.Text.Length == 0 ? [] : [new(new(0, output.Text.Length), new(input, new(0, input.Text.Length)), MdSegmentKind.Linear)]);

    private static bool TryApply(MdSourceSnapshot input, MdSourceMap upstream, IReadOnlyList<MdSourceEdit> edits,
        out MdSourceSnapshot output, out MdSourceMap map)
    {
        output = input;
        map = upstream;
        if (edits.Count == 0)
            return true;
        var ordered = edits.OrderBy(edit => edit.Target.Span.Start).ThenBy(edit => edit.Target.Span.End).ToArray();
        var text = new StringBuilder(input.Text.Length);
        var segments = new List<MdSourceMapSegment>();
        var cursor = 0;
        foreach (var edit in ordered)
        {
            if (!edit.IsApplicable(input) || edit.Target.Span.Start < cursor)
                return false;
            AppendOriginal(cursor, edit.Target.Span.Start - cursor);
            if (edit.Replacement.Length != 0)
            {
                segments.Add(new(new(text.Length, edit.Replacement.Length), edit.Target, MdSegmentKind.Atomic));
                text.Append(edit.Replacement);
            }
            cursor = edit.Target.Span.End;
        }
        AppendOriginal(cursor, input.Text.Length - cursor);
        var body = text.ToString();
        if (body == input.Text)
            return true;
        output = new(input.SourceId, MarkdownAnalysisAdapter.AgentReadySourceVersion(body), body);
        map = new MdSourceMap(output, segments).Compose([upstream]);
        return true;

        void AppendOriginal(int start, int length)
        {
            if (length == 0)
                return;
            segments.Add(new(new(text.Length, length), new(input, new(start, length)), MdSegmentKind.Linear));
            text.Append(input.Text, start, length);
        }
    }

    private static PublicMarkdownBodyResult Unsupported(string reason) => new(PublicMarkdownStatus.Unsupported, null, reason);
    private static PublicMarkdownBodyResult Unavailable(string reason) => new(PublicMarkdownStatus.Unavailable, null, reason);
}
