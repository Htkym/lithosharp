using Syntamark;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal sealed record MarkdownInclusionOrigin(SourceSpan OutputSpan, SiteSourceLocation Directive);

internal static class MarkdownInclusionDiagnosticIds
{
    public const string MissingIncludeFile = "LSM011";

    public const string MissingIncludeRegion = "LSM012";
}

internal static partial class MarkdownCodeInclusion
{
    internal sealed record ResolvedInclusion(byte[] TargetBytes, int SpanStart, int SpanLength, string TargetRelativePath, string RawHash);

    internal sealed record InclusionResult(
        string Body,
        IReadOnlyList<ResolvedInclusion> Resolved,
        IReadOnlyList<SiteDiagnostic> Diagnostics)
    {
        internal SourceMap? SourceMap { get; init; }
        internal string? OriginalSourceId { get; init; }
        internal IReadOnlyList<MarkdownInclusionOrigin> Origins { get; init; } = [];
    }

    private sealed record IncludeTarget(string Content, string RelativePath, string RawHash,
        SourceSnapshot Source, SourceSpan SourceSpan);

    private sealed record BodyLine(string Text, int Offset, string Break);

    public static async ValueTask<InclusionResult> ResolveAsync(
        string fileText,
        string body,
        string postDirectory,
        string inputRoot,
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileText);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(postDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        var lines = SplitLines(body);
        var fences = FindInclusionFences(lines);
        var bodyOffset = fileText.Length - body.Length;
        if (bodyOffset < 0 || !fileText.AsSpan(bodyOffset).SequenceEqual(body))
            throw new ArgumentException("The body must be an exact suffix of its original source.", nameof(body));
        if (fences.Count == 0)
        {
            return new InclusionResult(body, [], [])
            {
                OriginalSourceId = relativePath,
            };
        }

        var original = new SourceSnapshot(relativePath, MarkdownDocumentFingerprints.ExactBodyCacheHash(fileText), fileText);
        var source = new TextCoordinateIndex(fileText);
        var resolved = new List<ResolvedInclusion>(fences.Count);
        var diagnostics = new List<SiteDiagnostic>();
        var segments = new List<SourceMapSegment>();
        var origins = new List<MarkdownInclusionOrigin>();
        var builder = new StringBuilder(body.Length);
        var cursor = 0;
        void AppendOriginal(int start, int length)
        {
            if (length == 0)
                return;
            segments.Add(new SourceMapSegment(new SourceSpan(builder.Length, length),
                new SourceRange(original, new SourceSpan(bodyOffset + start, length)), MarkdownSegmentKind.Linear));
            builder.Append(body, start, length);
        }
        foreach (var fence in fences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppendOriginal(cursor, fence.ContentStart - cursor);
            var (line, column) = source.GetLinePosition(
                Math.Min(bodyOffset + fence.FenceStart, fileText.Length));
            var location = new SiteSourceLocation(relativePath, line, column);
            var target = await ReadTargetAsync(
                fence, postDirectory, inputRoot, location, diagnostics, cancellationToken).ConfigureAwait(false);
            if (target is null)
            {
                AppendOriginal(fence.ContentStart, fence.ContentEnd - fence.ContentStart);
            }
            else
            {
                var start = builder.Length;
                if (target.Content.Length != 0)
                    segments.Add(new SourceMapSegment(new SourceSpan(start, target.Content.Length),
                        new SourceRange(target.Source, target.SourceSpan), MarkdownSegmentKind.Linear));
                builder.Append(target.Content);
                if (target.Content.Length > 0 && target.Content[^1] is not ('\r' or '\n'))
                {
                    segments.Add(new SourceMapSegment(new SourceSpan(builder.Length, 1), null, MarkdownSegmentKind.Unknown));
                    builder.Append('\n');
                }
                origins.Add(new MarkdownInclusionOrigin(new SourceSpan(start, builder.Length - start), location));
                resolved.Add(new ResolvedInclusion(
                    Encoding.UTF8.GetBytes(target.Content), fence.FenceStart, fence.ContentEnd - fence.FenceStart,
                    target.RelativePath, target.RawHash));
            }

            cursor = fence.ContentEnd;
        }

        AppendOriginal(cursor, body.Length - cursor);
        var finalBody = builder.ToString();
        return new InclusionResult(finalBody, resolved, diagnostics)
        {
            OriginalSourceId = relativePath,
            SourceMap = new SourceMap(new SourceSnapshot("lithosharp:included:" + relativePath,
                MarkdownDocumentFingerprints.ExactBodyCacheHash(finalBody), finalBody), segments),
            Origins = origins.AsReadOnly(),
        };
    }

    private sealed record InclusionFence(
        int FenceStart,
        int ContentStart,
        int ContentEnd,
        string Source,
        string? Region);

    private static List<BodyLine> SplitLines(string text)
    {
        var lines = new List<BodyLine>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                var next = index + 1 < text.Length && text[index + 1] == '\n' ? index + 2 : index + 1;
                lines.Add(new BodyLine(text[start..index], start, text[index..next]));
                start = next;
                index = next - 1;
            }
            else if (text[index] == '\n')
            {
                lines.Add(new BodyLine(text[start..index], start, text[index..(index + 1)]));
                start = index + 1;
            }
        }

        lines.Add(new BodyLine(text[start..], start, string.Empty));
        return lines;
    }

    private static List<InclusionFence> FindInclusionFences(List<BodyLine> lines)
    {
        var fences = new List<InclusionFence>();
        var index = 0;
        while (index < lines.Count)
        {
            if (!TryParseFenceOpen(lines[index].Text, out var source, out var region, out var fenceChar, out var run))
            {
                index++;
                continue;
            }

            var contentStart = lines[index].Offset + lines[index].Text.Length + lines[index].Break.Length;
            var cursor = index + 1;
            while (cursor < lines.Count && !IsFenceClose(lines[cursor].Text, fenceChar, run))
            {
                cursor++;
            }

            var contentEnd = cursor < lines.Count
                ? lines[cursor].Offset
                : lines[^1].Offset + lines[^1].Text.Length + lines[^1].Break.Length;
            if (source is not null)
                fences.Add(new InclusionFence(lines[index].Offset, contentStart, contentEnd, source, region));
            index = Math.Max(cursor + (cursor < lines.Count ? 1 : 0), index + 1);
        }

        return fences;
    }

    private static bool TryParseFenceOpen(
        string text, out string? source, out string? region, out char fenceChar, out int run)
    {
        source = null;
        region = null;
        fenceChar = '\0';
        run = 0;
        CountIndent(text, out var chars, out var columns);
        if (columns >= 4 || chars >= text.Length)
        {
            return false;
        }

        fenceChar = text[chars];
        if (fenceChar is not ('`' or '~'))
        {
            return false;
        }

        while (chars + run < text.Length && text[chars + run] == fenceChar)
        {
            run++;
        }

        if (run < 3)
        {
            return false;
        }

        var info = text[(chars + run)..];
        if (fenceChar == '`' && info.Contains('`'))
        {
            return false;
        }

        var sourceMatch = SourceAttribute().Match(info);
        if (!sourceMatch.Success || string.IsNullOrWhiteSpace(sourceMatch.Groups[1].Value))
        {
            return true;
        }

        source = sourceMatch.Groups[1].Value;
        var regionMatch = RegionAttribute().Match(info);
        region = regionMatch.Success && !string.IsNullOrWhiteSpace(regionMatch.Groups[1].Value)
            ? regionMatch.Groups[1].Value
            : null;
        return true;
    }

    private static bool IsFenceClose(string text, char fenceChar, int minRun)
    {
        CountIndent(text, out var chars, out var columns);
        if (columns >= 4)
        {
            return false;
        }

        var run = 0;
        while (chars + run < text.Length && text[chars + run] == fenceChar)
        {
            run++;
        }

        return run >= Math.Max(3, minRun) && string.IsNullOrWhiteSpace(text[(chars + run)..]);
    }

    private static void CountIndent(string text, out int chars, out int columns)
    {
        columns = 0;
        chars = 0;
        while (chars < text.Length && (text[chars] is ' ' or '\t'))
        {
            columns = text[chars] == '\t' ? columns + (4 - (columns % 4)) : columns + 1;
            chars++;
        }
    }
}
