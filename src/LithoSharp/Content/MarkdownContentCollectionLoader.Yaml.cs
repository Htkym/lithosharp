using System.Security.Cryptography;
using System.Text;
using LithoSharp.Diagnostics;
using Syntamark;

namespace LithoSharp.Content;

public sealed partial class MarkdownContentCollectionLoader<TFrontMatter>
{
    private ContentCollection<TFrontMatter, string> CreateCollection(
        IEnumerable<ContentEntry<TFrontMatter, string>> entries) =>
        new(
            _id,
            _inputRoot,
            entries,
            _routeConvention,
            _publicationMapper,
            _layoutId,
            _orderingComparer,
            _declaredDependencies,
            _transformationId,
            _isCacheable)
        {
            StaticSchemaJson = _inputCatalog?.InputProfile == ContentInputProfile.OpenKnowledgeFormat
                ? null : (_frontMatterBinder as IContentFrontMatterSchemaProvider)?.SchemaJson,
        };

    internal static ContentParseResult<LocatedYamlMapping> ParseYaml(
        string yaml,
        string relativePath,
        int yamlStartLine,
        CancellationToken cancellationToken) =>
        ParseYaml(YamlParser.Parse(yaml, TypedYamlOptions, cancellationToken), relativePath, yamlStartLine, cancellationToken);

    internal static ContentParseResult<LocatedYamlMapping> ParseYaml(
        YamlDocument yaml,
        string relativePath,
        int yamlStartLine,
        CancellationToken cancellationToken)
    {
        var parsed = ProjectYamlDocument(yaml, relativePath, yamlStartLine, MarkdownContentDiagnosticIds.InvalidUtf8, cancellationToken);
        if (!parsed.IsSuccess)
            return ContentParseResult<LocatedYamlMapping>.Failure(parsed.Diagnostics);
        if (parsed.Value is not LocatedYamlMapping mapping)
            return ContentParseResult<LocatedYamlMapping>.Failure([
                new SiteDiagnostic(MarkdownContentDiagnosticIds.InvalidFrontMatterRoot,
                    SiteDiagnosticSeverity.Error, "YAML front matter root must be a mapping.",
                    LocatedYamlValue.GetLocation(parsed.Value) ?? new SiteSourceLocation(relativePath, yamlStartLine, 1))]);
        return ContentParseResult<LocatedYamlMapping>.Success(mapping);
    }

    internal static ContentParseResult<object> ParseYamlDocument(
        string yaml,
        string relativePath,
        int yamlStartLine,
        CancellationToken cancellationToken) =>
        ProjectYamlDocument(YamlParser.Parse(yaml, TypedYamlOptions, cancellationToken),
            relativePath, yamlStartLine, MarkdownContentDiagnosticIds.InvalidUtf8, cancellationToken);

    internal static ContentParseResult<object> ParseYamlDocument(
        byte[] yaml,
        string relativePath,
        int yamlStartLine,
        CancellationToken cancellationToken) =>
        ProjectYamlDocument(YamlParser.ParseUtf8(yaml, TypedYamlOptions, cancellationToken),
            relativePath, yamlStartLine, YamlContentDiagnosticIds.InvalidUtf8, cancellationToken);

    private static ContentParseResult<object> ProjectYamlDocument(
        YamlDocument document,
        string relativePath,
        int yamlStartLine,
        string invalidEncodingId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = new Syntamark.Compilation.SourceText(document.RawText);
        var diagnostics = document.Diagnostics.Select(diagnostic => new SiteDiagnostic(
            diagnostic.Reason switch
            {
                "duplicateKey" => MarkdownContentDiagnosticIds.DuplicateKey,
                "alias" => MarkdownContentDiagnosticIds.AliasNotAllowed,
                "invalidKey" or "complexKey" => MarkdownContentDiagnosticIds.InvalidMappingKey,
                _ => diagnostic.Kind switch
                {
                    YamlDiagnosticKind.Unsupported => MarkdownContentDiagnosticIds.UnsupportedYaml,
                    YamlDiagnosticKind.ResourceLimit or YamlDiagnosticKind.Canceled => MarkdownContentDiagnosticIds.YamlResourceLimit,
                    YamlDiagnosticKind.InvalidEncoding => invalidEncodingId,
                    _ => MarkdownContentDiagnosticIds.InvalidYaml,
                },
            },
            SiteDiagnosticSeverity.Error, diagnostic.Message,
            YamlLocation(relativePath, source, diagnostic.RawSpan.Start, diagnostic.RawSpan.Length, yamlStartLine))).ToList();
        if (document.Status != MarkdownParseStatus.Complete || diagnostics.Count != 0)
        {
            if (diagnostics.Count == 0)
                diagnostics.Add(new SiteDiagnostic(MarkdownContentDiagnosticIds.InvalidYaml,
                    SiteDiagnosticSeverity.Error, "YAML analysis is incomplete; unavailable values were not bound.",
                    new SiteSourceLocation(relativePath, yamlStartLine, 1)));
            return ContentParseResult<object>.Failure(diagnostics);
        }
        return document.Root is { } root
            ? ProjectYamlNode(root, relativePath, source, yamlStartLine, cancellationToken)
            : ContentParseResult<object>.Success(new LocatedYamlScalar(null,
                new SiteSourceLocation(relativePath, yamlStartLine, 1)));
    }

    private static ContentParseResult<object> ProjectYamlNode(
        YamlNode node,
        string relativePath,
        Syntamark.Compilation.SourceText source,
        int yamlStartLine,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var location = YamlLocation(relativePath, source, node.RawSpan.Start, node.RawSpan.Length, yamlStartLine);
        if (node.Kind == MarkdownYamlKind.Scalar)
        {
            return ContentParseResult<object>.Success(new LocatedYamlScalar(
                node.ScalarKind == YamlScalarKind.Null ? null : node.Value, location));
        }
        if (node.Kind == MarkdownYamlKind.Sequence)
        {
            var values = new List<object?>();
            foreach (var child in node.Children)
            {
                var item = ProjectYamlNode(child, relativePath, source, yamlStartLine, cancellationToken);
                if (!item.IsSuccess)
                    return item;
                values.Add(item.Value);
            }
            return ContentParseResult<object>.Success(new LocatedYamlSequence(values.AsReadOnly(), location));
        }
        var mapping = new Dictionary<string, object?>(StringComparer.Ordinal);
        var keyLocations = new Dictionary<string, SiteSourceLocation>(StringComparer.Ordinal);
        var valueLocations = new Dictionary<string, SiteSourceLocation>(StringComparer.Ordinal);
        foreach (var entry in node.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keyLocation = YamlLocation(relativePath, source, entry.Key.RawSpan.Start, entry.Key.RawSpan.Length, yamlStartLine);
            if (entry.Key.Kind != MarkdownYamlKind.Scalar || entry.Key.ScalarKind == YamlScalarKind.Null
                || entry.Key.Value is null)
                return ContentParseResult<object>.Failure([
                    new SiteDiagnostic(MarkdownContentDiagnosticIds.InvalidMappingKey,
                        SiteDiagnosticSeverity.Error, "YAML mapping keys must be non-null strings.", keyLocation)]);
            var key = entry.Key.Value.Normalize(NormalizationForm.FormC);
            if (mapping.ContainsKey(key))
                return ContentParseResult<object>.Failure([
                    new SiteDiagnostic(MarkdownContentDiagnosticIds.DuplicateKey, SiteDiagnosticSeverity.Error,
                        $"YAML mapping key '{key}' is duplicated.", keyLocation)]);
            var value = ProjectYamlNode(entry.Value, relativePath, source, yamlStartLine, cancellationToken);
            if (!value.IsSuccess)
                return value;
            mapping.Add(key, value.Value);
            keyLocations.Add(key, keyLocation);
            valueLocations.Add(key, LocatedYamlValue.GetLocation(value.Value) ?? keyLocation);
        }
        return ContentParseResult<object>.Success(new LocatedYamlMapping(mapping, keyLocations, valueLocations, location));
    }

    private static SiteSourceLocation YamlLocation(
        string relativePath,
        Syntamark.Compilation.SourceText source,
        int offset,
        int length,
        int yamlStartLine)
    {
        var position = source.GetLineAndColumn(offset);
        var end = source.GetLineAndColumn(checked(offset + length));
        return new SiteSourceLocation(relativePath, position.Line + yamlStartLine - 1, position.Column,
            end.Line + yamlStartLine - 1, end.Column);
    }

    private static ContentParseResult<ContentEntry<TFrontMatter, string>> Failure(
        string id,
        string message,
        string relativePath,
        int line,
        int column) =>
        ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
            [new SiteDiagnostic(
                id,
                SiteDiagnosticSeverity.Error,
                message,
                new SiteSourceLocation(relativePath, line, column))]);

    private static string NormalizeRelativePath(string root, string path) =>
        Path.GetRelativePath(root, path)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/')
            .Normalize(NormalizationForm.FormC);

    private ContentEntryId EntryId(string relativePath) =>
        _inputCatalog?.GetInput(relativePath).Id ?? new ContentEntryId(relativePath);

    internal static bool IsPartial(string relativePath) => ContentInputPolicy.IsPartial(relativePath);

    internal sealed record MarkdownSourceDocument(string Yaml, string Body, int YamlStartLine)
    {
        public static ContentParseResult<MarkdownSourceDocument> Parse(
            string text,
            string relativePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var split = Compilation.FrontMatterSplitter.TrySplit(text, cancellationToken);
            return split.Status switch
            {
                Compilation.FrontMatterSplitStatus.Ok => ContentParseResult<MarkdownSourceDocument>.Success(
                    new MarkdownSourceDocument(split.Yaml, split.Body, 2)),
                Compilation.FrontMatterSplitStatus.MissingFrontMatter => DocumentFailure(
                    MarkdownContentDiagnosticIds.MissingFrontMatter,
                    "Markdown document must start with YAML front matter.",
                    relativePath,
                    1,
                    1),
                Compilation.FrontMatterSplitStatus.UnterminatedFrontMatter => DocumentFailure(
                    MarkdownContentDiagnosticIds.UnterminatedFrontMatter,
                    "Markdown document has no closing front matter marker.",
                    relativePath,
                    split.FailureLine,
                    1),
                Compilation.FrontMatterSplitStatus.EmptyFrontMatter => DocumentFailure(
                    MarkdownContentDiagnosticIds.EmptyFrontMatter,
                    "YAML front matter must not be empty.",
                    relativePath,
                    2,
                    1),
                _ => ContentParseResult<MarkdownSourceDocument>.Failure(
                    [Compilation.FrontMatterSplitter.IncompleteDiagnostic(split, text, relativePath)]),
            };
        }

        private static ContentParseResult<MarkdownSourceDocument> DocumentFailure(
            string id,
            string message,
            string relativePath,
            int line,
            int column) =>
            ContentParseResult<MarkdownSourceDocument>.Failure(
                [new SiteDiagnostic(
                    id,
                    SiteDiagnosticSeverity.Error,
                    message,
                    new SiteSourceLocation(relativePath, line, column))]);
    }
}
