using System.Text.RegularExpressions;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using Syntamark;

namespace LithoSharp.Proofreading;

internal sealed record ProofreadingExclusion(string Reason, SourceSpan? Range);

internal sealed class ProofreadingSegment(ProseSegment segment, SourceSpan piece, SourceSnapshot source, int bodyOffset)
{
    public string Kind => segment.Kind;
    public string Text { get; } = segment.Text.Substring(piece.Start, piece.Length);

    internal ProseMapping Map(SourceSpan local, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (local.End > piece.Length)
            throw new ArgumentOutOfRangeException(nameof(local));
        var mapped = segment.Map(local.Shift(piece.Start));
        var origins = mapped.RawFragments.Select(span => new SourceRange(source, span.Shift(bodyOffset))).ToArray();
        return new(origins, origins.Length == 0 ? MarkdownMappingPrecision.Unknown : mapped.Precision);
    }
}

internal sealed record ProseMapping(IReadOnlyList<SourceRange> Origins, MarkdownMappingPrecision Precision);

/// <summary>An immutable selection tied to the source version and exact source text.</summary>
internal sealed class ProofreadingSelection
{
    internal ProofreadingSelection(SourceSnapshot source, string profileId, string parserVersion, MarkdownParseStatus status,
        bool hasSyntax, MarkdownCoverage? coverage, IReadOnlyList<ProofreadingSegment> segments, IReadOnlyList<ProofreadingExclusion> exclusions)
    {
        Source = source;
        ProfileId = profileId;
        ParserVersion = parserVersion;
        ParseStatus = status;
        HasSyntax = hasSyntax;
        IsComplete = hasSyntax && status == MarkdownParseStatus.Complete
            && coverage is { RawPositions: MarkdownCoverageState.Complete, DecodedMapping: MarkdownCoverageState.Complete }
            && exclusions.All(exclusion => exclusion.Range is not null && exclusion.Reason != "unknown-projection");
        Segments = Array.AsReadOnly(segments.ToArray());
        Exclusions = Array.AsReadOnly(exclusions.ToArray());
    }

    public SourceSnapshot Source { get; }
    public string ProfileId { get; }
    public string ParserVersion { get; }
    public MarkdownParseStatus ParseStatus { get; }
    public bool HasSyntax { get; }
    public bool IsComplete { get; }
    public IReadOnlyList<ProofreadingSegment> Segments { get; }
    public IReadOnlyList<ProofreadingExclusion> Exclusions { get; }

    /// <summary>Previews an explicitly selected code-point range. Decoded entities and ambiguous mappings cannot be edited directly.</summary>
    public ProofreadingEditPreview PreviewReplacement(int segmentIndex, int codePointStart, int codePointLength, string replacement)
    {
        var segment = Segments[segmentIndex];
        var range = new TextCoordinateIndex(segment.Text, normalize: true).ToRaw(codePointStart, codePointLength);
        return new ProofreadingEditPreview(segment.Map(range), replacement);
    }
}

/// <summary>Optional editorial selection using Syntamark syntax and projections; it does not execute a proofreader.</summary>
internal static partial class MarkdownProofreading
{
    /// <summary>Selects headings, paragraphs, table cells and link labels. Code, HTML, math, image labels, destinations, URLs and explicit protected identifiers are excluded.</summary>
    /// <remarks>LithoSharp front matter is separated independently of the Markdown profile. Protected identifiers use exact ordinal decoded text, without guessing C# names.</remarks>
    public static ProofreadingSelection Select(SourceSnapshot source, string profileId = MarkdownOptions.DocumentationProfile,
        IEnumerable<string>? protectedIdentifiers = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        new MarkdownOptions { ProfileId = profileId }.Validate();
        var identifiers = protectedIdentifiers?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (identifiers.Any(identifier => string.IsNullOrWhiteSpace(identifier)
            || !MarkdownDocumentFingerprints.IsValidUnicode(identifier)))
            throw new ArgumentException("Protected identifiers require nonempty, well-formed Unicode.", nameof(protectedIdentifiers));
        cancellationToken.ThrowIfCancellationRequested();
        var header = MarkdownParser.ScanFrontMatter(source.Text, FrontMatterSplitter.HeaderOptions, cancellationToken);
        var excluded = new List<ProofreadingExclusion>();
        var offset = 0;
        if (header.State == MarkdownFrontMatterScanState.Closed && header.Status == MarkdownParseStatus.Complete
            && header.HeaderSpan is { } headerSpan && header.BodySpan is { } bodySpan)
        {
            excluded.Add(new("frontmatter", headerSpan));
            offset = bodySpan.Start;
        }
        else if (header.State == MarkdownFrontMatterScanState.Absent && header.Status == MarkdownParseStatus.Complete
            && header.BodySpan is { } content)
            offset = content.Start;
        else
            return new(source, profileId, header.ParserVersion, header.Status, false, null, [],
                [new("frontmatter-unavailable", header.FailureSpan)]);
        var body = source.Text[offset..];
        var document = MarkdownParser.ParseWithSyntax(body, "lithosharp-proofreading", source.SourceId, source.Version,
            new MarkdownParseOptions(MarkdownInputKind.Body, profileId: profileId), cancellationToken);
        var prose = document.Facts.ExtractProseSegments(cancellationToken: cancellationToken);
        foreach (var omission in prose.Exclusions)
            excluded.Add(new(omission.Reason, omission.RawSpan?.Shift(offset)));
        var segments = new List<ProofreadingSegment>();
        foreach (var original in prose)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var protectedRanges = new List<SourceSpan>();
            foreach (var identifier in identifiers)
            {
                var cursor = 0;
                while ((cursor = original.Text.IndexOf(identifier, cursor, StringComparison.Ordinal)) >= 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Protect(new SourceSpan(cursor, identifier.Length), "protected-identifier");
                    cursor += identifier.Length;
                }
            }
            foreach (Match match in BareUrl().Matches(original.Text))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = match.Value.TrimEnd('.', ',', ';', ':', '!', '?');
                if (Uri.TryCreate(value, UriKind.Absolute, out _))
                    Protect(new SourceSpan(match.Index, value.Length), "bare-url-policy");
            }
            var cursorAfter = 0;
            foreach (var mask in protectedRanges.OrderBy(span => span.Start))
            {
                if (mask.Start > cursorAfter)
                    Piece(cursorAfter, mask.Start);
                cursorAfter = Math.Max(cursorAfter, mask.End);
            }
            Piece(cursorAfter, original.Text.Length);

            void Protect(SourceSpan span, string reason)
            {
                protectedRanges.Add(span);
                foreach (var raw in original.Map(span).RawFragments)
                    excluded.Add(new(reason, raw.Shift(offset)));
            }
            void Piece(int start, int end)
            {
                if (end > start && !original.Text.AsSpan(start, end - start).IsWhiteSpace())
                    segments.Add(new(original, new SourceSpan(start, end - start), source, offset));
            }
        }
        return new(source, profileId, document.Facts.ParserVersion, document.Facts.Status, prose.HasSyntax,
            document.Facts.Coverage, segments, excluded);
    }

    [GeneratedRegex("https?://[A-Za-z0-9:/?#@!$&*+,;=%._~+\\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex BareUrl();
}
