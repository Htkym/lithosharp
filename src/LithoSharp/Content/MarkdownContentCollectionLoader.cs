using System.Security.Cryptography;
using System.Text;
using LithoSharp.Diagnostics;
using Syntamark;

namespace LithoSharp.Content;

internal static class MarkdownContentDiagnosticIds
{
    public const string MissingFrontMatter = "LSM001";

    public const string UnterminatedFrontMatter = "LSM002";

    public const string EmptyFrontMatter = "LSM003";

    public const string InvalidYaml = "LSM004";

    public const string DuplicateKey = "LSM005";

    public const string AliasNotAllowed = "LSM006";

    public const string InvalidMappingKey = "LSM007";

    public const string InvalidFrontMatterRoot = "LSM008";

    public const string InvalidUtf8 = "LSM009";

    public const string DuplicateEntryId = "LSM010";

    public const string UnsupportedYaml = "LSM014";

    public const string YamlResourceLimit = "LSM015";
}

/// <summary>Reads files in NFC-normalized ordinal relative-path order. Rejects links/reparse points, normalized path collisions, YAML anchors, aliases and duplicate keys.</summary>
/// <remarks>Preserves the body after the front-matter terminator verbatim; SourceFingerprint hashes exact file bytes, including the BOM.</remarks>
public sealed partial class MarkdownContentCollectionLoader<TFrontMatter>
    : IContentCollectionLoader<TFrontMatter, string>
    where TFrontMatter : notnull
{
    internal static readonly YamlParseOptions TypedYamlOptions = new(maxNestingDepth: 64);

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly ContentCollectionId _id;
    private readonly string _inputRoot;
    private readonly IContentFrontMatterBinder<TFrontMatter> _frontMatterBinder;
    private readonly ContentRouteConvention<TFrontMatter, string> _routeConvention;
    private readonly ContentPublicationMapper<TFrontMatter, string> _publicationMapper;
    private readonly ContentLayoutId? _layoutId;
    private readonly IComparer<ContentEntry<TFrontMatter, string>>? _orderingComparer;
    private readonly IReadOnlyList<ContentDependency> _declaredDependencies;
    private readonly ContentTransformationId? _transformationId;
    private readonly bool _isCacheable;
    private readonly StaticContentCatalog? _inputCatalog;

    /// <summary>Loads and checks the same input set and routes declared in a generated Markdown catalog.</summary>
    public static MarkdownContentCollectionLoader<TFrontMatter> FromCatalog(
        StaticContentCatalog catalog, string projectDirectory, ContentPublicationMapper<TFrontMatter, string> publicationMapper,
        IContentFrontMatterBinder<TFrontMatter> frontMatterBinder) =>
        new(catalog, projectDirectory, publicationMapper, frontMatterBinder);

    internal static MarkdownContentCollectionLoader<TFrontMatter> FromCatalog(
        StaticContentCatalog catalog,
        string projectDirectory,
        ContentPublicationMapper<TFrontMatter, string> publicationMapper,
        IContentFrontMatterBinder<TFrontMatter>? frontMatterBinder = null,
        ContentLayoutId? layoutId = null,
        IComparer<ContentEntry<TFrontMatter, string>>? orderingComparer = null,
        IEnumerable<ContentDependency>? declaredDependencies = null,
        ContentTransformationId? transformationId = null,
        bool isCacheable = false)
        => new(catalog, projectDirectory, publicationMapper, frontMatterBinder, layoutId,
            orderingComparer, declaredDependencies, transformationId, isCacheable);

    private MarkdownContentCollectionLoader(
        StaticContentCatalog catalog,
        string projectDirectory,
        ContentPublicationMapper<TFrontMatter, string> publicationMapper,
        IContentFrontMatterBinder<TFrontMatter>? frontMatterBinder = null,
        ContentLayoutId? layoutId = null,
        IComparer<ContentEntry<TFrontMatter, string>>? orderingComparer = null,
        IEnumerable<ContentDependency>? declaredDependencies = null,
        ContentTransformationId? transformationId = null,
        bool isCacheable = false)
        : this((catalog ?? throw new ArgumentNullException(nameof(catalog))).CollectionId,
            CatalogRoot(catalog, projectDirectory), entry => catalog.GetRoute(entry.Id), publicationMapper,
            frontMatterBinder, layoutId, orderingComparer, declaredDependencies, transformationId, isCacheable)
    {
        _inputCatalog = catalog;
    }

    private static string CatalogRoot(StaticContentCatalog catalog, string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        if (catalog.InputRoot.Length == 0)
            throw new ArgumentException("Checked discovery requires a catalog with an explicit InputRoot.", nameof(catalog));
        if (catalog.InputProfile != ContentInputProfile.Markdown)
            throw new ArgumentException("The typed Markdown loader requires the Markdown input profile. OKF reserved and auxiliary inputs require an OKF consumer.", nameof(catalog));
        return Path.GetFullPath(catalog.InputRoot, Path.GetFullPath(projectDirectory));
    }

    internal MarkdownContentCollectionLoader(
        ContentCollectionId id,
        string inputRoot,
        ContentRouteConvention<TFrontMatter, string> routeConvention,
        ContentPublicationMapper<TFrontMatter, string> publicationMapper,
        IContentFrontMatterBinder<TFrontMatter>? frontMatterBinder = null,
        ContentLayoutId? layoutId = null,
        IComparer<ContentEntry<TFrontMatter, string>>? orderingComparer = null,
        IEnumerable<ContentDependency>? declaredDependencies = null,
        ContentTransformationId? transformationId = null,
        bool isCacheable = false)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputRoot);
        ArgumentNullException.ThrowIfNull(routeConvention);
        ArgumentNullException.ThrowIfNull(publicationMapper);
        if (isCacheable && transformationId is null)
        {
            throw new ArgumentException(
                "A cacheable content collection requires a stable transformation identifier.",
                nameof(transformationId));
        }

        _id = id;
        _inputRoot = inputRoot;
        _routeConvention = routeConvention;
        _publicationMapper = publicationMapper;
        _frontMatterBinder = frontMatterBinder ?? new ReflectionContentFrontMatterBinder<TFrontMatter>();
        _layoutId = layoutId;
        _orderingComparer = orderingComparer;
        _declaredDependencies = ContentDependency.Snapshot(declaredDependencies);
        _transformationId = transformationId;
        _isCacheable = isCacheable;
    }

    /// <inheritdoc />
    public async ValueTask<ContentLoadResult<TFrontMatter, string>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var discovery = ContentPath.Discover(_inputRoot, ContentInputProfile.Markdown, cancellationToken);
        var paths = discovery.Files;
        var entries = new List<ContentEntry<TFrontMatter, string>>(paths.Count);
        var diagnostics = new List<SiteDiagnostic>(discovery.Diagnostics);
        if (_inputCatalog is not null)
        {
            diagnostics.AddRange(_inputCatalog.ValidateInputs(paths, cancellationToken));
            if (diagnostics.Any(static diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error))
                return ContentLoadResult<TFrontMatter, string>.Failure(diagnostics);
        }
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await LoadEntryAsync(
                path.FullPath,
                path.RelativePath,
                cancellationToken).ConfigureAwait(false);
            diagnostics.AddRange(result.Diagnostics);
            if (result.IsSuccess)
            {
                entries.Add(result.Value!);
            }
        }

        foreach (var group in entries
            .GroupBy(static entry => entry.Id, EqualityComparer<ContentEntryId>.Default)
            .Where(static group => group.Skip(1).Any()))
        {
            foreach (var entry in group)
            {
                diagnostics.Add(new SiteDiagnostic(
                    MarkdownContentDiagnosticIds.DuplicateEntryId,
                    SiteDiagnosticSeverity.Error,
                    $"Markdown entry identifier '{group.Key.Value}' is duplicated after path normalization.",
                    entry.SourceLocation));
            }
        }

        return diagnostics.Any(static diagnostic =>
            diagnostic.Severity == SiteDiagnosticSeverity.Error)
            ? ContentLoadResult<TFrontMatter, string>.Failure(diagnostics)
            : ContentLoadResult<TFrontMatter, string>.Success(
                CreateCollection(entries),
                diagnostics);
    }

    internal ValueTask<ContentParseResult<ContentEntry<TFrontMatter, string>>> LoadEntryAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return LoadEntryAsync(
            path,
            NormalizeRelativePath(_inputRoot, path),
            cancellationToken);
    }

    private async ValueTask<ContentParseResult<ContentEntry<TFrontMatter, string>>> LoadEntryAsync(
        string path,
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        try
        {
            bytes = await ContentPath.ReadAllBytesAsync(
                _inputRoot,
                path,
                cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            return Failure(
                ContentPath.UnsafePathDiagnosticId,
                exception.Message,
                relativePath,
                line: 1,
                column: 1);
        }
        catch (IOException exception)
        {
            return Failure(
                "LSC0009",
                exception.Message,
                relativePath,
                line: 1,
                column: 1);
        }
        catch (UnauthorizedAccessException exception)
        {
            return Failure(
                "LSC0009",
                exception.Message,
                relativePath,
                line: 1,
                column: 1);
        }
        cancellationToken.ThrowIfCancellationRequested();

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Failure(
                MarkdownContentDiagnosticIds.InvalidUtf8,
                "Markdown source must be valid UTF-8.",
                relativePath,
                line: 1,
                column: 1);
        }

        var documentResult = MarkdownSourceDocument.Parse(
            text,
            relativePath,
            cancellationToken);
        if (!documentResult.IsSuccess)
        {
            return ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
                documentResult.Diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var document = documentResult.Value!;

        var inclusion = await MarkdownCodeInclusion.ResolveAsync(
            text,
            document.Body,
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            Path.GetFullPath(_inputRoot),
            relativePath,
            cancellationToken).ConfigureAwait(false);
        if (inclusion.Diagnostics.Any(static diagnostic =>
                diagnostic.Severity == SiteDiagnosticSeverity.Error))
        {
            return ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
                inclusion.Diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var yamlResult = ParseYaml(
            document.Yaml,
            relativePath,
            document.YamlStartLine,
            cancellationToken);
        if (!yamlResult.IsSuccess)
        {
            return ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
                yamlResult.Diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var bindResult = _frontMatterBinder.Bind(
            ContentValues.FromYaml(yamlResult.Value!),
            new SiteSourceLocation(relativePath, document.YamlStartLine, 1));
        if (!bindResult.IsSuccess)
        {
            return ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
                bindResult.Diagnostics);
        }

        var bodyStartOffset = text.Length - document.Body.Length;
        var bodyStartLine = new Syntamark.Compilation.SourceText(text).GetLineAndColumn(bodyStartOffset).Line;
        var originalAnalysis = Compilation.MarkdownAnalysisAdapter.AnalyzeOriginalBody(
            document.Body, relativePath, cancellationToken);
        var compilerDiagnostics = Compilation.MarkdownAnalysisAdapter.BodyDiagnostics(
            originalAnalysis, relativePath, bodyStartLine, cancellationToken);
        if (compilerDiagnostics.Any(static diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error))
        {
            return ContentParseResult<ContentEntry<TFrontMatter, string>>.Failure(
                [.. bindResult.Diagnostics, .. compilerDiagnostics]);
        }

        var retainedAnalysis = Compilation.MarkdownAnalysisAdapter.RetainForBody(
            originalAnalysis, inclusion.Body, relativePath);
        var bodySource = Compilation.MarkdownSourceMapping.CreateSource(inclusion, relativePath,
            inclusion.Body, bodyStartOffset, bodyStartLine);
        var fingerprint = $"sha256:{Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}";

        var capturedInputs = new[] { new CapturedContentInput(Path.GetFullPath(path), fingerprint[7..]) }
            .Concat(inclusion.Resolved.Select(resolved => new CapturedContentInput(
                Path.GetFullPath(resolved.TargetRelativePath, _inputRoot), resolved.RawHash))).ToArray();
        ContentEntry<TFrontMatter, string> entry;
        if (inclusion.Resolved.Count != 0)
        {
            using var combined = new MemoryStream();
            foreach (var resolved in inclusion.Resolved)
            {
                combined.Write(resolved.TargetBytes);
                combined.WriteByte(0);
            }

            var resolvedHash = Convert.ToHexString(SHA256.HashData(combined.ToArray())).ToLowerInvariant();
            var dependencies = inclusion.Resolved
                .Select(static resolved => ContentDependency.FromFile(resolved.TargetRelativePath))
                .Append(ContentDependency.FromValue("markdown.inclusion", resolvedHash))
                .ToArray();
            entry = new ContentEntry<TFrontMatter, string>(
                EntryId(relativePath),
                relativePath,
                fingerprint,
                bindResult.Value!,
                inclusion.Body,
                new SiteSourceLocation(relativePath, 1, 1))
            {
                DeclaredDependencies = ContentDependency.Snapshot(dependencies),
                FrontMatterValues = yamlResult.Value,
                CapturedInputs = capturedInputs,
                BodyAnalysis = retainedAnalysis,
                BodySource = bodySource,
            };
        }
        else
        {
            entry = new ContentEntry<TFrontMatter, string>(
                EntryId(relativePath),
                relativePath,
                fingerprint,
                bindResult.Value!,
                inclusion.Body,
                new SiteSourceLocation(relativePath, 1, 1))
            {
                CapturedInputs = capturedInputs,
                FrontMatterValues = yamlResult.Value,
                BodyAnalysis = retainedAnalysis,
                BodySource = bodySource,
            };
        }

        return ContentParseResult<ContentEntry<TFrontMatter, string>>.Success(
            entry,
            [.. bindResult.Diagnostics, .. compilerDiagnostics]);
    }
}
