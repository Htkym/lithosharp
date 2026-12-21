using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.OpenKnowledge;
using Syntamark;

namespace LithoSharp.Inspection;

[StaticContentCollection(typeof(DocumentFrontMatter), typeof(string), "inspection-docs")]
internal static partial class InspectionDocs;

[StaticContentCollection(typeof(PostFrontMatter), typeof(string), "inspection-posts")]
internal static partial class InspectionPosts;

internal static class DocumentInspection
{
    /// <summary>Inspects unsaved text without publishing. Without explicit project context, syntax inspection does not establish build-equivalent binding or route resolution.</summary>
    /// <remarks>Does not run MSBuild or a factory on startup or keystrokes.</remarks>
    public static DocumentInfo Inspect(string sourcePath, string text, DocumentInspectionOptions? options = null,
        CancellationToken cancellationToken = default, string scopeId = "lithosharp", string? sourceId = null,
        string? sourceVersion = null, DocumentInfo? previous = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();

        var locator = new TextCoordinateIndex(text);
        var project = options?.Project;
        var input = project?.InputFor(sourcePath);
        var isOkf = input?.InputProfile == ContentInputProfile.OpenKnowledgeFormat;
        var diagnostics = new List<SiteDiagnostic>();
        IReadOnlyDictionary<string, object?> frontMatter = System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>.Empty;
        LocatedYamlMapping? parsedMapping = null;
        YamlDocument? yamlSyntax = null;
        var yamlOffset = 0;
        var bodyOffset = 0;
        var body = text.AsMemory();
        var header = MarkdownParser.ScanFrontMatter(text, FrontMatterSplitter.HeaderOptions, cancellationToken);
        if (header.State == MarkdownFrontMatterScanState.Closed && header.Status == MarkdownParseStatus.Complete
            && header.YamlSpan is { } yaml && header.BodySpan is { } bodySpan && header.ClosingSpan is not null)
        {
            yamlOffset = yaml.Start;
            bodyOffset = bodySpan.Start;
            body = text.AsMemory(bodySpan.Start, bodySpan.Length);
            var yamlText = text.Substring(yaml.Start, yaml.Length);
            yamlSyntax = YamlParser.Parse(yamlText,
                isOkf ? null : MarkdownContentCollectionLoader<DocumentFrontMatter>.TypedYamlOptions, cancellationToken);
            if (isOkf)
            {
                foreach (var diagnostic in yamlSyntax.Diagnostics)
                    diagnostics.Add(new SiteDiagnostic("OKF002", SiteDiagnosticSeverity.Error,
                        diagnostic.Reason + ": " + diagnostic.Message,
                        Locate(locator, sourcePath, diagnostic.RawSpan.Shift(yamlOffset)),
                        diagnostic.Kind switch
                        {
                            YamlDiagnosticKind.Unsupported => OkfDiagnosticCategory.Unsupported.ToString(),
                            YamlDiagnosticKind.ResourceLimit => OkfDiagnosticCategory.ResourceLimit.ToString(),
                            YamlDiagnosticKind.Canceled => OkfDiagnosticCategory.Canceled.ToString(),
                            _ => OkfDiagnosticCategory.Structure.ToString(),
                        }, null));
                if (yamlSyntax is { Status: MarkdownParseStatus.Complete, Root.Kind: MarkdownYamlKind.Mapping })
                {
                    var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var field in yamlSyntax.Root.Entries)
                        if (field.Key is { Kind: MarkdownYamlKind.Scalar, ScalarKind: YamlScalarKind.String, Value: { } key })
                            fields.TryAdd(key, field.Value);
                    frontMatter = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(fields);
                }
            }
            else if (string.IsNullOrWhiteSpace(yamlText))
                diagnostics.Add(new SiteDiagnostic(MarkdownContentDiagnosticIds.EmptyFrontMatter, SiteDiagnosticSeverity.Error,
                    "YAML front matter must not be empty.", new SiteSourceLocation(sourcePath, 2, 1)));
            else
            {
                var parsed = MarkdownContentCollectionLoader<DocumentFrontMatter>.ParseYaml(yamlSyntax,
                    sourcePath, locator.GetLinePosition(yaml.Start).Line, cancellationToken);
                if (parsed.IsSuccess)
                {
                    parsedMapping = parsed.Value;
                    frontMatter = UnwrapMapping(parsed.Value!);
                }
                else
                    diagnostics.AddRange(parsed.Diagnostics);
            }
        }
        else if (header.State == MarkdownFrontMatterScanState.Absent && header.Status == MarkdownParseStatus.Complete
            && header.BodySpan is { } content)
        {
            bodyOffset = content.Start;
            body = text.AsMemory(content.Start, content.Length);
            if (!isOkf)
                diagnostics.Add(new SiteDiagnostic(MarkdownContentDiagnosticIds.MissingFrontMatter, SiteDiagnosticSeverity.Error,
                    "Markdown document must start with YAML front matter.", new SiteSourceLocation(sourcePath, 1, 1)));
        }
        else if (header.State == MarkdownFrontMatterScanState.Unterminated && header.FailureSpan is { } failure && header.FailureLine is > 0)
            diagnostics.Add(new SiteDiagnostic(MarkdownContentDiagnosticIds.UnterminatedFrontMatter, SiteDiagnosticSeverity.Error,
                "Markdown document has no closing front matter marker.", Locate(locator, sourcePath, failure)));
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            body = ReadOnlyMemory<char>.Empty;
            diagnostics.Add(new SiteDiagnostic(MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId, SiteDiagnosticSeverity.Error,
                "Markdown front matter scanning is incomplete; unavailable facts were not validated.",
                header.Diagnostics.FirstOrDefault()?.RawSpan is { } span
                    ? Locate(locator, sourcePath, span) : new SiteSourceLocation(sourcePath)));
        }
        var markdownOptions = options?.EffectiveMarkdown ?? new MarkdownOptions();
        var (bodyLine, bodyColumn) = locator.GetLinePosition(bodyOffset);
        var source = new DocumentSource(sourcePath, bodyOffset) { BodyStartLine = bodyLine, BodyFirstColumnOffset = bodyColumn - 1 };
        var compatibilityAdvisories = options?.EnableCompatibilityAdvisory == true;
        var retained = compatibilityAdvisories ? null : RetainBody(previous, body.Span, bodyOffset, bodyLine, cancellationToken);
        var analysis = retained is null
            ? MarkdownAnalysisAdapter.InspectBody(body.ToString(), sourceId ?? sourcePath, markdownOptions, cancellationToken,
                sourceVersion, scopeId, compatibilityAdvisories)
            : MarkdownParser.Analyze(body, MarkdownAnalysisParts.Headings | MarkdownAnalysisParts.Sections | MarkdownAnalysisParts.Fences,
                scopeId, sourceId ?? sourcePath, sourceVersion, MarkdownAnalysisAdapter.EditorBodyOptionsFor(markdownOptions), cancellationToken);
        if (MarkdownAnalysisAdapter.IncompleteDiagnostic(analysis, sourcePath, bodyLine) is { } incomplete)
        {
            retained = null;
            diagnostics.Add(source.MapDiagnostic(incomplete));
        }
        var facts = retained ?? InspectBody(analysis, locator, sourcePath, bodyOffset, bodyLine,
            compatibilityAdvisories, cancellationToken);
        foreach (var item in facts.Diagnostics)
            diagnostics.Add(source.MapDiagnostic(item));
        if (isOkf && header.Status == MarkdownParseStatus.Complete && header.State is MarkdownFrontMatterScanState.Absent or MarkdownFrontMatterScanState.Closed)
        {
            _ = OkfDocumentValidation.FrontMatter(input!.InputKind, input.InputPath ?? sourcePath,
                header.State == MarkdownFrontMatterScanState.Absent ? MarkdownFrontMatterState.Absent
                    : yamlSyntax?.Root is null && yamlSyntax?.Status == MarkdownParseStatus.Complete
                        ? MarkdownFrontMatterState.Empty : MarkdownFrontMatterState.Parsed,
                yamlSyntax, yamlOffset, header.OpeningSpan, header.YamlSpan, project!.AcquiredAt,
                (id, severity, category, message, span) => diagnostics.Add(new SiteDiagnostic(id, severity, message,
                    span is { } value ? Locate(locator, sourcePath, value) : new SiteSourceLocation(sourcePath),
                    category.ToString(), null)));
            if (input.InputKind == ContentInputKind.Log)
                foreach (var heading in facts.Headings.Where(static heading => heading.RawLevel == 2))
                    if (!OkfDocumentValidation.IsLogDate(heading.Text))
                        diagnostics.Add(new SiteDiagnostic("OKF008", SiteDiagnosticSeverity.Error,
                            "Log date headings must use a valid YYYY-MM-DD date.", heading.Location, OkfDiagnosticCategory.Structure.ToString(), null));
        }
        var semanticDocument = isOkf ? null : CurrentSemanticDocument(project, sourcePath, parsedMapping);
        var componentSchemas = markdownOptions.Components?.Schemas ?? options?.Project?.MarkdownComponents ?? [];
        var components = markdownOptions.ProfileId == MarkdownOptions.DocumentationProfile && body.Span.Contains(":::", StringComparison.Ordinal)
            ? MarkdownComponentRendering.Inspect(analysis, source,
                componentSchemas, cancellationToken, semanticDocument, project?.Semantics)
            : null;
        if (components is not null)
            foreach (var item in components.Diagnostics)
                diagnostics.Add(source.MapDiagnostic(item));
        var staticSchema = isOkf ? null : project?.SchemaFor(sourcePath);
        IReadOnlyList<DocumentSemanticAssessment> semanticAssessments = [];
        if (semanticDocument is not null && project?.Semantics is { } semanticSnapshot
            && project.SemanticRules.TryGetValue(semanticDocument.Key.Collection, out var rules))
        {
            semanticAssessments = rules.Evaluate(semanticDocument, semanticSnapshot);
            diagnostics.AddRange(semanticAssessments.SelectMany(assessment => assessment.Diagnostics));
        }
        var candidates = project is null
            ? (IReadOnlyList<ProjectRouteCandidate>)[]
            : MatchCandidates(project, sourcePath, options?.Version, options?.Locale);
        string? route = options?.Route;
        var status = DocumentProjectStatus.NoContext;
        if (project is not null)
        {
            // Front matter binding uses the same binder as real builds for the
            // built-in schemas only. Custom schemas are never bound here: user
            // constructors, setters, and validators must not run per keystroke.
            if (!isOkf && parsedMapping is not null)
            {
                if (staticSchema is not null)
                {
                    diagnostics.AddRange(staticSchema.Schema.Validate(parsedMapping,
                        new SiteSourceLocation(sourcePath, locator.GetLinePosition(yamlOffset).Line, 1), cancellationToken));
                }
                else if (string.Equals(project.SchemaName, "document", StringComparison.Ordinal))
                {
                    diagnostics.AddRange(InspectionDocs.Binder
                        .Bind(parsedMapping, new SiteSourceLocation(sourcePath, 2, 1)).Diagnostics);
                }
                else if (string.Equals(project.SchemaName, "post", StringComparison.Ordinal))
                {
                    diagnostics.AddRange(InspectionPosts.Binder
                        .Bind(parsedMapping, new SiteSourceLocation(sourcePath, 2, 1)).Diagnostics);
                }
            }

            if (candidates.Count == 1)
            {
                status = DocumentProjectStatus.Resolved;
                route = candidates[0].PublicPath;
            }
            else if (candidates.Count > 1)
            {
                status = DocumentProjectStatus.Ambiguous;
                route = null;
            }
            else if (IsDraft(frontMatter))
            {
                status = DocumentProjectStatus.Draft;
                route = null;
            }
            else
            {
                status = DocumentProjectStatus.Unresolved;
                route = null;
            }
        }

        return new DocumentInfo(
            options?.DocumentId ?? sourcePath,
            sourcePath,
            facts,
            route,
            components?.Components.Select(component => new DocumentComponentInfo(component.Name, Locate(locator, sourcePath, component.Span))).ToArray() ?? [],
            frontMatter,
            options?.Version,
            options?.Locale,
            diagnostics.ToArray(),
            candidates,
            status,
            project?.SchemaName)
        {
            SchemaInspectionScope = isOkf ? "okf-native-metadata" : staticSchema is not null ? "static-schema-build-required" : project is null ? "unknown"
                : project.SchemaName is "document" or "post" ? "built-in-binding" : "build-required",
            FrontMatterSyntax = yamlSyntax,
            FrontMatterStartOffset = yamlOffset,
            StaticSchema = staticSchema,
            MarkdownSyntax = analysis,
            BodyText = body,
            BodyStartOffset = bodyOffset,
            BodyStartLine = bodyLine,
            MarkdownComponents = componentSchemas,
            SemanticAssessments = semanticAssessments,
        };
    }

    private static DocumentBodyInfo? RetainBody(DocumentInfo? previous, ReadOnlySpan<char> body, int bodyOffset, int bodyLine,
        CancellationToken cancellationToken)
    {
        if (previous?.MarkdownSyntax is not { Status: MarkdownParseStatus.Complete, Coverage.RawPositions: MarkdownCoverageState.Complete }
            || previous.BodyStartLine != bodyLine || previous.BodyStartOffset != bodyOffset || previous.BodyText.Length != body.Length
            || previous.Diagnostics.Any(item => item.Id == MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId)
            || body.Contains(":::", StringComparison.Ordinal) || body.Contains("[^", StringComparison.Ordinal))
            return null;
        var before = previous.BodyText.Span;
        var start = before.CommonPrefixLength(body);
        if (start == body.Length)
            return previous.Body;
        for (var index = 0; index < previous.Links.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var link = previous.Links[index];
            if (link.InlineTarget is not { } spans || start < spans.Target.Start || start >= spans.Target.End)
                continue;
            var fragment = link.Url.IndexOf('#');
            if (fragment < 0 || start <= spans.Target.Start + fragment
                || !body[spans.Target.End..].SequenceEqual(before[spans.Target.End..]))
                return null;
            var url = body.Slice(spans.Target.Start, spans.Target.Length).ToString();
            if (!PlainFragment(url.AsSpan(fragment + 1)) || !PlainFragment(link.Url.AsSpan(fragment + 1)))
                return null;
            var links = previous.Links.ToArray();
            links[index] = new DocumentLinkInfo(body.Slice(spans.Link.Start, spans.Link.Length).ToString(), url, link.Title, false,
                link.Location)
            {
                InlineTarget = spans
            };
            return previous.Body with { Links = Array.AsReadOnly(links) };
        }
        return null;

        static bool PlainFragment(ReadOnlySpan<char> fragment)
        {
            foreach (var ch in fragment)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
                    return false;
            return true;
        }
    }

    private static DocumentBodyInfo InspectBody(MarkdownAnalysisResult analysis, TextCoordinateIndex locator, string sourcePath,
        int bodyOffset, int bodyLine, bool compatibilityAdvisories, CancellationToken cancellationToken)
    {
        var headings = MarkdownAnalysisAdapter.InspectionHeadings(analysis, cancellationToken, bodyOffset);
        var links = MarkdownAnalysisAdapter.InspectionLinks(analysis, cancellationToken, bodyOffset);
        var locatedLinks = new List<DocumentLinkInfo>(links.Count);
        var assets = new List<DocumentAssetInfo>();
        var targets = new Dictionary<SourceSpan, SourceSpan>();
        foreach (var paragraph in (analysis.Blocks ?? []).OfType<MarkdownParagraphNode>())
            foreach (var node in paragraph.Inlines.OfType<MarkdownLinkNode>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!node.Image && node.ReferenceLabel is null && node.Url.Contains('#') && node.TargetRawSpan is { } target
                    && target.Start >= node.Span.Start && target.End <= node.Span.End
                    && analysis.RawText.AsSpan(target.Start, target.Length).SequenceEqual(node.Url))
                    targets[node.Span] = target;
            }
        foreach (var link in links)
        {
            var raw = link.Span.Shift(-bodyOffset);
            var location = Locate(locator, sourcePath, link.Span);
            locatedLinks.Add(new(link.RawText, link.Url, link.Title, link.IsImage, location)
            {
                InlineTarget = targets.TryGetValue(raw, out var target) ? (raw, target) : null,
            });
            if (link.IsImage)
                assets.Add(new(link.Url, location));
        }
        return new DocumentBodyInfo(
            DocumentSemantics.TitleOf(headings),
            headings.Select(heading => new DocumentHeadingInfo(heading.Text, heading.Id, heading.RawLevel, heading.OutputLevel,
                Locate(locator, sourcePath, heading.Span))
            { LocalKey = heading.LocalKey }).ToList().AsReadOnly(),
            locatedLinks.AsReadOnly(),
            assets.AsReadOnly(),
            (analysis.Sections ?? []).Select(section => new DocumentSectionInfo(section.LocalKey,
                section.ParentLocalKey, section.HeadingLocalKey, section.SubtreeSpan is { } span
                    ? Locate(locator, sourcePath, span.Shift(bodyOffset)) : null)).ToList().AsReadOnly(),
            LithoLimits.MapDiagnostics(analysis, sourcePath, bodyLine, compatibilityAdvisories, cancellationToken),
            ContentLoader.HasLeadingH1(analysis));
    }

    private static DocumentSemanticDocument? CurrentSemanticDocument(ProjectInspectionSnapshot? project,
        string sourcePath, LocatedYamlMapping? parsedMapping)
    {
        if (project?.Semantics is not { } snapshot)
            return null;
        var path = sourcePath.Replace('\\', '/').Normalize();
        var matches = snapshot.Documents.Where(document => string.Equals(document.SourcePath.Replace('\\', '/').Normalize(),
            path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? DocumentSemanticDocument.FromLocated(matches[0].Key, sourcePath, parsedMapping,
            DocumentSemanticPublication.Unknown, parsedMapping is not null) : null;
    }

    private static IReadOnlyList<ProjectRouteCandidate> MatchCandidates(
        ProjectInspectionSnapshot project, string sourcePath, string? version, string? locale)
    {
        return project.RoutesForSource(sourcePath).Where(candidate =>
            (version is null || string.Equals(candidate.Version, version, StringComparison.Ordinal)) &&
            (locale is null || string.Equals(candidate.Locale, locale, StringComparison.Ordinal))).ToArray();
    }

    private static bool IsDraft(IReadOnlyDictionary<string, object?> frontMatter) =>
        frontMatter.TryGetValue("draft", out var value) &&
        (value is bool draft && draft ||
            value is string text && string.Equals(text, "true", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyDictionary<string, object?> UnwrapMapping(LocatedYamlMapping mapping)
    {
        var result = new Dictionary<string, object?>(mapping.Count, StringComparer.Ordinal);
        foreach (var entry in mapping)
        {
            result[entry.Key] = UnwrapValue(entry.Value);
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(result);
    }

    private static object? UnwrapValue(object? value) => value switch
    {
        LocatedYamlMapping mapping => UnwrapMapping(mapping),
        LocatedYamlSequence sequence => Array.AsReadOnly(sequence.Select(UnwrapValue).ToArray()),
        _ => LocatedYamlValue.Unwrap(value),
    };

    private static SiteSourceLocation Locate(TextCoordinateIndex locator, string sourcePath, SourceSpan span)
    {
        if (span.End <= locator.Text.Length)
        {
            var (line, column) = locator.GetLinePosition(span.Start);
            var (endLine, endColumn) = locator.GetLinePosition(span.End);
            return new SiteSourceLocation(sourcePath, line, column, endLine, endColumn);
        }

        return new SiteSourceLocation(sourcePath);
    }
}
