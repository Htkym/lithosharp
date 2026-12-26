using System.Collections.ObjectModel;
using LithoSharp.Diagnostics;

namespace LithoSharp.Documentation;

/// <summary>The exact source bytes and identity used when reviewing one document.</summary>
internal sealed class DocumentRevision
{
    /// <summary>Captures a SHA-256 fingerprint without reading or changing the document.</summary>
    public DocumentRevision(DocumentKey key, string sourcePath, string contentHash)
    {
        ArgumentNullException.ThrowIfNull(key);
        _ = new Content.ContentCollectionId(key.Collection);
        _ = new Content.ContentEntryId(key.Version);
        _ = new Content.ContentEntryId(key.Id);
        _ = System.Globalization.CultureInfo.GetCultureInfo(key.Locale);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(contentHash);
        if (contentHash.Length != 64 || !contentHash.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("A document revision requires a SHA-256 hash of its exact source bytes.", nameof(contentHash));
        }
        Key = key;
        SourcePath = sourcePath;
        ContentHash = contentHash.ToLowerInvariant();
    }

    public DocumentKey Key { get; }
    public string SourcePath { get; }
    public string ContentHash { get; }
}

/// <summary>An explicit review of a translation against one exact source revision.</summary>
internal sealed class DocumentTranslationReview
{
    /// <summary>Records review completion. Builds never call this operation automatically.</summary>
    public DocumentTranslationReview(DocumentRevision source, DocumentRevision translation)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(translation);
        if (source.Key == translation.Key)
        {
            throw new ArgumentException("A translation must have a distinct document identity.", nameof(translation));
        }
        Source = source;
        Translation = translation;
    }

    public DocumentRevision Source { get; }
    public DocumentRevision Translation { get; }
}

/// <summary>The state of one explicitly declared source/translation relationship.</summary>
internal enum DocumentTranslationReviewState
{
    Current,
    Unreviewed,
    SourceChanged,
    TranslationChanged,
    SourceReassigned,
    SourceMissing,
    TranslationMissing,
    Unavailable
}

/// <summary>A review assessment against a complete or explicitly incomplete input snapshot.</summary>
internal sealed class DocumentTranslationReviewResult
{
    private DocumentTranslationReviewResult(DocumentKey source, DocumentKey translation, DocumentTranslationReviewState state,
        DocumentRevision? sourceRevision, DocumentRevision? translationRevision, DocumentTranslationReview? review)
    {
        Source = source;
        Translation = translation;
        State = state;
        SourceRevision = sourceRevision;
        TranslationRevision = translationRevision;
        SourceOnlyChanged = state == DocumentTranslationReviewState.SourceChanged
            && translationRevision!.ContentHash == review!.Translation.ContentHash;
        if (state != DocumentTranslationReviewState.Current)
        {
            Diagnostic = new("LSDOC203", SiteDiagnosticSeverity.Warning,
                $"Translation review is {state}: {translation}. Source: {source}.",
                translationRevision is null ? null : new SiteSourceLocation(translationRevision.SourcePath),
                "translation-review", sourceRevision is null ? [] : [new SiteSourceLocation(sourceRevision.SourcePath)]);
        }
    }

    public DocumentKey Source { get; }
    public DocumentKey Translation { get; }
    public DocumentTranslationReviewState State { get; }
    public DocumentRevision? SourceRevision { get; }
    public DocumentRevision? TranslationRevision { get; }
    public SiteDiagnostic? Diagnostic { get; }
    internal bool SourceOnlyChanged { get; }

    internal IEnumerable<SiteDiagnostic> Verify(GuidePage original, GuidePage? translated, string targetPath, bool strict)
    {
        var warning = strict ? SiteDiagnosticSeverity.Error : SiteDiagnosticSeverity.Warning;
        if (translated is null)
        {
            yield return Issue("LSTR001", warning, "Missing translation.");
            yield break;
        }
        if (SourceOnlyChanged)
            yield return Issue("LSTR001", warning, "The source changed after review but the translation did not.");

        var sourceHeadings = original.Headings.OrderBy(h => h.Key.Span.Start).ToArray();
        var targetHeadings = translated.Headings.OrderBy(h => h.Key.Span.Start).ToArray();
        var heading = 0;
        while (heading < sourceHeadings.Length && heading < targetHeadings.Length
            && sourceHeadings[heading].Value.Level == targetHeadings[heading].Value.Level)
            heading++;
        if (heading != sourceHeadings.Length || heading != targetHeadings.Length)
            yield return Issue("LSTR002", warning, $"Heading {heading + 1} has a different level or is missing.",
                heading < targetHeadings.Length ? Line(targetHeadings[heading].Key.Span.Start) : null);
        else if (!original.Headings.Values.Where(h => h.Explicit).Select(h => h.Id).ToHashSet(StringComparer.Ordinal)
            .SetEquals(translated.Headings.Values.Where(h => h.Explicit).Select(h => h.Id)))
            yield return Issue("LSTR002", warning, "Explicit heading IDs differ.");

        var expected = original.Document!.Fences;
        var actual = translated.Document!.Fences;
        var index = 0;
        while (index < expected.Count && index < actual.Count && Fence(expected[index].Info) == Fence(actual[index].Info))
            index++;
        if (index != expected.Count || index != actual.Count)
            yield return Issue("LSTR003", SiteDiagnosticSeverity.Error,
                $"Code fence {index + 1} differs in language, verify, file or region, or is missing.",
                index < actual.Count ? Line(actual[index].RawSpan.Start) : null);
        if (!original.Symbols.ToHashSet(StringComparer.Ordinal).SetEquals(translated.Symbols))
            yield return Issue("LSTR004", SiteDiagnosticSeverity.Error, "The sharpdeps.symbols sets differ.");

        int Line(int offset) => translated.Document!.Coordinates.GetLinePosition(offset).Line + translated.FirstLine - 1;

        SiteDiagnostic Issue(string id, SiteDiagnosticSeverity severity, string message, int? line = null) =>
            new(id, severity, message, new SiteSourceLocation(targetPath, line), "translation", [new SiteSourceLocation(original.Path)]);

        static (string Language, bool Verify, string? File, string? Region) Fence(string? info)
        {
            var header = info?.Trim() ?? "";
            var language = header.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var options = CompilerBridge.FenceOption().Matches(header);
            string? Option(string name) => options.FirstOrDefault(m => m.Groups[1].Value == name)?.Groups[2].Value.Trim('"', '\'');
            return (language.ToLowerInvariant(), CompilerBridge.VerifyHeader().IsMatch(header), Option("file") ?? Option("source"), Option("region"));
        }
    }

    /// <summary>Assesses declared relationships without advancing review hashes or executing code.</summary>
    /// <remarks>An incomplete snapshot cannot establish that a document is missing.</remarks>
    public static IReadOnlyList<DocumentTranslationReviewResult> Inspect(
        IEnumerable<DocumentRevision> documents, IReadOnlyDictionary<DocumentKey, DocumentKey> sources,
        IEnumerable<DocumentTranslationReview> reviews, bool isComplete)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(reviews);
        var snapshot = documents.ToDictionary(document => document.Key);
        var recorded = reviews.ToDictionary(review => review.Translation.Key);
        var results = new List<DocumentTranslationReviewResult>();
        foreach (var pair in sources.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal))
        {
            var translation = pair.Key;
            var source = pair.Value;
            snapshot.TryGetValue(source, out var sourceRevision);
            snapshot.TryGetValue(translation, out var translationRevision);
            recorded.TryGetValue(translation, out var review);
            results.Add(InspectPair(source, translation, sourceRevision, translationRevision, review, isComplete));
        }
        return new ReadOnlyCollection<DocumentTranslationReviewResult>(results);
    }

    internal static DocumentTranslationReviewResult InspectPair(DocumentKey source, DocumentKey translation,
        DocumentRevision? sourceRevision, DocumentRevision? translationRevision, DocumentTranslationReview? review, bool isComplete)
    {
        var state = sourceRevision is null || translationRevision is null
            ? !isComplete ? DocumentTranslationReviewState.Unavailable
                : sourceRevision is null ? DocumentTranslationReviewState.SourceMissing : DocumentTranslationReviewState.TranslationMissing
            : review is null ? DocumentTranslationReviewState.Unreviewed
            : review.Source.Key != source ? DocumentTranslationReviewState.SourceReassigned
            : review.Source.ContentHash != sourceRevision.ContentHash ? DocumentTranslationReviewState.SourceChanged
            : review.Translation.ContentHash != translationRevision.ContentHash ? DocumentTranslationReviewState.TranslationChanged
            : DocumentTranslationReviewState.Current;
        return new(source, translation, state, sourceRevision, translationRevision, review);
    }
}
