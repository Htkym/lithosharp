using System.Runtime.CompilerServices;
using System.Text;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using Syntamark.Compilation;

namespace LithoSharp.AgentReady;

[Union]
internal readonly record struct PublicMarkdownBodyResult : IUnion
{
    public PublicMarkdownBodyResult(string body) => Value = body;

    public PublicMarkdownBodyResult(RecordedOutcome outcome) => Value = outcome;

    internal PublicMarkdownBodyResult(PublicMarkdownStatus status, string? body, string? reason) =>
        Value = status == PublicMarkdownStatus.Automatic && body is not null && reason is null
            ? body : new RecordedOutcome(status, body, reason);

    public object? Value { get; }

    internal PublicMarkdownStatus Status => this switch
    {
        string => PublicMarkdownStatus.Automatic,
        RecordedOutcome outcome => outcome.Status,
        null => PublicMarkdownStatus.NotRequested,
    };

    internal string? Body => this switch
    {
        string body => body,
        RecordedOutcome outcome => outcome.Body,
        null => null,
    };

    internal string? Reason => this is RecordedOutcome outcome ? outcome.Reason : null;

    internal bool IsComplete => Status is PublicMarkdownStatus.Automatic or PublicMarkdownStatus.ExplicitReplacement;

    internal sealed record RecordedOutcome(PublicMarkdownStatus Status, string? Body, string? Reason);
}

internal sealed record PublicMarkdownLink(string Target, bool IsImage, string SourceId, MdRawRange SourceSpan);

internal static partial class PublicMarkdownBody
{
    internal const string ImplementationVersion = "1";

    internal static PublicMarkdownBodyResult Convert(MarkdownCompilationResult compilation, MarkdownOptions options,
        DocumentSource? source, Func<PublicMarkdownLink, string?> resolveLink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolveLink);
        cancellationToken.ThrowIfCancellationRequested();
        var analysis = compilation.BodyAnalysis?.Analysis;
        if (analysis is null || !Complete(analysis, options))
            return Unavailable("The authoritative body analysis is unavailable or incomplete.");
        if (source?.FilePath is { Length: > 0 } expectedSource && expectedSource != analysis.SourceId)
            return Unavailable("The source identity does not match the body analysis.");
        if (compilation.Semantics?.Diagnostics.Any(item => item.Severity == SiteDiagnosticSeverity.Error) == true)
            return new(PublicMarkdownStatus.Failed, null, "The body has compilation errors.");
        if (compilation.PublicMarkdownFailures.Count != 0)
            return new(PublicMarkdownStatus.Failed, null, "A public Markdown component provider failed.");
        if (analysis.UnsupportedSyntax!.Count != 0)
            return Unsupported("The body contains unsupported syntax.");
        var original = new MdSourceSnapshot(analysis.SourceId, analysis.SourceVersion!, analysis.RawText);
        if (original.TextHash != analysis.TextHash)
            return Unavailable("The body text does not match its authoritative analysis.");
        MdSourceMap origins;
        if (source?.SourceMap is { } previous)
        {
            if (previous.Output.Text != original.Text)
                return Unavailable("The inclusion source map describes another body.");
            origins = previous.Output.Matches(original) ? previous : Identity(original, previous.Output).Compose([previous]);
        }
        else
            origins = Identity(original, new(original.SourceId, "original/" + original.Version, original.Text));

        var admonitions = Admonitions(analysis, cancellationToken);
        var structural = new List<MdSourceEdit>();
        var providers = new HashSet<MdRawRange>();
        var nodes = new Stack<MdSyntaxNode>();
        nodes.Push(analysis.Root!);
        while (nodes.TryPop(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Kind == MdSyntaxKind.Unknown)
                return Unsupported("The body contains unknown syntax.");
            if (node.Kind is MdSyntaxKind.HtmlInline or MdSyntaxKind.HtmlBlock)
            {
                if (node.RawSpan is not { } span)
                    return Unavailable("An HTML source range is unavailable.");
                var raw = original.Text.Substring(span.Start, span.Length);
                if (!OnlyComments(raw))
                    return Unsupported("Raw HTML has no declared public Markdown alternative.");
                Add(span, string.Create(raw.Length, raw, static (output, input) =>
                {
                    for (var i = 0; i < output.Length; i++)
                        output[i] = input[i] is '\r' or '\n' ? input[i] : ' ';
                }));
                continue;
            }
            if (node.Kind is MdSyntaxKind.Admonition or MdSyntaxKind.Directive)
            {
                if (node.Kind == MdSyntaxKind.Admonition && node.Directive is null && node.RawSpan is { } alertSpan
                    && admonitions.ContainsKey(alertSpan.Start))
                {
                    for (var index = node.Children.Count - 1; index >= 0; index--)
                        nodes.Push(node.Children[index]);
                    continue;
                }
                if (node.RawSpan is not { } span || node.Directive is not { IsComplete: true } directive)
                    return Unavailable("A directive's complete source ranges are unavailable.");
                if (directive.Name == "component")
                {
                    if (!compilation.PublicMarkdownComponents.TryGetValue(span.Start, out var alternative) || alternative is null)
                        return Unsupported("A component has no complete public Markdown provider.");
                    Add(span, alternative);
                    providers.Add(span);
                    continue; // The explicit static component has no separately executed child body.
                }
                if (node.Kind != MdSyntaxKind.Admonition && directive.Name is not ("tabs" or "tab"))
                    return Unsupported("A directive has no declared public Markdown alternative.");
                var attributes = directive.Attributes;
                if (attributes.Any(item => item.Name != "title" && item.Name != "label"))
                    return Unsupported("A directive has attributes without a public Markdown representation.");
                var label = attributes.FirstOrDefault(item => item.Name is "title" or "label")?.Value?.Text;
                if (options.ProfileId == MarkdownOptions.LegacyProfile)
                {
                    if (node.Kind == MdSyntaxKind.Admonition && admonitions.TryGetValue(span.Start, out var legacy))
                        label = legacy.Title == legacy.Kind ? null : legacy.Title;
                    else if (!string.IsNullOrWhiteSpace(original.Text.Substring(directive.NameRawSpan.End,
                        directive.HeaderRawSpan.End - directive.NameRawSpan.End)))
                        return Unsupported("A legacy directive header has no complete public label representation.");
                }
                var heading = directive.Name == "tabs" ? string.Empty
                    : "**" + AgentReadyLlmsFormatting.Heading(directive.Name == "tab" ? label ?? "Tab" : directive.Name)
                        + (directive.Name == "tab" || string.IsNullOrEmpty(label) ? "" : ": " + AgentReadyLlmsFormatting.Heading(label)) + "**\n\n";
                Add(new(span.Start, directive.ContentRawSpan.Start - span.Start), heading);
                Add(new(directive.ContentRawSpan.End, span.End - directive.ContentRawSpan.End), string.Empty);
            }
            for (var index = node.Children.Count - 1; index >= 0; index--)
                nodes.Push(node.Children[index]);
        }

        if (CheckLiteralMarkup(analysis, original, structural, removeComments: true, cancellationToken) is { } literalFailure)
            return literalFailure;
        var current = original;
        if (structural.Count != 0)
        {
            IReadOnlyList<PreservedNode> preservedSyntax = [];
            if (providers.Count != 0)
            {
                var providerEdits = structural.Where(edit => providers.Contains(edit.Target.Span)).ToArray();
                var ordinaryEdits = structural.Where(edit => !providers.Contains(edit.Target.Span)).OrderBy(edit => edit.Target.Span.Start).ToArray();
                if (ordinaryEdits.Length == 0)
                    preservedSyntax = PreservedSyntax(analysis, providerEdits, cancellationToken);
                else
                {
                    if (!TryApply(original, origins, ordinaryEdits, out var ordinary, out _))
                        return Unavailable("The ordinary Markdown transformations overlap.");
                    var ordinaryAnalysis = ordinary.Text == original.Text ? analysis : MarkdownAnalysisAdapter.AnalyzeBody(ordinary.Text, ordinary.SourceId,
                        MarkdownAnalysisAdapter.BodyOptionsFor(options), MarkdownAnalysisAdapter.BodyPartsFor(options, true),
                        ordinary.Version, cancellationToken);
                    if (!Complete(ordinaryAnalysis, options))
                        return Unavailable("The ordinary transformed body's authoritative analysis is unavailable.");
                    List<MdSourceEdit> relocated = [with(capacity: providerEdits.Length)];
                    var ordinaryIndex = 0;
                    var delta = 0;
                    foreach (var edit in providerEdits.OrderBy(edit => edit.Target.Span.Start))
                    {
                        while (ordinaryIndex < ordinaryEdits.Length && ordinaryEdits[ordinaryIndex].Target.Span.End <= edit.Target.Span.Start)
                        {
                            var preceding = ordinaryEdits[ordinaryIndex++];
                            delta = checked(delta + preceding.Replacement.Length - preceding.Target.Span.Length);
                        }
                        relocated.Add(new(new(ordinary, new(checked(edit.Target.Span.Start + delta), edit.Target.Span.Length)),
                            edit.ExpectedText, edit.Replacement));
                    }
                    preservedSyntax = PreservedSyntax(ordinaryAnalysis, relocated, cancellationToken);
                }
            }
            var originalFootnotes = FootnoteMeanings(analysis, origins, cancellationToken);
            var originalReferences = analysis.Links!.Where(link => link.Kind == MdLinkKind.ReferenceUse)
                .Select(link => (Key: ReferenceOrigin(origins, link.RawSpan, cancellationToken), Link: link))
                .Where(item => item.Key is not null).GroupBy(item => item.Key!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Link, StringComparer.Ordinal);
            if (!TryApply(original, origins, structural, out current, out origins))
                return Unavailable("The structural edits overlap or no longer match the body.");
            analysis = current.Text == original.Text ? analysis : MarkdownAnalysisAdapter.AnalyzeBody(current.Text, current.SourceId,
                MarkdownAnalysisAdapter.BodyOptionsFor(options), MarkdownAnalysisAdapter.BodyPartsFor(options, true),
                current.Version, cancellationToken);
            if (!Complete(analysis, options) || analysis.TextHash != current.TextHash)
                return Unavailable("The transformed body's authoritative analysis is unavailable.");
            if (analysis.UnsupportedSyntax!.Count != 0 || analysis.Root!.DescendantsAndSelf(cancellationToken).Any(node =>
                node.Kind is MdSyntaxKind.Unknown or MdSyntaxKind.HtmlInline or MdSyntaxKind.HtmlBlock or MdSyntaxKind.Directive || node.Kind == MdSyntaxKind.Admonition && node.Directive is not null))
                return Unsupported("A supplied alternative is not complete ordinary public Markdown.");
            if (CheckLiteralMarkup(analysis, current, [], removeComments: false, cancellationToken) is { } alternativeFailure)
                return alternativeFailure;
            var transformedSyntax = analysis.Root!.DescendantsAndSelf(cancellationToken)
                .Where(node => node.RawSpan is { Length: > 0 })
                .Select(node => new PreservedNode(node.RawSpan!.Value, Meaning(node))).ToHashSet();
            if (preservedSyntax.Any(node => !transformedSyntax.Contains(node)))
                return Unsupported("A supplied alternative changes surrounding body structure or removes existing syntax.");
            foreach (var (key, meaning) in FootnoteMeanings(analysis, origins, cancellationToken))
                if (originalFootnotes.TryGetValue(key, out var before) && before != meaning)
                    return Unsupported("A supplied alternative changes another footnote's original meaning.");
            foreach (var link in analysis.Links!.Where(link => link.Kind == MdLinkKind.ReferenceUse))
                if (ReferenceOrigin(origins, link.RawSpan, cancellationToken) is { } key
                    && originalReferences.TryGetValue(key, out var before)
                    && (before.Resolution != link.Resolution || before.Target != link.Target))
                    return Unsupported("A supplied alternative changes another reference's original meaning.");
        }

        var edits = new Dictionary<MdRawRange, MdSourceEdit>();
        for (var index = 0; index < analysis.Links!.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var link = analysis.Links[index];
            if (link.Kind == MdLinkKind.ReferenceUse && link.Resolution == MdLinkResolution.UnresolvedReference
                && link.Target is null && link.TargetRawSpan is null)
                continue;
            if (link.Target is null || link.Resolution == MdLinkResolution.UnresolvedReference)
                return Unavailable("A link's destination evidence is inconsistent.");
            var range = link.TargetRawSpan ?? link.RawSpan;
            var mapped = origins.Map(range, cancellationToken);
            if (mapped.Origins.Count != 1 || mapped.Precision is MdMappingPrecision.Unknown or MdMappingPrecision.Partial)
                return Unavailable("A link's original base is unavailable or ambiguous.");
            var origin = mapped.Origins[0];
            var destination = resolveLink(new(link.Target, link.Image, origin.Source.SourceId, origin.Span));
            if (destination is null)
                return Unsupported("A link has no verified public route or asset destination.");
            if (string.Equals(destination, link.Target, StringComparison.Ordinal))
                continue;
            if (!MdLinkEdits.TryCreateDestinationEdit(current, analysis, index, destination,
                out var edit, out var failure, cancellationToken))
                return Unavailable($"A link destination cannot be edited safely ({failure}).");
            if (edits.TryGetValue(edit!.Target.Span, out var existing) && existing.Replacement != edit.Replacement)
                return Unsupported("Shared references request conflicting public destinations.");
            edits[edit.Target.Span] = edit;
        }
        if (!TryApply(current, origins, edits.Values.ToArray(), out var output, out _))
            return Unavailable("The destination edits overlap or no longer match the body.");
        return output.Text;

        void Add(MdRawRange span, string replacement) => structural.Add(new(new(original, span),
            original.Text.Substring(span.Start, span.Length), replacement));
    }
}
