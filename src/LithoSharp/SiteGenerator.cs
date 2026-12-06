using Syntamark.Compilation;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Xml;
using LithoSharp.Build;
using LithoSharp.Compatibility;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.HtmlParsing;
using LithoSharp.Pages;
using LithoSharp.Publishing;
using LithoSharp.Quality;
using LithoSharp.Routing;
using LithoSharp.Search;
using LithoSharp.Validation;

namespace LithoSharp;

/// <summary>
/// A general-purpose generator that builds a static site from Markdown posts and
/// <see cref="SiteSettings"/>. Text, theme, content validation, and extra pages are
/// swapped in through <see cref="SiteCustomization"/>.
/// </summary>
public sealed partial class SiteGenerator
{
    private readonly IMarkdownCompiler _markdownCompiler = new LithoMarkdownCompiler();

    /// <summary>Creates a generator with the default Markdown compiler.</summary>
    public SiteGenerator()
    {
    }

    /// <summary>Creates a generator with the given Markdown compiler.</summary>
    internal SiteGenerator(IMarkdownCompiler markdownCompiler)
    {
        ArgumentNullException.ThrowIfNull(markdownCompiler);
        _markdownCompiler = markdownCompiler;
    }

    internal string MarkdownCompilerFingerprint => _markdownCompiler.Fingerprint;

    internal IMarkdownCompiler MarkdownCompiler => _markdownCompiler;
    private const string OutputManifestRelativePath = ".lithosharp-output-manifest.json";
    private const int OutputManifestVersion = 1;
    private const int OutputOwnershipStateVersion = 1;
    private static readonly (string FileName, string Sizes)[] PngFaviconAssets =
    [
        ("favicon-16x16.png", "16x16"),
        ("favicon-32x32.png", "32x32"),
        ("favicon-48x48.png", "48x48"),
        ("favicon-64x64.png", "64x64"),
        ("favicon-96x96.png", "96x96"),
        ("favicon-128x128.png", "128x128"),
        ("favicon-180x180.png", "180x180"),
        ("favicon-192x192.png", "192x192"),
        ("favicon-256x256.png", "256x256"),
        ("favicon-512x512.png", "512x512")
    ];
    private static readonly (string FileName, string Sizes)[] ManifestIconAssets =
    [
        ("android-chrome-192x192.png", "192x192"),
        ("android-chrome-512x512.png", "512x512")
    ];
    private static readonly string[] BundledFaviconAssets =
    [
        "favicon.ico",
        "apple-touch-icon.png",
        "android-chrome-192x192.png",
        "android-chrome-512x512.png",
        .. PngFaviconAssets.Select(static asset => asset.FileName)
    ];
    internal static IReadOnlyList<string> BundledFaviconAssetNames => BundledFaviconAssets;
    private static readonly JsonSerializerOptions SearchSerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };
    private static readonly JsonSerializerOptions WebManifestSerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };
    private static readonly JsonSerializerOptions SearchMessageSerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly SearchJsonSerializerContext SearchSerializerContext = new(SearchSerializerOptions);
    private const int SearchIndexMaxLength = 12000;

    [GeneratedRegex("<h1(?<attributes>\\s[^>]*)?>", RegexOptions.Singleline)]
    private static partial Regex BodyHeadingOneOpenRegex();

    [GeneratedRegex("</h1>", RegexOptions.Singleline)]
    private static partial Regex BodyHeadingOneCloseRegex();

    [GeneratedRegex("<h(?<level>[2-3]) id=\"(?<id>[^\"]+)\">(?<text>.*?)</h\\k<level>>", RegexOptions.Singleline)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex("<a(?<before>[^>]*?)\\shref=\"(?<href>[^\"]+)\"(?<after>[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex("<.*?>", RegexOptions.Singleline)]
    private static partial Regex StripTagsRegex();

    [GeneratedRegex("^G-[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AnalyticsMeasurementIdRegex();

    internal sealed record RenderContext(
        SiteSettings Site,
        SiteText Text,
        SiteThemeOptions Theme,
        IReadOnlyList<SiteExtraPage> ExtraPages,
        IReadOnlyList<IntegratedContentPage> ContentPages,
        string FaviconSourceDirectory,
        bool HasFaviconAssets,
        DateTimeOffset BuildTimestamp,
        SiteRouteCatalog Routes)
    {
        /// <summary>Per-build cache so post HTML, TOC, search text, and links share one parse.</summary>
        public CompiledPostBodyCache CompiledBodies { get; init; } = new();

        /// <summary>Build cancellation, honored by post analysis and parse-cache IO.</summary>
        public CancellationToken Cancellation { get; init; }
        internal string EnvironmentName { get; init; } = "Production";
        internal AssetRegistry Assets { get; init; } = AssetRegistry.Empty;
        internal AgentReadyBuildState? AgentReady { get; init; }
        internal IReadOnlyList<LithoSharp.Documentation.DocumentSemanticSnapshot> DocumentSemantics { get; init; } = [];
        internal IReadOnlyList<ScopedSearchProjection> ScopedSearch { get; init; } = [];
        internal System.Collections.Concurrent.ConcurrentDictionary<string, RenderedHtmlOrigins> HtmlOrigins { get; } = new(StringComparer.Ordinal);
        internal BuildHtmlFacts? HtmlFacts { get; init; }
        internal SiteFooterOptions? Footer { get; init; }
        internal DocsSiteTemplate? DocsTemplate { get; init; }
        internal ResolvedSocialImage? CommonSocialImage { get; init; }
        internal IReadOnlyDictionary<string, ResolvedSocialImage> SocialImages { get; init; } = new Dictionary<string, ResolvedSocialImage>();
        internal ResolvedSocialImage? SocialImageFor(string relativeOutputPath) =>
            SocialImages.TryGetValue(relativeOutputPath, out var image) ? image : CommonSocialImage;
        internal System.Collections.Concurrent.ConcurrentDictionary<(string Collection, string? Version, string? Locale), Lazy<TypedDocsSnapshot>> TypedDocsNavigation { get; } = new();
        internal System.Collections.Concurrent.ConcurrentDictionary<SiteTemplateNavigationNode, Lazy<DocsPresentationNode>> DocsPresentationNavigation { get; } = new(ReferenceEqualityComparer.Instance);
    }

    internal sealed record ResolvedSocialImage(string Url, ImageMetadata? Metadata);

    private sealed record PageClaim<TContent>(
        SitePage<TContent> Page,
        string OwnerId,
        SiteSourceLocation? SourceLocation)
        where TContent : notnull;

    private sealed record GeneratedArtifactState(
        string Path,
        string Sha256);

    private sealed record OutputOwnershipState(
        string OutputIdentity,
        IReadOnlyList<GeneratedArtifactState> Artifacts);

    /// <inheritdoc cref="GenerateWithOptionsAsync" />
    /// <remarks>Uses default generation options; omitted customization uses English text.</remarks>
    public Task<SiteGenerationResult> GenerateAsync(
        SiteSettings site,
        IReadOnlyList<MarkdownPost> posts,
        string outputDirectory,
        bool clean,
        SiteCustomization? customization = null,
        CancellationToken cancellationToken = default) =>
        GenerateWithOptionsAsync(
            site,
            posts,
            outputDirectory,
            clean,
            customization,
            new SiteGenerationOptions(),
            cancellationToken);

    /// <summary>Serializes cooperating processes by normalized output identity. Private sidecars, not the public manifest, authorize stale removal. Links and name-surrogate reparse points are rejected.</summary>
    /// <remarks>Uncooperative same-user tree mutation is unsupported because portable handle-relative no-follow traversal is unavailable. With clean=false, preserves timestamps, attributes, Windows owner/group/DACL and Unix mode; Unix ownership, ACLs and extended attributes are not guaranteed. A promoted build remains successful if backup cleanup fails; a trace warning is emitted and the owned backup is retained for a later generation.</remarks>
    public async Task<SiteGenerationResult> GenerateWithOptionsAsync(
        SiteSettings site,
        IReadOnlyList<MarkdownPost> posts,
        string outputDirectory,
        bool clean,
        SiteCustomization? customization,
        SiteGenerationOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(posts);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Markdown);
        options.Markdown.Validate();
        var agentReadyEnabled = customization?.AgentReady.Enabled == true;
        if (_markdownCompiler.Options.Markdown != options.Markdown || _markdownCompiler.Options.RetainAgentReadyFacts != agentReadyEnabled)
        {
            var configured = new SiteGenerator(new LithoMarkdownCompiler(_markdownCompiler.Options with { Markdown = options.Markdown, RetainAgentReadyFacts = agentReadyEnabled }));
            return await configured.GenerateWithOptionsAsync(site, posts, outputDirectory, clean,
                customization, options, cancellationToken).ConfigureAwait(false);
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxDegreeOfParallelism, 1);
        if (options.EnvironmentName is null)
        {
            throw new ArgumentNullException(nameof(options.EnvironmentName));
        }

        if (string.IsNullOrWhiteSpace(options.EnvironmentName))
        {
            throw new ArgumentException(
                "The environment name must not be empty.",
                nameof(options.EnvironmentName));
        }

        if (options.ContentCollections is null)
        {
            throw new ArgumentNullException(nameof(options.ContentCollections));
        }
        var timing = new BuildTimingRecorder(options.CollectTimings);

        if (options.Assets is null)
        {
            throw new ArgumentNullException(nameof(options.Assets));
        }

        ArgumentNullException.ThrowIfNull(options.SocialImages);
        var socialImageSources = new Dictionary<string, ImageSource>(StringComparer.Ordinal);
        foreach (var (path, image) in options.SocialImages)
        {
            ArgumentNullException.ThrowIfNull(image);
            socialImageSources.Add(SiteRoute.NormalizeRelativeOutputPath(path), image);
        }
        var commonSocialImageSource = options.CommonSocialImage;
        ArgumentNullException.ThrowIfNull(options.Redirects);
        var redirectDeclarations = options.Redirects.ToArray();
        if (redirectDeclarations.Any(redirect => redirect is null))
            throw new ArgumentException("Redirects must not contain null entries.", nameof(options.Redirects));
        ValidateCacheNamespaceAdmission(outputDirectory, options);
        var outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var buildCacheRoot = Path.GetFullPath(options.BuildCacheDirectory
            ?? Path.Combine(Path.GetDirectoryName(outputRoot)!, DefaultBuildCacheDirectoryName));
        ValidateCachePathAncestry(outputRoot, options);
        if (ContainsCacheDirectory(outputRoot, buildCacheRoot) || ContainsCacheDirectory(buildCacheRoot, outputRoot)
            || options.PublicDirectory is { } publicInput && ContainsCacheDirectory(Path.GetFullPath(publicInput), buildCacheRoot))
            throw new ArgumentException("The build cache must not overlap output or be inside public input.", nameof(options));
        if (options.PublicDirectory is not null)
        {
            var prospectiveScope = OutputTransaction.CreateProspectiveOwnershipScope(
                Path.GetDirectoryName(outputRoot)!, Path.GetFileName(outputRoot));
            ValidateCachePartitionPublicInput(
                Path.Combine(buildCacheRoot, OutputTransaction.CreateOutputIdentity(prospectiveScope)), options);
        }
        foreach (var asset in options.Assets)
        {
            ArgumentNullException.ThrowIfNull(asset);
            if (ContainsInputDirectory(outputRoot, Path.GetFullPath(Path.Combine(asset.InputRoot, asset.RelativeInputPath.Replace('/', Path.DirectorySeparatorChar)))))
                throw new ArgumentException("Asset input files must be outside the output directory.", nameof(options));
        }
        if (options.Quality?.ExternalLinks is { } external)
        {
            var cachePath = Path.GetFullPath(external.CacheFilePath);
            if (ContainsInputDirectory(outputRoot, cachePath))
                throw new ArgumentException("The external link cache must be outside the site output directory.", nameof(options.Quality));
        }

        customization ??= new SiteCustomization();
        if (options.AssetCacheDirectory is { } assetCacheDirectory)
        {
            var cachePath = Path.GetFullPath(assetCacheDirectory);
            if (ContainsInputDirectory(outputRoot, cachePath))
                throw new ArgumentException("The asset cache must be outside the output directory.", nameof(options));
        }
        if (options.PublicDirectory is { } publicDirectory)
        {
            var publicRoot = Path.GetFullPath(publicDirectory);
            if (ContainsInputDirectory(publicRoot, outputRoot) || ContainsInputDirectory(outputRoot, publicRoot))
                throw new ArgumentException("The public input directory and output directory must not overlap.", nameof(options));
            if (options.AssetCacheDirectory is { } cache && ContainsInputDirectory(publicRoot, Path.GetFullPath(cache)))
                throw new ArgumentException("The asset cache must be outside the public input directory.", nameof(options));
            if (options.Quality?.ExternalLinks is { } links && ContainsInputDirectory(publicRoot, Path.GetFullPath(links.CacheFilePath)))
                throw new ArgumentException("The external link cache must be outside the public input directory.", nameof(options));
        }
        var buildTimestamp = ResolveBuildTimestamp(options.BuildTimestamp);
        ArgumentNullException.ThrowIfNull(options.Extensions);
        ArgumentNullException.ThrowIfNull(options.GeneratedAssets);
        var sourceErrors = posts.SelectMany(post => post.CompilerDiagnostics ?? [])
            .Where(diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error).ToArray();
        if (sourceErrors.Length != 0)
            throw new SiteQualityValidationException(new SiteQualityReport(sourceErrors));
        ArgumentNullException.ThrowIfNull(options.Extensions);
        ArgumentNullException.ThrowIfNull(options.GeneratedAssets);
        options = options with
        {
            Extensions = options.Extensions.ToArray(),
            ContentCollections = options.ContentCollections.ToArray(),
            GeneratedAssets = options.GeneratedAssets.ToArray(),
        };
        var template = customization.Template
            ?? throw new InvalidOperationException("Site customization must specify a template.");
        var pageRouteTable = new SiteRouteTable();
        var unpublishedPages = new List<string>();
        var publishedMarkdownClaims = AdaptPublishedMarkdownPages(
            posts, site.BaseUrl, buildTimestamp, options.EnvironmentName, pageRouteTable, unpublishedPages);
        var publishedExtraPageClaims = FilterPublished(
            AdaptExtraPages(customization.ExtraPages, site.BaseUrl, pageRouteTable), buildTimestamp, options.EnvironmentName);
        var contentPages = AdaptContentCollections(
            options.ContentCollections, site.BaseUrl, buildTimestamp, options.EnvironmentName,
            pageRouteTable, unpublishedPages, cancellationToken).ToList();
        var builtInTemplate = template.GetType() == typeof(DocsSiteTemplate) || template is BlogSiteTemplate;
        RegisterPageRoutes(pageRouteTable, publishedMarkdownClaims, builtInTemplate);
        RegisterPageRoutes(pageRouteTable, publishedExtraPageClaims, builtInTemplate);
        // Keep this actual core catalog for rendering; do not re-run route callbacks.
        // Known errors must stop before an extension can perform SSR or bundling.
        pageRouteTable.ValidateOrThrow();
        bool SourceOriginsRequired() => options.Quality is not null
            && (publishedMarkdownClaims.Any(claim => claim.Page.Content.BodySource is not null)
                || contentPages.Any(static page => page.BodySource is not null));
        await using var sharedHtmlFacts = new BuildHtmlFacts(cancellationToken, qualityRequired: options.Quality is not null,
            rawDemand: options.RawHtmlFactsDemand | (SourceOriginsRequired() ? HtmlRawFactsDemand.Quality : HtmlRawFactsDemand.None));
        var catalogContext = new SiteBuildContext(site, options, outputRoot, buildCacheRoot, buildTimestamp, sharedHtmlFacts) { AgentReadyEnabled = customization.AgentReady.Enabled };
        var (catalogs, preflight) = await InspectGenerationCatalogsAsync(
            catalogContext, pageRouteTable, cancellationToken).ConfigureAwait(false);
        var extensionDiagnostics = preflight.Diagnostics.ToList();
        extensionDiagnostics.AddRange(preflight.DeferredReasons.Where(reason => reason.StartsWith("Extension '", StringComparison.Ordinal)).Select(reason => new SiteDiagnostic(
            "LSPREFLIGHT001", SiteDiagnosticSeverity.Info, reason, null, "Preflight", null)));
        var documentSemantics = new List<LithoSharp.Documentation.DocumentSemanticSnapshot>();
        var scopedSearch = new List<ScopedSearchProjection>();
        for (var extensionIndex = 0; extensionIndex < options.Extensions.Count; extensionIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = options.Extensions[extensionIndex];
            ArgumentNullException.ThrowIfNull(extension);
            var prepareContext = new SiteBuildContext(site, options, outputRoot, buildCacheRoot, buildTimestamp, sharedHtmlFacts) { AgentReadyEnabled = customization.AgentReady.Enabled };
            var contribution = await (catalogs[extensionIndex] is { } catalog
                ? catalog.PrepareAsync(prepareContext, cancellationToken)
                : extension.PrepareAsync(prepareContext, cancellationToken)).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A build extension returned no contribution.");
            ArgumentNullException.ThrowIfNull(contribution.ContentCollections);
            ArgumentNullException.ThrowIfNull(contribution.Assets);
            ArgumentNullException.ThrowIfNull(contribution.Diagnostics);
            ArgumentNullException.ThrowIfNull(contribution.DocumentSemantics);
            documentSemantics.AddRange(contribution.DocumentSemantics);
            ArgumentNullException.ThrowIfNull(contribution.ScopedSearch);
            scopedSearch.AddRange(contribution.ScopedSearch);
            extensionDiagnostics.AddRange(contribution.Diagnostics);
            if (extensionDiagnostics.Any(diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error))
                throw new SiteQualityValidationException(new SiteQualityReport(extensionDiagnostics));
            options = options with
            {
                ContentCollections = [.. options.ContentCollections, .. contribution.ContentCollections],
                GeneratedAssets = [.. options.GeneratedAssets, .. contribution.Assets],
            };
            ValidateContentCollectionIds(options.ContentCollections);
            contentPages.AddRange(AdaptContentCollections(
                contribution.ContentCollections, site.BaseUrl, buildTimestamp, options.EnvironmentName,
                pageRouteTable, unpublishedPages, cancellationToken));
            pageRouteTable.ValidateOrThrow();
        }
        // Match the original global collection ordering, preserving each collection's
        // own page ordering after the batches were admitted at different phases.
        contentPages = contentPages.OrderBy(page => page.CollectionId.Value, StringComparer.Ordinal).ToList();
        // Admit extension-contributed source provenance before freezing the first shared parse plan.
        if (SourceOriginsRequired())
            sharedHtmlFacts.RequireQualityOrigins();
        var assetRegistry = (await AssetRegistry.CreateAsync(options.Assets, options.AssetTransforms,
            options.PublicDirectory, options.AssetCacheDirectory, site.BaseUrl, cancellationToken).ConfigureAwait(false))
            .WithGenerated(options.GeneratedAssets, site.BaseUrl);
        var publishedPosts = publishedMarkdownClaims
            .Select(claim => claim.Page.Content)
            .ToArray();
        var publishedExtraPages = publishedExtraPageClaims
            .Select(claim => claim.Page.Content)
            .ToArray();
        var routes = new SiteRouteCatalog(
            site.BaseUrl,
            publishedMarkdownClaims.Select(claim => claim.Page),
            publishedExtraPageClaims.Select(claim => claim.Page));
        foreach (var page in contentPages)
            routes.Add(page.Route);
        var faviconSource = customization.FaviconSourceDirectory ?? Path.Combine(AppContext.BaseDirectory, "favicon");
        var hasFaviconAssets = BundledFaviconAssets.All(asset => File.Exists(Path.Combine(faviconSource, asset)));
        ResolvedSocialImage ResolveSocialImage(ImageSource image) => new(
            new Uri(new Uri(site.BaseUrl, UriKind.Absolute), image.GetUrl(assetRegistry)).AbsoluteUri,
            image.GetMetadata(assetRegistry));
        var configuration = new RenderContext(
            site,
            customization.Text,
            customization.Theme,
            publishedExtraPages,
            contentPages,
            faviconSource,
            hasFaviconAssets,
            buildTimestamp,
            routes)
        {
            Cancellation = cancellationToken,
            EnvironmentName = options.EnvironmentName,
            Assets = assetRegistry,
            AgentReady = customization.AgentReady.Enabled ? new(customization.AgentReady, customization.GenerateLlmsTxt) : null,
            DocumentSemantics = Array.AsReadOnly(documentSemantics.ToArray()),
            ScopedSearch = Array.AsReadOnly(scopedSearch.ToArray()),
            HtmlFacts = sharedHtmlFacts,
            Footer = customization.Footer,
            DocsTemplate = template as DocsSiteTemplate,
            CommonSocialImage = commonSocialImageSource is null ? null : ResolveSocialImage(commonSocialImageSource),
            SocialImages = socialImageSources.ToDictionary(pair => pair.Key, pair => ResolveSocialImage(pair.Value), StringComparer.Ordinal),
        };
        var collectionNodes = ContentCollectionBuildPlanAdapter.Create(
            contentPages,
            publishedExtraPages,
            site,
            customization.Text,
            customization.Theme,
            buildTimestamp,
            options.EnvironmentName,
            hasFaviconAssets,
            routes);
        var assetNodes = assetRegistry.CreateBuildNodes();
        var componentInputs = CaptureMarkdownComponentInputs(outputRoot, configuration.DocumentSemantics);
        var prospectiveIdentity = OutputTransaction.CreateOutputIdentity(OutputTransaction.CreateProspectiveOwnershipScope(
            Path.GetDirectoryName(outputRoot)!, Path.GetFileName(outputRoot)));
        var agentReadyCache = new SiteBuildCache(buildCacheRoot, prospectiveIdentity);
        if (configuration.AgentReady is not null)
        {
            configuration.CompiledBodies.AttachPersistentCache(agentReadyCache, _markdownCompiler.Fingerprint);
            await PrepareAgentReadyAsync(configuration, publishedPosts, contentPages, options, agentReadyCache,
                collectionNodes, assetNodes, componentInputs.Inputs, template, cancellationToken).ConfigureAwait(false);
        }
        var renderedContentPages = builtInTemplate ? [] : contentPages
            .Select(page => page.Render(
                this,
                configuration,
                options.EnvironmentName,
                assetRegistry,
                cancellationToken))
            .ToArray();
        var collectionFiles = contentPages
            .Select(page => new SiteTemplateFile
            {
                RelativePath = page.Route.RelativeOutputPath,
                Content = page.Content ?? string.Empty,
            })
            .ToArray();

        var docsNavigation = BuildDocsNavigation(publishedPosts);
        var templatePages = BuildTemplatePages(configuration, docsNavigation, renderContent: !builtInTemplate);
        var templateNavigation = BuildTemplateNavigation(configuration, docsNavigation, templatePages);
        var templateContext = new SiteTemplateContext(
            this,
            site,
            publishedPosts,
            customization.Text,
            customization.Theme,
            publishedExtraPages,
            renderedContentPages,
            templatePages,
            templateNavigation,
            configuration,
            assetRegistry,
            options.EnvironmentName);
        var plannedText = builtInTemplate ? CreatePlannedTemplateRenders(templateContext, template) : null;
        var templateResult = builtInTemplate
            ? new SiteTemplateResult(plannedText!.Keys.Select(path => new SiteTemplateFile { RelativePath = path, Content = string.Empty }).ToArray())
            : await template.RenderAsync(templateContext, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Template '{template.GetType().FullName}' returned no result.");
        if (plannedText is not null)
            foreach (var projection in configuration.ScopedSearch)
                plannedText.Add(projection.RelativeOutputPath, _ => BuildScopedSearchIndex(configuration, projection));
        if (configuration.AgentReady is { } agentState)
        {
            var hasSitemap = templateResult.Files.Any(file => file.RelativePath == routes.Sitemap.RelativeOutputPath);
            var robots = AgentReady.AgentReadyRobots.Build(site.BaseUrl, hasSitemap ? routes.AbsoluteUrl(routes.Sitemap) : null, agentState.Options.Robots);
            if (robots is not null)
                agentState.TextArtifacts = agentState.TextArtifacts.Concat([new KeyValuePair<string, string>("robots.txt", robots)])
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (plannedText is not null)
                foreach (var pair in agentState.TextArtifacts)
                    plannedText.Add(pair.Key, _ => pair.Value);
        }
        var artifactRouteTable = new SiteRouteTable();
        artifactRouteTable.ReserveOutputPath(
            OutputManifestRelativePath,
            "manifest:output");
        foreach (var asset in assetRegistry.RegisteredRoutes)
        {
            artifactRouteTable.Register(asset.Route, $"asset:{asset.Asset.Id}");
        }
        foreach (var projection in configuration.ScopedSearch)
            artifactRouteTable.Register(SiteRoute.ForFile(projection.RelativeOutputPath, site.BaseUrl), projection.NodeId.Value);
        var commonArtifacts = GetCommonArtifactRoutes(
            configuration,
            customization.GenerateLlmsTxt);
        var builtInTemplateOwners = builtInTemplate
            ? BuiltInSiteTemplateBuildPlanAdapter.CreateTemplateOwnerMap(
                template,
                publishedPosts,
                publishedExtraPages,
                routes)
            : null;
        var builtInCommonOwners = builtInTemplate
            ? BuiltInSiteTemplateBuildPlanAdapter.CreateCommonOwnerMap(routes)
            : null;
        RegisterCommonRoutes(
            artifactRouteTable,
            commonArtifacts,
            route => builtInTemplate
                ? builtInCommonOwners![route.RelativeOutputPath].Value
                : LegacySiteTemplateBuildPlanAdapter.CommonNodeId.Value);
        var templateFiles = RegisterTemplateRoutes(
            artifactRouteTable,
            routes,
            templateResult.Files,
            commonArtifacts,
            rejectCommonArtifactConflict: !builtInTemplate,
            route => builtInTemplate
                ? builtInTemplateOwners![route.RelativeOutputPath].Value
                : LegacySiteTemplateBuildPlanAdapter.TemplateNodeId.Value);
        var normalizedCollectionFiles = RegisterCollectionRoutes(
            artifactRouteTable,
            collectionFiles,
            contentPages);
        if (configuration.AgentReady is { } agentRoutes)
            foreach (var path in agentRoutes.TextArtifacts.Keys)
                artifactRouteTable.Register(SiteRoute.ForFile(EscapeOutputPath(path), site.BaseUrl), "agent-ready:" + path);
        var redirectOutputs = PrepareRedirects(redirectDeclarations, site.BaseUrl, artifactRouteTable,
            templateFiles.Select(file => file.RelativePath).Concat(normalizedCollectionFiles.Select(file => file.RelativePath))
                .Concat(commonArtifacts.Select(route => route.RelativeOutputPath)).Concat(assetRegistry.Files.Select(file => file.RelativePath))
                .Concat(configuration.ScopedSearch.Select(static projection => projection.RelativeOutputPath)));
        var basePlan = builtInTemplate
            ? BuiltInSiteTemplateBuildPlanAdapter.Create(
                template,
                site,
                customization.Text,
                customization.Theme,
                publishedPosts,
                publishedExtraPages,
                contentPages,
                routes,
                templateFiles,
                buildTimestamp,
                faviconSource,
                hasFaviconAssets,
                customization.GenerateLlmsTxt)
            : LegacySiteTemplateBuildPlanAdapter.Create(
                template,
                site,
                customization.Text,
                customization.Theme,
                publishedPosts,
                publishedExtraPages,
                contentPages,
                routes,
                templateFiles,
                commonArtifacts,
                buildTimestamp,
                options.EnvironmentName,
                faviconSource,
                hasFaviconAssets,
                customization.GenerateLlmsTxt);
        var contentOwnersWithAssetDependencies = new HashSet<string>(StringComparer.Ordinal);
        if (assetNodes.Count != 0)
        {
            foreach (var page in contentPages)
            {
                if (page.DeclaredDependencies.Any(dependency => dependency.Kind == ContentDependencyKind.Asset))
                    contentOwnersWithAssetDependencies.Add(page.OwnerId);
            }
        }
        IEnumerable<BuildNode> allNodes = assetNodes.Count == 0
            ? basePlan.Nodes.Concat(collectionNodes)
            : basePlan.Nodes.Select(node => node.Id.Equals(LegacySiteTemplateBuildPlanAdapter.TemplateNodeId)
                    ? new BuildNode(node.Id, node.Inputs, node.Dependencies.Concat(assetNodes.Select(static item => item.Id)), node.Artifacts)
                    : node)
                .Concat(collectionNodes.Select(node => node.Id.Value.StartsWith("page:collection:", StringComparison.Ordinal)
                    && !contentOwnersWithAssetDependencies.Contains(node.Id.Value)
                    ? new BuildNode(node.Id, node.Inputs, node.Dependencies.Concat(assetNodes.Select(static item => item.Id)), node.Artifacts)
                    : node))
                .Concat(assetNodes);
        allNodes = allNodes.Concat(CreateScopedSearchNodes(configuration));
        if (configuration.AgentReady is { } agentNodes)
            allNodes = allNodes.Concat(CreateAgentReadyNodes(agentNodes));
        if (redirectOutputs.Count != 0)
        {
            var redirectPlan = SiteBuildPlan.Create(allNodes);
            allNodes = redirectPlan.Nodes.Concat(CreateRedirectNodes(redirectOutputs, site.BaseUrl, redirectPlan));
        }
        // Aggregate search reads rendered collection bodies, so execution must finish those pages first.
        string? docsTemplateJson = null;
        string? docsHeaderTextJson = null;
        var postOrigins = publishedPosts.ToDictionary(post => routes.Post(post).RelativeOutputPath,
            post => MarkdownOriginIdentity(post.BodySource), StringComparer.Ordinal);
        var assetNodeIds = assetNodes.Select(static node => node.Id).ToHashSet();
        var buildPlan = SiteBuildPlan.Create(allNodes.Select(node =>
        {
            IEnumerable<BuildInput> inputs = node.Inputs;
            if (configuration.AgentReady is { } agentInputs)
            {
                inputs = inputs.Append(BuildInput.FromConfiguration("agent-ready.site", agentInputs.GlobalIdentity));
                foreach (var artifact in node.Artifacts)
                    if (agentInputs.ByPath.TryGetValue(artifact.RelativeOutputPath, out var page))
                        inputs = inputs.Append(BuildInput.FromConfiguration("agent-ready.head:" + artifact.RelativeOutputPath, page.OutputIdentity));
                if (node.Artifacts.Any(artifact => artifact.RelativeOutputPath == routes.Llms.RelativeOutputPath))
                    inputs = inputs.Append(BuildInput.FromConfiguration("agent-ready.llms", ComputeTextContentSha256(AgentReadyLlms(configuration))));
            }
            IEnumerable<BuildNodeId> dependencies = node.Id.Value == "index:search" ? node.Dependencies.Concat(contentPages
                .Where(page => page.IsIncludedIn(GeneratedPageDerivedSurfaces.Search)).Select(page => new BuildNodeId(page.OwnerId))) : node.Dependencies;
            if (!assetNodeIds.Contains(node.Id))
            {
                inputs = inputs.Concat(componentInputs.Inputs);
                dependencies = dependencies.Concat(componentInputs.Assets);
            }
            if (node.Artifacts.Any(artifact => artifact.RelativeOutputPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || artifact.RelativeOutputPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var artifact in node.Artifacts.Where(artifact => artifact.RelativeOutputPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || artifact.RelativeOutputPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)))
                {
                    if (configuration.DocsTemplate?.NavigationRenderer is { } navigationRenderer)
                    {
                        var contentPage = contentPages.FirstOrDefault(page => page.Route.RelativeOutputPath == artifact.RelativeOutputPath);
                        var navigationUrl = artifact.RelativeOutputPath == routes.NotFound.RelativeOutputPath ? null
                            : contentPage?.Route.PublicPath ?? routes.PublicPath(routes.File(artifact.RelativeOutputPath));
                        inputs = inputs.Append(BuildInput.FromConfiguration("template.navigation:" + artifact.RelativeOutputPath,
                            navigationRenderer(navigationUrl, contentPage?.Metadata.Language ?? configuration.Site.Language).ToHtmlString()));
                    }
                    if (configuration.DocsTemplate?.HeaderContentRenderer is { } headerRenderer)
                    {
                        var contentPage = contentPages.FirstOrDefault(page => page.Route.RelativeOutputPath == artifact.RelativeOutputPath);
                        var headerUrl = artifact.RelativeOutputPath == routes.NotFound.RelativeOutputPath ? null
                            : contentPage?.Route.PublicPath ?? routes.PublicPath(routes.File(artifact.RelativeOutputPath));
                        var header = headerRenderer(headerUrl, contentPage?.Metadata.Language ?? configuration.Site.Language);
                        inputs = inputs.Append(BuildInput.FromConfiguration("template.header:" + artifact.RelativeOutputPath,
                            JsonSerializer.Serialize(new { Navigation = header.Navigation?.ToHtmlString(), Actions = header.Actions?.ToHtmlString() })));
                    }
                    if (postOrigins.TryGetValue(artifact.RelativeOutputPath, out var originIdentity))
                        inputs = inputs.Append(BuildInput.FromConfiguration("markdown.origins:" + artifact.RelativeOutputPath, originIdentity));
                    inputs = inputs.Append(BuildInput.FromConfiguration("assets.socialImage:" + artifact.RelativeOutputPath,
                        JsonSerializer.Serialize(configuration.SocialImageFor(artifact.RelativeOutputPath))));
                }
                inputs = inputs.Append(BuildInput.FromConfiguration("customization.footer", JsonSerializer.Serialize(customization.Footer)))
                    .Append(BuildInput.FromConfiguration("template.docs", docsTemplateJson ??= JsonSerializer.Serialize(configuration.DocsTemplate)));
                if (configuration.DocsTemplate?.EnableHeaderSearch == true)
                    inputs = inputs.Append(BuildInput.FromConfiguration("text.docsHeader", docsHeaderTextJson ??= JsonSerializer.Serialize(customization.Text)));
                if (node.Id.Value == "page:index" && configuration.DocsTemplate?.ShowTopicCards == true)
                    inputs = inputs.Append(BuildInput.FromCollection("docs.topicSummaries",
                        JsonSerializer.Serialize(publishedPosts.Select(post => post.FrontMatter.Summary))));
            }
            return new BuildNode(node.Id, inputs, dependencies, node.Artifacts);
        }));
        var ownedArtifactPaths = buildPlan.Artifacts
            .Select(static artifact => artifact.RelativeOutputPath)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var currentOwnedPaths = ownedArtifactPaths
            .Append(OutputManifestRelativePath)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var pageRoutes = contentPages.Select(page => page.Route).Concat(redirectOutputs.Select(redirect => redirect.Source))
            .ToDictionary(route => route.RelativeOutputPath, StringComparer.Ordinal);
        var artifactRoutes = buildPlan.Artifacts.ToDictionary(artifact => artifact.RelativeOutputPath, artifact =>
            pageRoutes.TryGetValue(artifact.RelativeOutputPath, out var pageRoute) ? pageRoute
            : routes.TryGetFile(artifact.RelativeOutputPath, out var knownRoute) ? knownRoute
            : SiteRoute.ForFile(EscapeOutputPath(artifact.RelativeOutputPath), site.BaseUrl), StringComparer.Ordinal);

        var outputScope = options.OutputScope.Select(SiteRoute.NormalizeRelativeOutputPath).ToArray();
        var qualityPlan = buildPlan;
        if (outputScope.Length > 0 && (clean || !Directory.Exists(outputRoot)))
            throw new ArgumentException("A subset build requires an existing full output and clean=false.", nameof(options));
        bool InScope(string path) => outputScope.Length == 0 || outputScope.Any(prefix => path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal));
        if (outputScope.Length > 0)
        {
            if (!builtInTemplate)
                throw new ArgumentException("Subset builds require a built-in template.", nameof(options));
            buildPlan = SiteBuildPlan.Create(buildPlan.Nodes.Select(node => new BuildNode(node.Id, node.Inputs, node.Dependencies,
                node.Artifacts.Where(artifact => InScope(artifact.RelativeOutputPath) || node.Id.Value.StartsWith("asset:", StringComparison.Ordinal)))));
            ownedArtifactPaths = buildPlan.Artifacts.Select(artifact => artifact.RelativeOutputPath).Order(StringComparer.Ordinal).ToArray();
            currentOwnedPaths = ownedArtifactPaths.Append(OutputManifestRelativePath).ToArray();
        }
        timing.MarkPlan();
        var outputTransaction = await OutputTransaction.CreateAsync(
                outputRoot,
                preserveExisting: !clean,
                cancellationToken,
                deferExistingCopy: builtInTemplate && !clean,
                cacheOptions: options)
            .ConfigureAwait(false);
        timing.MarkTransaction();
        using var htmlFactsCache = (options.Quality is not null || configuration.AgentReady is not null) && options.HtmlFactsCacheEnabled
            ? new SiteHtmlFactsCache(Path.Combine(buildCacheRoot, outputTransaction.OutputIdentity),
                options.Quality is not null ? sharedHtmlFacts : null) : null;
        var generatedInStaging = new List<string>();
        var modifiedInStaging = new List<string>();
        BuildExecutionResult? execution = null;
        IReadOnlyList<string> staleRemovedArtifacts = [];
        var qualityReport = new SiteQualityReport();
        (int DirectParseCount, int CacheParseCount, int CacheHitCount) agentReadyValidationFacts = default;
        IReadOnlyList<SiteDiagnostic> compilerWarnings = [];
        var committed = false;
        var inspectedQualityOutput = new Dictionary<string, CachedBuildArtifact>(StringComparer.Ordinal);
        async Task VerifyQualityOutputAsync(string root)
        {
            foreach (var artifact in inspectedQualityOutput.Values)
                await VerifyQualityTextAsync(root, artifact, cancellationToken).ConfigureAwait(false);
        }
        try
        {
            if (outputScope.Length > 0)
                await ValidateAgentReadyScopeAsync(qualityPlan, configuration.AgentReady, InScope, agentReadyCache,
                    outputTransaction, cancellationToken).ConfigureAwait(false);
            if (builtInTemplate)
            {
                execution = await ExecuteBuildAsync(buildPlan, configuration, templateContext, plannedText!, contentPages,
                    assetRegistry, redirectOutputs.Select(redirect => redirect.File).ToArray(), outputTransaction,
                    buildCacheRoot, clean, options.MaxDegreeOfParallelism, outputScope.Length > 0, timing, cancellationToken).ConfigureAwait(false);
                if (!execution.PublishedOutputRetained)
                {
                    generatedInStaging.AddRange(ownedArtifactPaths.Select(path => SafeCombine(outputTransaction.StagingRoot, path)));
                    modifiedInStaging.AddRange(execution.Nodes
                        .Where(static node => !node.CacheHit)
                        .SelectMany(static node => node.OwnedArtifacts)
                        .Select(path => SafeCombine(outputTransaction.StagingRoot, path)));
                }
            }
            else
            {
                foreach (var file in templateFiles)
                {
                    await WriteTextAsync(
                            outputTransaction.StagingRoot,
                            file.RelativePath,
                            file.Content,
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var file in normalizedCollectionFiles)
                {
                    await WriteTextAsync(
                            outputTransaction.StagingRoot,
                            file.RelativePath,
                            file.Content,
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                foreach (var projection in configuration.ScopedSearch)
                    await WriteTextAsync(outputTransaction.StagingRoot, projection.RelativeOutputPath,
                        BuildScopedSearchIndex(configuration, projection), generatedInStaging, cancellationToken).ConfigureAwait(false);

                foreach (var redirect in redirectOutputs)
                    await WriteTextAsync(outputTransaction.StagingRoot, redirect.File.RelativePath, redirect.File.Content,
                        generatedInStaging, cancellationToken).ConfigureAwait(false);

                foreach (var file in assetRegistry.Files)
                {
                    await WriteBinaryAssetAsync(
                            outputTransaction.StagingRoot,
                            file.RelativePath,
                            file.Bytes,
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                if (configuration.HasFaviconAssets)
                {
                    await WriteBundledFaviconAssetsAsync(
                            outputTransaction.StagingRoot,
                            configuration,
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                    await WriteTextAsync(
                            outputTransaction.StagingRoot,
                            routes.WebManifest.RelativeOutputPath,
                            BuildWebManifest(configuration),
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                if (customization.GenerateLlmsTxt)
                {
                    await WriteTextAsync(
                            outputTransaction.StagingRoot,
                            routes.Llms.RelativeOutputPath,
                            BuildLlmsTxt(configuration, publishedPosts, contentPages),
                            generatedInStaging,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                if (configuration.AgentReady is { } agentFiles)
                    foreach (var pair in agentFiles.TextArtifacts)
                        await WriteTextAsync(outputTransaction.StagingRoot, pair.Key, pair.Value, generatedInStaging, cancellationToken).ConfigureAwait(false);
                modifiedInStaging.AddRange(generatedInStaging);
            }

            // Reader diagnostics belong to the original, untrimmed source snapshot.
            // Otherwise reuse the final body's compilation, including on no-op builds
            // after its persistent cache is attached. Never merge these snapshots.
            compilerWarnings = publishedPosts
                .SelectMany(post => post.CompilerDiagnostics ?? configuration.CompiledBodies.GetExistingDiagnostics(post)
                    ?? CompilePostBody(configuration, post).Diagnostics)
                .Concat(contentPages.SelectMany(page => page.MarkdownDiagnostics ?? []))
                .ToArray();

            staleRemovedArtifacts = await outputTransaction.RemoveStaleOwnedFilesAsync(
                    currentOwnedPaths, cancellationToken, InScope)
                .ConfigureAwait(false);

            if (options.Quality is { } qualityOptions)
            {
                await sharedHtmlFacts.BeginQualityAsync().ConfigureAwait(false);
                var textPaths = templateFiles.Concat(normalizedCollectionFiles).Concat(redirectOutputs.Select(redirect => redirect.File))
                    .Select(file => file.RelativePath).Concat(qualityPlan.Artifacts
                        .Where(artifact => artifact.RelativeOutputPath.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
                            || artifact.RelativeOutputPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                            || artifact.RelativeOutputPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                        .Select(artifact => artifact.RelativeOutputPath))
                    .Distinct(StringComparer.Ordinal).ToArray();
                string ValidationRootFor(string path) => execution?.PublishedOutputRetained == true
                    ? outputRoot
                    : outputTransaction.StagingRoot;
                var referenceIdentities = new Dictionary<string, HtmlPageIdentity>(StringComparer.Ordinal);
                foreach (var claim in publishedMarkdownClaims)
                    referenceIdentities.Add(claim.Page.Route.RelativeOutputPath, new(claim.Page.Route.RelativeOutputPath,
                        claim.Page.Route.PublicPath, claim.Page.Id.Value, claim.Page.Metadata.Document));
                foreach (var claim in publishedExtraPageClaims)
                    referenceIdentities.Add(claim.Page.Route.RelativeOutputPath, new(claim.Page.Route.RelativeOutputPath,
                        claim.Page.Route.PublicPath, claim.Page.Id.Value, claim.Page.Metadata.Document));
                foreach (var page in contentPages)
                    referenceIdentities.Add(page.Route.RelativeOutputPath, new(page.Route.RelativeOutputPath,
                        page.Route.PublicPath, page.PageId.Value, page.Metadata.Document));
                qualityReport = await SiteQualityValidator.ValidateAsync(site.BaseUrl, textPaths,
                    (path, token) => ReadQualityTextAsync(ValidationRootFor(path), path, inspectedQualityOutput, token), artifactRoutes,
                    assetRegistry.Files.Select(file => file.RelativePath).ToHashSet(StringComparer.Ordinal),
                    redirectOutputs.ToDictionary(redirect => redirect.Source.RelativeOutputPath, redirect => redirect.Target, StringComparer.Ordinal),
                    qualityOptions, cancellationToken, assetRegistry.CreateBuildNodes(), htmlFactsCache, sharedHtmlFacts,
                    referenceIdentities).ConfigureAwait(false);
                qualityReport = MapQualityOrigins(qualityReport, configuration, publishedPosts, contentPages,
                    templateFiles, inspectedQualityOutput);
            }

            if (configuration.AgentReady is { } agentValidation)
            {
                var validationRoot = execution?.PublishedOutputRetained == true ? outputRoot : outputTransaction.StagingRoot;
                var existingArtifacts = artifactRoutes.Where(pair => File.Exists(SafeCombine(validationRoot, pair.Key)))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                foreach (var pair in agentValidation.TextArtifacts.Where(pair => outputScope.Length == 0 || InScope(pair.Key)))
                {
                    var actual = await ReadQualityTextAsync(validationRoot, pair.Key, inspectedQualityOutput, cancellationToken, strictUtf8: true).ConfigureAwait(false);
                    if (!string.Equals(actual, pair.Value, StringComparison.Ordinal) || inspectedQualityOutput[pair.Key].Sha256 != ComputeTextContentSha256(pair.Value))
                        throw new SiteQualityValidationException(new SiteQualityReport([new SiteDiagnostic("LSQ014",
                            SiteDiagnosticSeverity.Error, "The public artifact bytes do not match the complete Agent Ready plan.", new(pair.Key), "AgentReady", null)]));
                }
                if (agentValidation.GenerateLlms)
                {
                    var actual = await ReadQualityTextAsync(validationRoot, routes.Llms.RelativeOutputPath, inspectedQualityOutput, cancellationToken, strictUtf8: true).ConfigureAwait(false);
                    if (!string.Equals(actual, AgentReadyLlms(configuration), StringComparison.Ordinal) || inspectedQualityOutput[routes.Llms.RelativeOutputPath].Sha256 != ComputeTextContentSha256(AgentReadyLlms(configuration)))
                        throw new SiteQualityValidationException(new SiteQualityReport([new SiteDiagnostic("LSQ014",
                            SiteDiagnosticSeverity.Error, "The emitted llms.txt does not match the complete Agent Ready index.", new(routes.Llms.RelativeOutputPath), "AgentReady", null)]));
                }
                var expected = agentValidation.Pages.Where(page => outputScope.Length == 0 || InScope(page.Html.RelativeOutputPath))
                    .Select(page => new AgentReadyArtifactExpectation(page.Html, page.Head, agentValidation.Options.StructuredData,
                        page.Markdown, page.Head.LlmsUrl is null ? null : routes.Llms)).ToArray();
                var validationCacheParses = htmlFactsCache?.ParseCount ?? 0;
                var validationCacheHits = htmlFactsCache?.HitCount ?? 0;
                var integrity = await AgentReadyArtifactValidator.ValidateAsync(expected, existingArtifacts,
                    (path, token) => ReadQualityTextAsync(validationRoot, path, inspectedQualityOutput, token), cancellationToken,
                    getFacts: options.Quality is null && htmlFactsCache is not null ? htmlFactsCache.GetAsync : null,
                    validateJson: options.Quality is not null,
                    onDirectParse: () => agentReadyValidationFacts.DirectParseCount++).ConfigureAwait(false);
                agentReadyValidationFacts.CacheParseCount = (htmlFactsCache?.ParseCount ?? 0) - validationCacheParses;
                agentReadyValidationFacts.CacheHitCount = (htmlFactsCache?.HitCount ?? 0) - validationCacheHits;
                if (agentValidation.TextArtifacts.TryGetValue("robots.txt", out var robots))
                    integrity = integrity.Concat(AgentReadyArtifactValidator.ValidateRobots(site.BaseUrl, robots, existingArtifacts)).ToArray();
                // Artifact/discovery/robots integrity is mandatory. JSON-LD quality follows the existing opt-in threshold.
                var mandatory = integrity.Where(item => item.Id != "LSQ013").ToArray();
                if (mandatory.Any(item => item.Severity == SiteDiagnosticSeverity.Error))
                    throw new SiteQualityValidationException(new SiteQualityReport(mandatory));
                var reported = agentValidation.Diagnostics.Concat(options.Quality is null ? [] : integrity);
                qualityReport = AppendAgentReadyDiagnostics(qualityReport, reported);
            }
            if (options.Quality is { } finalQualityOptions)
            {
                if (qualityReport.Diagnostics.Any(diagnostic => diagnostic.Severity >= finalQualityOptions.FailureThreshold))
                    throw new SiteQualityValidationException(qualityReport);
                buildPlan = QualityAnchorBuildPlan.Attach(buildPlan, qualityReport, cancellationToken);
            }
            await sharedHtmlFacts.ReleaseAsync().ConfigureAwait(false);
            timing.MarkQuality();
            cancellationToken.ThrowIfCancellationRequested();
            if (execution?.PublishedOutputRetained != true)
            {
                await WriteOutputManifestAsync(
                        outputTransaction.StagingRoot,
                        outputScope.Length == 0 ? ownedArtifactPaths : outputTransaction.MergeRetainedPaths(ownedArtifactPaths, InScope),
                        generatedInStaging,
                        cancellationToken,
                        execution?.CacheKey)
                    .ConfigureAwait(false);
                modifiedInStaging.Add(SafeCombine(outputTransaction.StagingRoot, OutputManifestRelativePath));
                cancellationToken.ThrowIfCancellationRequested();
                await outputTransaction.PrepareOwnershipStateAsync(
                        generatedInStaging,
                        cancellationToken, outputScope.Length == 0 ? null : InScope)
                    .ConfigureAwait(false);
                await VerifyQualityOutputAsync(outputTransaction.StagingRoot).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await outputTransaction.CommitAsync(generatedInStaging, modifiedInStaging).ConfigureAwait(false);
                committed = true;
                timing.MarkCommit();
            }
            else
                await VerifyQualityOutputAsync(outputRoot).ConfigureAwait(false);
            if (htmlFactsCache is not null)
                await htmlFactsCache.PublishAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (!committed)
                {
                    await outputTransaction.CleanupAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await outputTransaction.DisposeAsync().ConfigureAwait(false);
            }
        }

        var generated = execution?.PublishedOutputRetained == true
            ? ownedArtifactPaths.Select(path => SafeCombine(outputRoot, path)).Order(StringComparer.Ordinal).ToArray()
            : generatedInStaging
                .Where(path => !string.Equals(
                    Path.GetRelativePath(outputTransaction.StagingRoot, path)
                        .Replace('\\', '/'),
                    OutputManifestRelativePath,
                    StringComparison.Ordinal))
                .Select(path => SafeCombine(
                    outputRoot,
                    Path.GetRelativePath(outputTransaction.StagingRoot, path)))
                .Order(StringComparer.Ordinal)
                .ToArray();
        var result = new SiteGenerationResult(outputRoot, publishedPosts.Length, generated)
        {
            Preflight = preflight,
            BuildPlan = buildPlan,
            Routes = Array.AsReadOnly(artifactRoutes.Values.OrderBy(route => route.RelativeOutputPath, StringComparer.Ordinal).ToArray()),
            QualityReport = qualityReport,
            AgentReadyPages = configuration.AgentReady is { } outcomes ? Array.AsReadOnly(outcomes.Pages.Select(page =>
                new AgentReady.PublicMarkdownPageResult(page.Html.RelativeOutputPath, page.Markdown?.RelativeOutputPath, page.Outcome.Status, page.Outcome.Reason)).ToArray()) : [],
            HtmlFactsSharing = sharedHtmlFacts.Counters,
            AgentReadyValidationFacts = agentReadyValidationFacts,
            Timings = timing.ToTimings(),
            BuildReport = CreateBuildReport(
                buildPlan,
                options.PreviousBuildPlan,
                buildTimestamp,
                options.EnvironmentName,
                outputRoot,
                generated,
                unpublishedPages,
                staleRemovedArtifacts,
                outputTransaction.Diagnostics.Concat(qualityReport.Diagnostics).Concat(compilerWarnings).Concat(extensionDiagnostics).ToArray(),
                outputTransaction.RetainedRecoveryState,
                template,
                execution),
        };
        foreach (var extension in options.Extensions)
            await extension.AfterBuildAsync(result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private static IReadOnlyList<PageClaim<MarkdownPost>> AdaptPublishedMarkdownPages(
        IReadOnlyList<MarkdownPost> posts,
        string baseUrl,
        DateTimeOffset buildTimestamp,
        string environmentName,
        SiteRouteTable routeTable,
        List<string>? unpublishedPages = null)
    {
        var claims = new List<PageClaim<MarkdownPost>>(posts.Count);
        for (var index = 0; index < posts.Count; index++)
        {
            var post = posts[index]
                ?? throw new ArgumentException("Posts must not contain null entries.", nameof(posts));
            var ownerId = $"page:markdown:{index:D8}";
            var location = new SiteSourceLocation(post.FilePath);
            var metadata = LegacyPageAdapters.ToPageMetadata(post);
            // Unpublished pages own no routes, but their publication metadata must still be validated.
            if (!PagePublicationPolicy.ShouldPublish(metadata, buildTimestamp, environmentName))
            {
                unpublishedPages?.Add(LegacyPageAdapters.CreateMarkdownPageId(post).Value);
                continue;
            }

            try
            {
                claims.Add(new PageClaim<MarkdownPost>(
                    LegacyPageAdapters.ToSitePage(post, metadata, baseUrl),
                    ownerId,
                    location));
            }
            catch (Exception exception) when (exception is ArgumentException or UriFormatException)
            {
                routeTable.RegisterInvalidRoute(
                    post.RelativeOutputPath,
                    ownerId,
                    exception,
                    location);
            }
        }

        return claims;
    }

    private static SiteBuildReport CreateBuildReport(
        SiteBuildPlan plan,
        SiteBuildPlan? previousPlan,
        DateTimeOffset buildTimestamp,
        string environmentName,
        string outputRoot,
        IReadOnlyList<string> generated,
        IReadOnlyList<string> unpublishedPages,
        IReadOnlyList<string> staleRemovedArtifacts,
        IReadOnlyList<SiteDiagnostic> diagnostics,
        bool retainedRecoveryState,
        ISiteTemplate template,
        BuildExecutionResult? execution = null)
    {
        var generatedRelative = generated
            .Select(path => Path.GetRelativePath(outputRoot, path).Replace('\\', '/'))
            .Where(path => !string.Equals(path, OutputManifestRelativePath, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var invalidations = previousPlan is null
            ? []
            : plan.GetInvalidatedNodes(previousPlan)
                .Select(item => new SiteBuildReportInvalidation(
                    item.NodeId.Value,
                    item.Reasons))
                .ToArray();
        return new SiteBuildReport(
            buildTimestamp,
            environmentName,
            template.GetType().FullName ?? template.GetType().Name,
            execution?.Nodes ?? plan.Nodes.Where(node => !QualityAnchorBuildPlan.IsObservation(node)).Select(node => new SiteBuildReportNode(
                node.Id.Value,
                node.Artifacts.Select(artifact => artifact.RelativeOutputPath).ToArray())),
            invalidations,
            execution is null ? generatedRelative : execution.Nodes.Where(node => !node.CacheHit).SelectMany(node => node.OwnedArtifacts),
            execution?.Nodes.Where(node => node.CacheHit).SelectMany(node => node.OwnedArtifacts) ?? [],
            unpublishedPages,
            staleRemovedArtifacts,
            diagnostics,
            retainedRecoveryState: retainedRecoveryState);
    }

    private static IReadOnlyList<PageClaim<SiteExtraPage>> AdaptExtraPages(
        IReadOnlyList<SiteExtraPage> pages,
        string baseUrl,
        SiteRouteTable routeTable)
    {
        var claims = new List<PageClaim<SiteExtraPage>>(pages.Count);
        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index]
                ?? throw new ArgumentException("Extra pages must not contain null entries.", nameof(pages));
            var ownerId = $"page:extra:{index:D8}";
            try
            {
                claims.Add(new PageClaim<SiteExtraPage>(
                    LegacyPageAdapters.ToSitePage(page, baseUrl),
                    ownerId,
                    SourceLocation: null));
            }
            catch (Exception exception) when (exception is ArgumentException or UriFormatException)
            {
                routeTable.RegisterInvalidRoute(page.RelativePath, ownerId, exception);
            }
        }

        return claims;
    }

    private static IReadOnlyList<IntegratedContentPage> AdaptContentCollections(
        IReadOnlyList<SiteContentCollection> collections,
        string baseUrl,
        DateTimeOffset buildTimestamp,
        string environmentName,
        SiteRouteTable routeTable,
        ICollection<string> unpublishedPages,
        CancellationToken cancellationToken)
    {
        ValidateContentCollectionIds(collections);
        var pages = new List<IntegratedContentPage>();
        foreach (var collection in collections
                     .Select((value, index) => (Value: value, Index: index))
                     .OrderBy(item => item.Value?.Id.Value, StringComparer.Ordinal)
                     .ThenBy(item => item.Index))
        {
            if (collection.Value is null)
            {
                throw new ArgumentException(
                    "Content collections must not contain null entries.",
                    nameof(collections));
            }

            pages.AddRange(collection.Value.CreatePages(
                baseUrl,
                buildTimestamp,
                environmentName,
                routeTable,
                unpublishedPages,
                cancellationToken));
        }

        return pages;
    }

    private static void ValidateContentCollectionIds(
        IReadOnlyList<SiteContentCollection> collections)
    {
        var duplicateIds = collections
            .Select((collection, index) => collection
                ?? throw new ArgumentException(
                    $"Content collection at index {index} is null.",
                    nameof(collections)))
            .GroupBy(static collection => collection.Id)
            .Where(static group => group.Skip(1).Any())
            .Select(static group => group.Key.Value)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (duplicateIds.Length != 0)
        {
            throw new ArgumentException(
                $"Content collection identifiers must be unique: {string.Join(", ", duplicateIds.Select(static id => $"'{id}'"))}.",
                nameof(collections));
        }
    }

    private static IReadOnlyList<PageClaim<TContent>> FilterPublished<TContent>(
        IReadOnlyList<PageClaim<TContent>> claims,
        DateTimeOffset buildTimestamp,
        string environmentName)
        where TContent : notnull
    {
        var published = LegacyPageAdapters.FilterPublished(
            claims.Select(claim => claim.Page),
            buildTimestamp,
            environmentName);
        var publishedPages = published.ToHashSet(ReferenceEqualityComparer.Instance);
        return claims.Where(claim => publishedPages.Contains(claim.Page)).ToArray();
    }

    private static void RegisterPageRoutes<TContent>(
        SiteRouteTable routeTable,
        IReadOnlyList<PageClaim<TContent>> claims,
        bool claimsOutput)
        where TContent : notnull
    {
        foreach (var claim in claims)
        {
            if (claimsOutput)
            {
                routeTable.Register(claim.Page.Route, claim.OwnerId, claim.SourceLocation);
            }
            else
            {
                routeTable.RegisterPublicRoute(claim.Page.Route, claim.OwnerId, claim.SourceLocation);
            }
        }
    }

    private static DateTimeOffset ResolveBuildTimestamp(DateTimeOffset? explicitTimestamp)
    {
        if (explicitTimestamp is not null)
        {
            return explicitTimestamp.Value.ToUniversalTime();
        }

        var sourceDateEpoch = Environment.GetEnvironmentVariable("SOURCE_DATE_EPOCH");
        if (sourceDateEpoch is null)
        {
            return DateTimeOffset.UtcNow;
        }

        if (!long.TryParse(sourceDateEpoch, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            throw new InvalidOperationException(
                $"Environment variable SOURCE_DATE_EPOCH must be a valid Unix timestamp in whole seconds, but was '{sourceDateEpoch}'.");
        }

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new InvalidOperationException(
                $"Environment variable SOURCE_DATE_EPOCH is outside the supported Unix timestamp range: '{sourceDateEpoch}'.",
                exception);
        }
    }

    /// <summary>Validates posts by applying the validators in <paramref name="customization"/> in order.</summary>
    /// <param name="site">Site settings.</param>
    /// <param name="contentDirectory">Content directory.</param>
    /// <param name="posts">Posts to validate.</param>
    /// <param name="customization">Overrides that include the validators. When omitted or empty, only the required-summary check runs.</param>
    public static void Validate(
        SiteSettings site,
        string contentDirectory,
        IReadOnlyList<MarkdownPost> posts,
        SiteCustomization? customization = null)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(posts);
        customization ??= new SiteCustomization();
        IReadOnlyList<IContentValidator> validators = customization.Validators.Count > 0
            ? customization.Validators
            : [new RequiredSummaryValidator()];
        var context = new ContentValidationContext(site, contentDirectory);
        foreach (var post in posts)
        {
            foreach (var validator in validators)
            {
                validator.Validate(post, context);
            }
        }
    }

    internal string RenderMarkdown(string markdown) => _markdownCompiler.Compile(markdown).Html;

    /// <summary>
    /// Compiles a legacy post body once per build. HTML, TOC headings, search text,
    /// links, and assets all come from the same parse result.
    /// </summary>
    private CompiledPostBody CompilePostBody(RenderContext configuration, MarkdownPost post) =>
        configuration.CompiledBodies.GetOrAdd(
            candidate => CompilePostBodyUncached(configuration, candidate),
            post);

    private string GetPostSearchText(RenderContext configuration, MarkdownPost post)
    {
        configuration.Cancellation.ThrowIfCancellationRequested();
        if (configuration.CompiledBodies.GetExisting(post) is { } compiled)
            return compiled.PlainText;
        // Search needs no layout HTML or TOC. The same verified parse record is used
        // by page rendering; corrupt or missing records still take the normal compile path.
        return ReadCachedPostParse(configuration, post, MarkdownDocumentFingerprints.ExactBodyCacheHash(post.MarkdownBody))?.PlainText
            ?? CompilePostBody(configuration, post).PlainText;
    }

    private static CachedPostParse? ReadCachedPostParse(RenderContext configuration, MarkdownPost post, string sourceHash)
    {
        configuration.Cancellation.ThrowIfCancellationRequested();
        if (configuration.CompiledBodies.PersistentParseCache is not { } persistent)
            return null;
        return persistent.Cache.ReadPostParseAsync(persistent.CompilerFingerprint,
            sourceHash, post.MarkdownBody.Length,
            configuration.Cancellation).GetAwaiter().GetResult();
    }

    private CompiledPostBody CompilePostBodyUncached(RenderContext configuration, MarkdownPost post)
    {
        var cancellation = configuration.Cancellation;
        cancellation.ThrowIfCancellationRequested();
        var sourceHash = MarkdownDocumentFingerprints.ExactBodyCacheHash(post.MarkdownBody);
        var retained = post.BodyAnalysis is null ? null
            : MarkdownAnalysisAdapter.RetainForBody(post.BodyAnalysis, post.MarkdownBody, post.FilePath,
                MarkdownAnalysisAdapter.BodyOptionsFor(_markdownCompiler.Options.Markdown),
                MarkdownAnalysisAdapter.BodyPartsFor(_markdownCompiler.Options.Markdown, _markdownCompiler.Options.RetainAgentReadyFacts),
                _markdownCompiler.Options.RetainAgentReadyFacts ? MarkdownAnalysisAdapter.AgentReadySourceVersion(post.MarkdownBody) : null);
        var originalSource = post.BodySource.CanMapBody(post.MarkdownBody, post.FilePath) || retained is not null
            ? post.BodySource : null;
        var sourceOffset = originalSource?.BodyStartOffset ?? 0;
        var persistent = configuration.CompiledBodies.PersistentParseCache;
        if (persistent is not null && configuration.AgentReady?.Preparing != true)
        {
            // The render path is synchronous, so local-disk cache IO blocks here
            // (precedent: SetBodyProvider). Cache reads degrade to a miss and the
            // post is analyzed instead; cache writes are best-effort and never
            // fail the build.
            var cached = ReadCachedPostParse(configuration, post, sourceHash);
            if (cached is not null)
            {
                var cachedHeadings = cached.Headings.Select(heading => new DocumentHeading(
                    heading.Text, heading.Id, heading.RawLevel, heading.OutputLevel,
                    new SourceSpan(sourceOffset + heading.SpanStart, heading.SpanLength))).ToArray();
                return BuildCompiledBody(
                    configuration,
                    cached.RawHtml,
                    new DocumentSemantics(
                        originalSource ?? new DocumentSource(null, 0),
                        DocumentSemantics.TitleOf(cachedHeadings),
                        cached.PlainText,
                        cachedHeadings,
                        cached.Links.Select(link => new DocumentLink(
                            link.RawText, link.Url, link.Title, link.IsImage,
                            new SourceSpan(sourceOffset + link.SpanStart, link.SpanLength))).ToArray(),
                        cached.Assets.Select(asset => new DocumentAsset(
                            asset.Url, new SourceSpan(sourceOffset + asset.SpanStart, asset.SpanLength))).ToArray(),
                        [],
                        []), post.MarkdownBody, cached.RenderOrigins);
            }
        }

        // Reuse reader blocks only for the exact body, path and compiler contract.
        // Directly constructed posts retain their body-relative warning policy;
        // reader warnings keep their original-file channel in CompilerDiagnostics.
        var analyzed = _markdownCompiler.Analyze(post.MarkdownBody,
            originalSource ?? new DocumentSource(post.FilePath, 0), cancellation, retained, CreateMarkdownComponentContext(configuration));
        IReadOnlyList<SiteDiagnostic> finalDiagnostics = analyzed.Semantics?.Diagnostics
            ?? [new SiteDiagnostic(MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId,
                SiteDiagnosticSeverity.Error,
                "Markdown analysis is incomplete; unavailable facts were not validated.",
                string.IsNullOrWhiteSpace(post.FilePath) ? null : new SiteSourceLocation(post.FilePath))];
        if (originalSource is not null)
            finalDiagnostics = finalDiagnostics.Select(originalSource.MapDiagnostic).ToArray();
        if (finalDiagnostics.Count != 0)
        {
            var snapshotIdentity = PostDiagnosticSnapshotIdentity(post, sourceHash);
            finalDiagnostics = finalDiagnostics.Select(diagnostic => new SiteDiagnostic(
                diagnostic.Id, diagnostic.Severity, diagnostic.Message, diagnostic.Location,
                diagnostic.Category, diagnostic.RelatedLocations)
            {
                SnapshotIdentity = snapshotIdentity,
                MappingPrecision = diagnostic.MappingPrecision,
                GeneratedReferenceSpan = diagnostic.GeneratedReferenceSpan,
            }).ToArray();
        }
        var errors = finalDiagnostics
            .Where(diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error)
            // An incomplete final-body analysis has no mapping through header removal,
            // inclusions or trimming back to the original file. Keep that position unknown.
            .Select(diagnostic => diagnostic.Id == MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId && originalSource is null
                ? new SiteDiagnostic(diagnostic.Id, diagnostic.Severity, diagnostic.Message,
                    string.IsNullOrWhiteSpace(post.FilePath) ? null : new SiteSourceLocation(post.FilePath),
                    diagnostic.Category, diagnostic.RelatedLocations.Select(location => new SiteSourceLocation(location.FilePath)))
                : diagnostic.Location is not null || string.IsNullOrWhiteSpace(post.FilePath)
                ? diagnostic
                : new SiteDiagnostic(diagnostic.Id, diagnostic.Severity, diagnostic.Message,
                    new SiteSourceLocation(post.FilePath), diagnostic.Category, diagnostic.RelatedLocations))
            .ToArray();
        if (errors.Length != 0)
            throw new SiteQualityValidationException(new SiteQualityReport(errors));
        if (persistent is not null
            && analyzed.Semantics is { Components.Count: 0, Diagnostics.Count: 0 } semantics)
        {
            try
            {
                persistent.Value.Cache.StorePostParseAsync(
                    new CachedPostParse(
                        CachedPostParse.CurrentVersion,
                        persistent.Value.CompilerFingerprint,
                        sourceHash,
                        post.MarkdownBody.Length,
                        analyzed.Html,
                        semantics.PlainText,
                        semantics.Headings.Select(heading => new CachedPostHeading(
                            heading.Text, heading.Id, heading.RawLevel, heading.OutputLevel,
                            heading.Span.Start - semantics.Source.BodyStartOffset, heading.Span.Length)).ToArray(),
                        semantics.Links.Select(link => new CachedPostLink(
                            link.RawText, link.Url, link.Title, link.IsImage,
                            link.Span.Start - semantics.Source.BodyStartOffset, link.Span.Length)).ToArray(),
                        semantics.Assets.Select(asset => new CachedPostAsset(
                            asset.Url, asset.Span.Start - semantics.Source.BodyStartOffset, asset.Span.Length)).ToArray())
                    { RenderOrigins = analyzed.RenderOrigins },
                    cancellation).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (IsOptionalCacheWriteFailure(exception))
            {
                // Best-effort write: the analyzed result below is still returned.
            }
        }

        return BuildCompiledBody(configuration, analyzed.Html, analyzed.Semantics, post.MarkdownBody, analyzed.RenderOrigins) with
        {
            Diagnostics = Array.AsReadOnly(finalDiagnostics.ToArray()),
            SourceCompilation = analyzed,
        };
    }

    private static CompiledPostBody BuildCompiledBody(
        RenderContext configuration, string rawHtml, DocumentSemantics? semantics, string? markdown = null,
        IReadOnlyList<MarkdownRenderOrigin>? renderOrigins = null)
    {
        // Heading demotion and external link attributes stay single-pass string transforms
        // over the shared HTML: positions refer to Markdown, so the model cannot rewrite HTML.
        // The demotion rule mirrors DocumentHeading.OutputLevel.
        var insertions = new List<RenderedHtmlInsertion>();
        var html = AddNewTabAttributesToExternalPostLinks(
            configuration,
            NormalizePostBodyHeadings(rawHtml), insertions);
        var toc = semantics?.Headings
            .Where(heading => heading.OutputLevel is 2 or 3
                && !string.IsNullOrWhiteSpace(heading.Id)
                && !string.IsNullOrWhiteSpace(heading.Text))
            .Select(heading => new SiteTemplateHeading(heading.OutputLevel, heading.Id!, heading.Text))
            .ToArray() ?? [];
        return new CompiledPostBody(
            html,
            toc,
            semantics?.PlainText ?? string.Empty,
            semantics?.Links ?? [],
            semantics?.Assets ?? [])
        {
            RenderedOrigins = markdown is null ? null : RenderedHtmlOrigins.Bind(rawHtml, markdown,
                renderOrigins ?? [], semantics?.Source).Rebase(rawHtml, html, insertions),
            Diagnostics = semantics is { Diagnostics.Count: > 0 }
                ? Array.AsReadOnly(semantics.Diagnostics.ToArray())
                : [],
        };
    }

    internal string GetSitePath(RenderContext configuration, string relativePath) =>
        relativePath.Length == 0
            ? configuration.Routes.PublicPath(configuration.Routes.Root)
            : configuration.Routes.PublicPath(configuration.Routes.File(relativePath));

    internal string RenderTemplateDocument(RenderContext configuration, SiteTemplateDocument document, PageMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Layout(
            configuration,
            document.Title,
            document.BodyHtml,
            document.RelativePath,
            document.Description,
            document.OpenGraphType,
            document.PublishedAt,
            document.SocialImageRelativePath,
            includeBlogNavigation: false, metadata);
    }

    internal SiteTemplateResult RenderBlogTemplate(SiteTemplateContext templateContext)
    {
        var configuration = templateContext.Configuration;
        var posts = templateContext.Posts;
        var searchIndex = BuildSearchIndex(configuration, posts, configuration.ContentPages);
        var searchIndexFingerprint = ComputeTextContentSha256(searchIndex);
        var files = new List<SiteTemplateFile>
        {
            new() { RelativePath = configuration.Routes.SiteCss.RelativeOutputPath, Content = BuildCss(configuration) },
            new() { RelativePath = configuration.Routes.SiteScript.RelativeOutputPath, Content = BuildSiteScript(configuration) },
            new() { RelativePath = configuration.Routes.SearchScript.RelativeOutputPath, Content = BuildSearchScript(configuration.Text) },
            new() { RelativePath = configuration.Routes.SearchIndex.RelativeOutputPath, Content = searchIndex },
            new() { RelativePath = configuration.Routes.Home.RelativeOutputPath, Content = RenderIndex(configuration, posts) },
            new() { RelativePath = configuration.Routes.NotFound.RelativeOutputPath, Content = RenderNotFound(configuration) },
            new() { RelativePath = configuration.Routes.Archives.RelativeOutputPath, Content = RenderArchives(configuration, posts) },
            new() { RelativePath = configuration.Routes.Tags.RelativeOutputPath, Content = RenderTags(configuration, posts) }
        };

        if (HasExternalThemeRestoration(configuration))
            files.Add(new() { RelativePath = configuration.Routes.ThemeRestorationScript.RelativeOutputPath, Content = ThemeScript.Restore(SiteUrl.ForDirectory("", configuration.Site.BaseUrl).Value) });

        foreach (var extraPage in configuration.ExtraPages)
        {
            files.Add(new SiteTemplateFile
            {
                RelativePath = configuration.Routes.ExtraPage(extraPage).RelativeOutputPath,
                Content = RenderExtraPage(configuration, extraPage)
            });
        }

        files.Add(new SiteTemplateFile
        {
            RelativePath = configuration.Routes.SearchPage.RelativeOutputPath,
            Content = RenderSearch(configuration, searchIndexFingerprint)
        });

        foreach (var post in posts)
        {
            files.Add(new SiteTemplateFile
            {
                RelativePath = configuration.Routes.Post(post).RelativeOutputPath,
                Content = RenderPost(configuration, post)
            });
        }

        files.Add(new SiteTemplateFile
        {
            RelativePath = configuration.Routes.Feed.RelativeOutputPath,
            Content = RenderFeed(configuration, posts, configuration.ContentPages)
        });
        files.Add(new SiteTemplateFile
        {
            RelativePath = configuration.Routes.Sitemap.RelativeOutputPath,
            Content = RenderSitemap(configuration, posts, configuration.ContentPages)
        });

        return new SiteTemplateResult(files);
    }

    internal SiteTemplateResult RenderDocsTemplate(SiteTemplateContext templateContext, DocsSiteTemplate template)
    {
        var configuration = templateContext.Configuration with { DocsTemplate = template };
        var enableSearch = template.SearchEnabled;
        var root = BuildDocsNavigation(templateContext.Posts);
        var orderedPosts = FlattenDocsNavigation(root).ToArray();
        var files = new List<SiteTemplateFile>
        {
            new() { RelativePath = configuration.Routes.SiteCss.RelativeOutputPath, Content = BuildDocsCss(configuration) },
            new() { RelativePath = configuration.Routes.SiteScript.RelativeOutputPath, Content = BuildDocsScript(configuration) },
            new()
            {
                RelativePath = configuration.Routes.Home.RelativeOutputPath,
                Content = RenderDocsIndex(configuration, templateContext.Navigation, orderedPosts, enableSearch)
            }
        };

        if (enableSearch)
        {
            var index = BuildSearchIndex(configuration, templateContext.Posts, configuration.ContentPages);
            files.Add(new() { RelativePath = configuration.Routes.SearchIndex.RelativeOutputPath, Content = index });
            files.Add(new() { RelativePath = configuration.Routes.SearchScript.RelativeOutputPath, Content = BuildSearchScript(configuration.Text, contextual: true) });
            files.Add(new() { RelativePath = configuration.Routes.SearchPage.RelativeOutputPath, Content = RenderSearch(configuration, ComputeTextContentSha256(index), templateContext.Navigation) });
            files.Add(new() { RelativePath = configuration.Routes.Sitemap.RelativeOutputPath, Content = RenderSitemap(configuration, templateContext.Posts, configuration.ContentPages, docs: true) });
        }

        files.Add(new() { RelativePath = configuration.Routes.NotFound.RelativeOutputPath, Content = RenderNotFound(configuration, templateContext.Navigation) });
        if (HasExternalThemeRestoration(configuration))
            files.Add(new() { RelativePath = configuration.Routes.ThemeRestorationScript.RelativeOutputPath, Content = ThemeScript.Restore(SiteUrl.ForDirectory("", configuration.Site.BaseUrl).Value) });

        for (var index = 0; index < orderedPosts.Length; index++)
        {
            var post = orderedPosts[index];
            files.Add(new SiteTemplateFile
            {
                RelativePath = configuration.Routes.Post(post).RelativeOutputPath,
                Content = RenderDocsPost(configuration, templateContext.Navigation, orderedPosts, index)
            });
        }

        foreach (var extraPage in configuration.ExtraPages)
        {
            files.Add(new SiteTemplateFile
            {
                RelativePath = configuration.Routes.ExtraPage(extraPage).RelativeOutputPath,
                Content = RenderDocsExtraPage(configuration, templateContext.Navigation, extraPage)
            });
        }

        return new SiteTemplateResult(files);
    }

    private static IReadOnlyList<SiteRoute> GetCommonArtifactRoutes(
        RenderContext configuration,
        bool generateLlmsTxt)
    {
        var artifacts = new List<SiteRoute>();
        if (configuration.HasFaviconAssets)
        {
            foreach (var asset in BundledFaviconAssets)
            {
                artifacts.Add(configuration.Routes.Favicon(asset));
            }

            artifacts.Add(configuration.Routes.WebManifest);
        }

        if (generateLlmsTxt)
        {
            artifacts.Add(configuration.Routes.Llms);
        }

        return artifacts;
    }

    private static void RegisterCommonRoutes(
        SiteRouteTable routeTable,
        IReadOnlyList<SiteRoute> artifacts,
        Func<SiteRoute, string> ownerId)
    {
        foreach (var artifact in artifacts)
        {
            routeTable.Register(artifact, ownerId(artifact));
        }
    }

    private static IReadOnlyList<SiteTemplateFile> RegisterTemplateRoutes(
        SiteRouteTable routeTable,
        SiteRouteCatalog routes,
        IReadOnlyList<SiteTemplateFile> files,
        IReadOnlyList<SiteRoute> commonArtifacts,
        bool rejectCommonArtifactConflict,
        Func<SiteRoute, string> ownerId)
    {
        ArgumentNullException.ThrowIfNull(files);
        var commonPaths = commonArtifacts
            .Select(route => route.RelativeOutputPath)
            .ToHashSet(StringComparer.Ordinal);
        var templatePaths = new HashSet<string>(StringComparer.Ordinal);
        var normalizedFiles = new List<SiteTemplateFile>(files.Count);
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            if (file is null)
            {
                throw new InvalidOperationException("A template returned a null file.");
            }

            if (file.RelativePath is null)
            {
                throw new InvalidOperationException("A template output path must not be null.");
            }

            var fallbackOwner = $"template:file:{index:D8}";
            try
            {
                var route = routes.TryGetFile(file.RelativePath, out var knownRoute)
                    ? knownRoute
                    : routes.File(file.RelativePath);
                if (!templatePaths.Add(route.RelativeOutputPath))
                {
                    throw new InvalidOperationException(
                        $"Template output path '{file.RelativePath}' is duplicated.");
                }

                if (rejectCommonArtifactConflict
                    && commonPaths.Contains(route.RelativeOutputPath))
                {
                    throw new InvalidOperationException(
                        $"Template output path '{file.RelativePath}' conflicts with a common artifact.");
                }

                routeTable.Register(route, ownerId(route));
                normalizedFiles.Add(file with { RelativePath = route.RelativeOutputPath });
            }
            catch (Exception exception) when (exception is ArgumentException or UriFormatException)
            {
                routeTable.RegisterInvalidRoute(
                    file.RelativePath,
                    fallbackOwner,
                    exception);
            }
        }

        return normalizedFiles;
    }

    private static IReadOnlyList<SiteTemplateFile> RegisterCollectionRoutes(
        SiteRouteTable routeTable,
        IReadOnlyList<SiteTemplateFile> files,
        IReadOnlyList<IntegratedContentPage> pages)
    {
        if (files.Count != pages.Count)
        {
            throw new InvalidOperationException("Rendered collection page count does not match its route declarations.");
        }

        var normalized = new List<SiteTemplateFile>(files.Count);
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            var page = pages[index];
            if (!StringComparer.Ordinal.Equals(
                    file.RelativePath,
                    page.Route.RelativeOutputPath))
            {
                throw new InvalidOperationException(
                    $"Rendered collection page '{page.PageId}' changed its declared output path.");
            }

            routeTable.Register(page.Route, page.OwnerId, page.SourceLocation);
            normalized.Add(file with { RelativePath = page.Route.RelativeOutputPath });
        }

        return normalized;
    }

    private sealed class DocsNavigationNode(string segment, string path)
    {
        public string Segment { get; } = segment;

        public string Path { get; } = path;

        public MarkdownPost? Post { get; set; }

        public Dictionary<string, DocsNavigationNode> Children { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private static DocsNavigationNode BuildDocsNavigation(IReadOnlyList<MarkdownPost> posts)
    {
        var root = new DocsNavigationNode(string.Empty, string.Empty);
        foreach (var post in posts)
        {
            var relativePath = post.RelativeOutputPath.Replace('\\', '/');
            var contentPath = relativePath.StartsWith("posts/", StringComparison.OrdinalIgnoreCase)
                ? relativePath["posts/".Length..]
                : relativePath;
            var withoutExtension = Path.ChangeExtension(contentPath, null)?.Replace('\\', '/') ?? contentPath;
            var segments = withoutExtension.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            var path = new StringBuilder();
            foreach (var segment in segments)
            {
                if (path.Length > 0)
                {
                    path.Append('/');
                }

                path.Append(segment);
                if (!node.Children.TryGetValue(segment, out var child))
                {
                    child = new DocsNavigationNode(segment, path.ToString());
                    node.Children.Add(segment, child);
                }

                node = child;
            }

            if (node.Post is not null)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(
                        node.Post.RelativeOutputPath,
                        post.RelativeOutputPath))
                {
                    throw new InvalidOperationException(
                        $"Posts '{node.Post.FilePath}' and '{post.FilePath}' have the same documentation path.");
                }

                continue;
            }

            node.Post = post;
        }

        return root;
    }

    private IReadOnlyList<SiteTemplatePage> BuildTemplatePages(
        RenderContext configuration,
        DocsNavigationNode root,
        bool renderContent = true)
    {
        var orderedPosts = FlattenDocsNavigation(root).ToArray();
        var pages = orderedPosts
            .Select(post =>
            {
                var compiled = !renderContent ? null : CompilePostBody(configuration, post);
                return new SiteTemplatePage
                {
                    Post = post,
                    Url = configuration.Routes.PublicPath(configuration.Routes.Post(post)),
                    ContentHtml = compiled?.Html ?? string.Empty,
                    Headings = compiled?.TocHeadings ?? []
                };
            })
            .ToArray();

        return pages
            .Select((page, index) => page with
            {
                Previous = index > 0
                    ? new SiteTemplatePageLink(GetDocsLabel(pages[index - 1].Post), pages[index - 1].Url)
                    : null,
                Next = index + 1 < pages.Length
                    ? new SiteTemplatePageLink(GetDocsLabel(pages[index + 1].Post), pages[index + 1].Url)
                    : null
            })
            .ToArray();
    }

    private static SiteTemplateNavigationNode BuildTemplateNavigation(
        RenderContext configuration,
        DocsNavigationNode root,
        IReadOnlyList<SiteTemplatePage> pages)
    {
        var pagesByPost = pages.ToDictionary(page => page.Post);
        return BuildTemplateNavigationNode(root, pagesByPost, configuration.Site.Title);
    }

    private static SiteTemplateNavigationNode BuildTemplateNavigationNode(
        DocsNavigationNode node,
        IReadOnlyDictionary<MarkdownPost, SiteTemplatePage> pagesByPost,
        string rootLabel)
    {
        return new SiteTemplateNavigationNode
        {
            Label = string.IsNullOrEmpty(node.Segment)
                ? rootLabel
                : GetDocsNavigationLabel(node),
            Page = node.Post is not null ? pagesByPost[node.Post] : null,
            Children = OrderDocsNavigationChildren(node)
                .Select(child => BuildTemplateNavigationNode(child, pagesByPost, rootLabel))
                .ToArray()
        };
    }

    private static IEnumerable<MarkdownPost> FlattenDocsNavigation(DocsNavigationNode node)
    {
        foreach (var child in OrderDocsNavigationChildren(node))
        {
            if (child.Post is not null)
            {
                yield return child.Post;
            }

            foreach (var post in FlattenDocsNavigation(child))
            {
                yield return post;
            }
        }
    }

    private static IEnumerable<DocsNavigationNode> OrderDocsNavigationChildren(DocsNavigationNode node) =>
        node.Children.Values
            .OrderBy(GetDocsNavigationPosition)
            .ThenBy(GetDocsNavigationLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(child => child.Path, StringComparer.Ordinal);

    private static int GetDocsNavigationPosition(DocsNavigationNode node)
    {
        var ownPosition = node.Post?.FrontMatter.SidebarPosition;
        var childPosition = node.Children.Values
            .Select(GetDocsNavigationPosition)
            .DefaultIfEmpty(int.MaxValue)
            .Min();
        return ownPosition ?? childPosition;
    }

    private static string GetDocsNavigationLabel(DocsNavigationNode node)
    {
        if (node.Post is not null)
        {
            return GetDocsLabel(node.Post);
        }

        return FormatDocsFolderLabel(node.Segment);
    }

    private static string GetDocsLabel(MarkdownPost post) =>
        string.IsNullOrWhiteSpace(post.FrontMatter.SidebarLabel)
            ? post.FrontMatter.Title
            : post.FrontMatter.SidebarLabel.Trim();

    private static string FormatDocsFolderLabel(string value) =>
        value.Replace('-', ' ').Replace('_', ' ');

    private static string RenderDocsIndex(
        RenderContext configuration,
        SiteTemplateNavigationNode root,
        IReadOnlyList<MarkdownPost> orderedPosts, bool enableSearch = false)
    {
        var presentationRoot = BuildDocsPresentationNavigation(configuration, root);
        var body = new StringBuilder();
        body.AppendLine(configuration.DocsTemplate?.CompactHome == true
            ? "<section class=\"docs-hero docs-hero-compact\">"
            : "<section class=\"docs-hero\">");
        body.AppendLine($"<p class=\"docs-kicker\">Documentation</p>");
        body.AppendLine($"<h1>{Html.Encode(configuration.Site.Title)}</h1>");
        body.AppendLine($"<p>{Html.Encode(configuration.Site.Description)}</p>");
        if (enableSearch)
            body.AppendLine($"<p><a href=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.SearchPage))}\">{Html.Encode(configuration.Text.SearchHeading)}</a></p>");
        var firstPageUrl = FlattenDocsPresentation(presentationRoot).FirstOrDefault()?.Url;
        if (firstPageUrl is not null && configuration.DocsTemplate?.ShowStartLink != false)
        {
            body.AppendLine($"<p><a class=\"docs-primary-link\" href=\"{Html.Encode(firstPageUrl)}\">Start reading</a></p>");
        }

        body.AppendLine("</section>");
        if (configuration.DocsTemplate?.ShowTopicCards == true)
            body.AppendLine(DocsTopicCardsComponent.RenderCore(presentationRoot));
        return DocsLayout(configuration, root, configuration.Site.Title, body.ToString(), "index.html", "index.html", null);
    }

    private string RenderDocsPost(
        RenderContext configuration,
        SiteTemplateNavigationNode root,
        IReadOnlyList<MarkdownPost> orderedPosts,
        int currentIndex)
    {
        var post = orderedPosts[currentIndex];
        var compiled = CompilePostBody(configuration, post);
        var postBody = compiled.Html;
        var body = new StringBuilder();
        body.AppendLine($"<h1>{Html.Encode(post.FrontMatter.Title)}</h1>");
        if (!string.IsNullOrWhiteSpace(post.FrontMatter.Summary))
        {
            body.AppendLine($"<p class=\"docs-description\">{Html.Encode(post.FrontMatter.Summary)}</p>");
        }

        body.AppendLine(postBody);
        body.AppendLine(RenderDocsPagination(configuration, orderedPosts, currentIndex));
        return DocsLayout(
            configuration,
            root,
            post.FrontMatter.Title,
            body.ToString(),
            post.RelativeOutputPath,
            post.RelativeOutputPath,
            RenderDocsTableOfContents(configuration, compiled.TocHeadings),
            post.FrontMatter.Summary,
            "article",
            post.FrontMatter.Date,
            null);
    }

    private static string RenderDocsExtraPage(
        RenderContext configuration,
        SiteTemplateNavigationNode root,
        SiteExtraPage page) =>
        DocsLayout(configuration, root, page.Title, page.BodyHtml, page.RelativePath, page.RelativePath, null);

    private static string RenderDocsTableOfContents(RenderContext configuration, IReadOnlyList<SiteTemplateHeading> headings) =>
        headings.Count == 0 ? string.Empty : RenderTemplateTableOfContents(configuration, headings)
            .Replace("class=\"post-toc\"", "class=\"post-toc docs-toc\"", StringComparison.Ordinal);

    private static string RenderDocsSidebar(
        RenderContext configuration,
        SiteTemplateNavigationNode root,
        string? currentPagePath)
    {
        var links = DocsAdditionalLinks(configuration);
        var currentUrl = string.IsNullOrWhiteSpace(currentPagePath)
            ? null
            : configuration.Routes.PublicPath(configuration.Routes.File(currentPagePath));
        return configuration.DocsTemplate?.NavigationRenderer?.Invoke(currentUrl, configuration.Site.Language).ToHtmlString() ?? DocsNavigationComponent.RenderCore(BuildDocsPresentationNavigation(configuration, root), links,
            currentUrl, configuration.DocsTemplate?.CollapseTopics == true);
    }
    private static string RenderExtraPage(RenderContext configuration, SiteExtraPage page) =>
        Layout(configuration, page.Title, page.BodyHtml, page.RelativePath);

    private static string BuildLlmsTxt(
        RenderContext configuration,
        IReadOnlyList<MarkdownPost> posts,
        IReadOnlyList<IntegratedContentPage> contentPages)
    {
        if (configuration.AgentReady is not null)
            return AgentReadyLlms(configuration);
        var site = configuration.Site;
        var builder = new StringBuilder();
        builder.Append("# ").Append(site.Title).Append('\n');
        if (!string.IsNullOrWhiteSpace(site.Description))
        {
            builder.Append("\n> ").Append(site.Description).Append('\n');
        }

        builder.Append("\n## ").Append(configuration.Text.LlmsPostsHeading).Append('\n');
        var includedContentPages = contentPages
            .Where(page => page.IsIncludedIn(GeneratedPageDerivedSurfaces.LlmsTxt))
            .ToArray();
        if (posts.Count == 0 && includedContentPages.Length == 0)
        {
            return builder.ToString();
        }

        builder.Append('\n');
        foreach (var post in posts)
        {
            builder.Append("- [").Append(post.FrontMatter.Title).Append("](")
                .Append(configuration.Routes.AbsoluteUrl(configuration.Routes.Post(post))).Append(')');
            if (!string.IsNullOrWhiteSpace(post.FrontMatter.Summary))
            {
                builder.Append(": ").Append(post.FrontMatter.Summary);
            }

            builder.Append('\n');
        }

        foreach (var page in includedContentPages)
        {
            builder.Append("- [")
                .Append(page.Metadata.Title ?? page.EntryId.Value)
                .Append("](")
                .Append(configuration.Routes.AbsoluteUrl(page.Route))
                .Append(')');
            if (!string.IsNullOrWhiteSpace(page.Metadata.Description))
            {
                builder.Append(": ").Append(page.Metadata.Description);
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    private string RenderIndex(RenderContext configuration, IReadOnlyList<MarkdownPost> posts)
    {
        var body = new StringBuilder();
        body.AppendLine("<section class=\"hero\">");
        body.AppendLine($"<p class=\"eyebrow\">{Html.Encode(configuration.Site.Description)}</p>");
        body.AppendLine($"<h1>{Html.Encode(configuration.Site.Title)}</h1>");
        body.AppendLine($"<p>{configuration.Text.IndexLede}</p>");
        body.AppendLine("</section>");
        var latestPosts = posts.Take(1).ToArray();
        var olderPosts = posts.Skip(latestPosts.Length).ToArray();
        body.AppendLine("<section>");
        body.AppendLine("<h2>Latest post</h2>");
        if (posts.Count == 0)
        {
            body.AppendLine($"<p>{configuration.Text.IndexEmpty}</p>");
        }
        else
        {
            body.AppendLine("<div class=\"featured-post-list\">");
            foreach (var post in latestPosts)
            {
                body.AppendLine(RenderPostCard(configuration, post, "featured-card"));
            }

            body.AppendLine("</div>");
        }

        body.AppendLine("</section>");
        body.AppendLine("<section>");
        body.AppendLine($"<h2>{configuration.Text.OlderPostsHeading}</h2>");
        if (olderPosts.Length == 0)
        {
            body.AppendLine($"<p>{configuration.Text.OlderPostsEmpty}</p>");
        }
        else
        {
            body.AppendLine(RenderMonthlyPostPanels(configuration, olderPosts));
        }

        body.AppendLine("</section>");
        return Layout(configuration, configuration.Site.Title, body.ToString(), "index.html");
    }

    private string RenderArchives(RenderContext configuration, IReadOnlyList<MarkdownPost> posts)
    {
        var body = new StringBuilder();
        body.AppendLine("<h1>Archives</h1>");
        foreach (var group in posts.GroupBy(post => SiteFormatting.FormatMonth(configuration.Site, post.FrontMatter.Date)))
        {
            body.AppendLine($"<h2>{Html.Encode(group.Key)}</h2>");
            body.AppendLine("<div class=\"archive-post-list\">");
            foreach (var post in group)
            {
                body.AppendLine(RenderArchivePostRow(configuration, post));
            }

            body.AppendLine("</div>");
        }

        if (posts.Count == 0)
        {
            body.AppendLine($"<p>{configuration.Text.ArchivesEmpty}</p>");
        }

        return Layout(configuration, "Archives", body.ToString(), "archives.html");
    }

    private string RenderTags(RenderContext configuration, IReadOnlyList<MarkdownPost> posts)
    {
        var tags = posts
            .SelectMany(post => post.FrontMatter.Tags.Select(tag => new { Tag = tag, Post = post }))
            .GroupBy(item => item.Tag, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var body = new StringBuilder();
        body.AppendLine("<section class=\"hero\">");
        body.AppendLine("<p class=\"eyebrow\">Tags</p>");
        body.AppendLine($"<h1>{configuration.Text.TagsHeading}</h1>");
        body.AppendLine($"<p>{configuration.Text.TagsIntro}</p>");
        body.AppendLine("</section>");
        body.AppendLine("<section>");
        body.AppendLine($"<h2>{configuration.Text.ExistingTagsHeading}</h2>");
        if (tags.Length == 0)
        {
            body.AppendLine($"<p>{configuration.Text.TagsEmpty}</p>");
        }
        else
        {
            body.AppendLine("<div class=\"tag-cloud\">");
            foreach (var group in tags)
            {
                var tag = group.Key;
                var count = group.Select(item => item.Post).Distinct().Count();
                var href = $"{configuration.Routes.PublicPath(configuration.Routes.SearchPage)}?tag={Uri.EscapeDataString(tag)}";
                body.AppendLine($"""
                    <a class="tag-link" href="{Html.Encode(href)}">
                      <span>{Html.Encode(tag)}</span>
                      <small>{count.ToString(CultureInfo.InvariantCulture)} post(s)</small>
                    </a>
                    """);
            }

            body.AppendLine("</div>");
        }
        body.AppendLine("</section>");

        return Layout(configuration, "Tags", body.ToString(), "tags.html");
    }

    private string RenderPost(RenderContext configuration, MarkdownPost post)
    {
        var compiled = CompilePostBody(configuration, post);
        var postBody = compiled.Html;
        var toc = RenderTemplateTableOfContents(configuration, compiled.TocHeadings);
        var body = new StringBuilder();
        body.AppendLine("<div class=\"post-layout\">");
        body.AppendLine("<article class=\"post\">");
        body.AppendLine($"<p class=\"eyebrow\">{Html.Encode(SiteFormatting.FormatDateTime(configuration.Site, post.FrontMatter.Date))}</p>");
        body.AppendLine($"<h1 class=\"post-title\">{Html.Encode(post.FrontMatter.Title)}</h1>");
        if (!string.IsNullOrWhiteSpace(post.FrontMatter.Summary))
        {
            body.AppendLine($"<p class=\"summary\">{Html.Encode(post.FrontMatter.Summary)}</p>");
        }

        if (post.FrontMatter.Tags.Count > 0)
        {
            body.AppendLine("<div class=\"tags\">");
            foreach (var tag in post.FrontMatter.Tags)
            {
                body.AppendLine($"<span>{Html.Encode(tag)}</span>");
            }

            body.AppendLine("</div>");
        }

        body.AppendLine(postBody);
        body.AppendLine("</article>");
        body.AppendLine(toc);
        body.AppendLine("</div>");
        return Layout(
            configuration,
            post.FrontMatter.Title,
            body.ToString(),
            post.RelativeOutputPath,
            post.FrontMatter.Summary,
            "article",
            post.FrontMatter.Date,
            null);
    }

    internal static IReadOnlyList<SiteTemplateHeading> ExtractTemplateHeadings(string postBody) =>
        HeadingRegex().Matches(postBody)
            .Select(match => new
            {
                Level = int.Parse(match.Groups["level"].Value, CultureInfo.InvariantCulture),
                Id = match.Groups["id"].Value,
                Text = WebUtility.HtmlDecode(StripTagsRegex().Replace(match.Groups["text"].Value, string.Empty))
            })
            .Where(heading => !string.IsNullOrWhiteSpace(heading.Id) && !string.IsNullOrWhiteSpace(heading.Text))
            .Select(heading => new SiteTemplateHeading(heading.Level, heading.Id, heading.Text))
            .ToArray();

    internal static string NormalizePostBodyHeadings(string postBody)
    {
        var withoutNestedTitle = BodyHeadingOneOpenRegex().Replace(postBody, "<h2${attributes}>");
        return BodyHeadingOneCloseRegex().Replace(withoutNestedTitle, "</h2>");
    }

    private static string AddNewTabAttributesToExternalPostLinks(RenderContext configuration, string postBody,
        ICollection<RenderedHtmlInsertion>? insertions = null)
    {
        var siteUri = new Uri(configuration.Routes.AbsoluteRootUrl, UriKind.Absolute);

        return AnchorTagRegex().Replace(postBody, match =>
        {
            var href = WebUtility.HtmlDecode(match.Groups["href"].Value);
            if (!ShouldOpenInNewTab(siteUri, href))
            {
                return match.Value;
            }

            var targetAttribute = HasAnchorAttribute(match.Value, "target") ? string.Empty : " target=\"_blank\"";
            var relAttribute = HasAnchorAttribute(match.Value, "rel") ? string.Empty : " rel=\"noopener noreferrer\"";
            var replacement = $"<a{match.Groups["before"].Value} href=\"{match.Groups["href"].Value}\"{match.Groups["after"].Value}{targetAttribute}{relAttribute}>";
            if (replacement.Length > match.Length)
                insertions?.Add(new(match.Index + match.Length - 1, replacement.Length - match.Length));
            return replacement;
        });
    }

    private static bool ShouldOpenInNewTab(Uri siteUri, string href)
    {
        if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#'))
        {
            return false;
        }

        if (!Uri.TryCreate(href, UriKind.Absolute, out var linkUri))
        {
            return false;
        }

        if (!linkUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !linkUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !Uri.Compare(siteUri, linkUri, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase).Equals(0);
    }

    private static bool HasAnchorAttribute(string anchorTag, string attributeName) =>
        anchorTag.Contains($"{attributeName}=", StringComparison.OrdinalIgnoreCase);

    private static string RenderPostCard(RenderContext configuration, MarkdownPost post, string? extraClass = null)
    {
        var href = configuration.Routes.PublicPath(configuration.Routes.Post(post));
        var displayDate = SiteFormatting.FormatDateTime(configuration.Site, post.FrontMatter.Date);
        var cardClass = string.IsNullOrWhiteSpace(extraClass) ? "card" : $"card {extraClass}";
        return $"""
            <article class="{cardClass}">
              <time datetime="{post.FrontMatter.Date:O}">{Html.Encode(displayDate)}</time>
              <h3><a href="{Html.Encode(href)}">{Html.Encode(post.FrontMatter.Title)}</a></h3>
              <p>{Html.Encode(post.FrontMatter.Summary)}</p>
            </article>
            """;
    }

    private static string RenderArchivePostRow(RenderContext configuration, MarkdownPost post)
    {
        var href = configuration.Routes.PublicPath(configuration.Routes.Post(post));
        var displayDate = SiteFormatting.FormatDateTime(configuration.Site, post.FrontMatter.Date);
        return $"""
            <article class="archive-row">
              <time datetime="{post.FrontMatter.Date:O}">{Html.Encode(displayDate)}</time>
              <h3><a href="{Html.Encode(href)}">{Html.Encode(post.FrontMatter.Title)}</a></h3>
              <p>{Html.Encode(post.FrontMatter.Summary)}</p>
            </article>
            """;
    }

    private static string RenderMonthlyPostPanels(RenderContext configuration, IReadOnlyList<MarkdownPost> posts)
    {
        var body = new StringBuilder();
        body.AppendLine("<div class=\"archive-panels\">");
        foreach (var group in posts.GroupBy(post => SiteFormatting.FormatMonth(configuration.Site, post.FrontMatter.Date)))
        {
            var countText = group.Count().ToString(CultureInfo.InvariantCulture);
            body.AppendLine("<details class=\"archive-panel\">");
            body.AppendLine($"<summary><span>{Html.Encode(group.Key)}</span><small>{countText} post(s)</small></summary>");
            body.AppendLine("<div class=\"archive-post-list\">");
            foreach (var post in group)
            {
                body.AppendLine(RenderArchivePostRow(configuration, post));
            }

            body.AppendLine("</div>");
            body.AppendLine("</details>");
        }

        body.AppendLine("</div>");
        return body.ToString();
    }

    private string RenderSearch(RenderContext configuration, string searchIndexFingerprint, SiteTemplateNavigationNode? docsNavigation = null)
    {
        var indexPath =
            $"{configuration.Routes.PublicPath(configuration.Routes.SearchIndex)}?v={searchIndexFingerprint}";
        var scriptPath = configuration.Routes.PublicPath(configuration.Routes.SearchScript);
        var body = new StringBuilder();
        body.AppendLine("<section class=\"hero search-hero\">");
        body.AppendLine("<p class=\"eyebrow\">Search</p>");
        body.AppendLine($"<h1>{configuration.Text.SearchHeading}</h1>");
        body.AppendLine($"<p>{configuration.Text.SearchIntro}</p>");
        body.AppendLine($"<form class=\"search-box\" role=\"search\" action=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.SearchPage))}\" method=\"get\">");
        body.AppendLine($"<input id=\"search-input\" name=\"q\" type=\"search\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\" enterkeyhint=\"search\" placeholder=\"{configuration.Text.SearchInputPlaceholder}\" aria-label=\"{configuration.Text.SearchInputLabel}\" autofocus>");
        body.AppendLine("</form>");
        body.AppendLine("<p id=\"search-scope\" class=\"search-scope\" role=\"status\" aria-live=\"polite\" hidden></p>");
        body.AppendLine($"<p id=\"search-status\" class=\"search-status\" role=\"status\" aria-live=\"polite\">{configuration.Text.SearchLoading}</p>");
        body.AppendLine("</section>");
        body.AppendLine($"<section id=\"search-app\" data-index=\"{Html.Encode(indexPath)}\">");
        body.AppendLine("<div id=\"search-results\" class=\"archive-post-list\"></div>");
        body.AppendLine("<noscript><p>" + configuration.Text.SearchNoscriptPrefix + "<a href=\"" + Html.Encode(configuration.Routes.PublicPath(docsNavigation is null ? configuration.Routes.Archives : configuration.Routes.Home)) + "\">" + (docsNavigation is null ? configuration.Text.SearchNoscriptArchivesLinkText : Html.Encode(configuration.Site.Title)) + "</a>" + configuration.Text.SearchNoscriptSuffix + "</p></noscript>");
        body.AppendLine("</section>");
        body.AppendLine($"<script src=\"{Html.Encode(scriptPath)}\" defer></script>");
        return docsNavigation is null ? Layout(configuration, "Search", body.ToString(), "search.html")
            : DocsLayout(configuration, docsNavigation, "Search", body.ToString(), "search.html", "search.html", null, includeBlogNavigation: false);
    }

    private string BuildSearchIndex(
        RenderContext configuration,
        IReadOnlyList<MarkdownPost> posts,
        IReadOnlyList<IntegratedContentPage> contentPages)
    {
        var index = new SearchIndex(configuration.Site.Title,
            configuration.BuildTimestamp.ToString("O", CultureInfo.InvariantCulture),
            BuildSearchDocuments(configuration, posts, contentPages));
        return JsonSerializer.Serialize(index, SearchSerializerContext.SearchIndex);
    }

    private IReadOnlyList<SearchDocument> BuildSearchDocuments(
        RenderContext configuration,
        IReadOnlyList<MarkdownPost> posts,
        IReadOnlyList<IntegratedContentPage> contentPages)
    {
        var documents = new List<SearchDocument>(posts.Count);
        foreach (var post in posts)
        {
            configuration.Cancellation.ThrowIfCancellationRequested();
            var plainText = GetPostSearchText(configuration, post);
            documents.Add(new SearchDocument(
                post.FrontMatter.Title,
                post.FrontMatter.Summary,
                post.FrontMatter.Tags,
                configuration.Routes.PublicPath(configuration.Routes.Post(post)),
                SiteFormatting.FormatDateTime(configuration.Site, post.FrontMatter.Date),
                NormalizeForIndex(plainText)));
        }

        foreach (var page in contentPages
                     .Where(page => page.IsIncludedIn(GeneratedPageDerivedSurfaces.Search)))
        {
            configuration.Cancellation.ThrowIfCancellationRequested();
            var derivedContent = page.DerivedContent ?? string.Empty;
            var facts = configuration.HtmlFacts?.Get(derivedContent, configuration.Cancellation)
                ?? HtmlConsumerFacts.Parse(derivedContent, configuration.Cancellation);
            documents.Add(new SearchDocument(
                page.Metadata.Title ?? page.EntryId.Value,
                page.Metadata.Description ?? string.Empty,
                page.SearchTags,
                configuration.Routes.PublicPath(page.Route),
                page.Metadata.PublishFrom is { } published
                    ? SiteFormatting.FormatDateTime(configuration.Site, published)
                    : string.Empty,
                NormalizeForIndex(facts.SearchText))
            {
                Collection = page.Metadata.Document?.Collection,
                Version = page.Metadata.Document?.Version,
                Locale = page.Metadata.Document?.Locale ?? page.Metadata.Language,
                Sections = page.Metadata.Document is null ? null : facts.SearchSections()
            });
        }

        return documents;
    }

    internal static IReadOnlyList<SearchSection> ExtractSearchSections(string html, CancellationToken cancellationToken = default) =>
        HtmlFacts.Parse(html, cancellationToken).SearchSections();

    internal static string NormalizeForIndex(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var previousWhitespace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWhitespace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                previousWhitespace = true;
                continue;
            }

            builder.Append(ch);
            previousWhitespace = false;
        }

        var normalized = builder.ToString().TrimEnd();
        return normalized.Length > SearchIndexMaxLength ? normalized[..SearchIndexMaxLength] : normalized;
    }

    private string RenderFeed(
        RenderContext configuration,
        IReadOnlyList<MarkdownPost> posts,
        IReadOnlyList<IntegratedContentPage> contentPages)
    {
        var settings = new XmlWriterSettings { Indent = true, Encoding = Encoding.UTF8, NewLineChars = "\n" };
        using var stringWriter = new Utf8StringWriter();
        using var writer = XmlWriter.Create(stringWriter, settings);
        writer.WriteStartDocument();
        writer.WriteStartElement("rss");
        writer.WriteAttributeString("version", "2.0");
        writer.WriteStartElement("channel");
        writer.WriteElementString("title", configuration.Site.Title);
        writer.WriteElementString("description", configuration.Site.Description);
        writer.WriteElementString("link", configuration.Routes.AbsoluteRootUrl);
        foreach (var post in posts.Take(20))
        {
            var url = configuration.Routes.AbsoluteUrl(configuration.Routes.Post(post));
            writer.WriteStartElement("item");
            writer.WriteElementString("title", post.FrontMatter.Title);
            writer.WriteElementString("description", post.FrontMatter.Summary);
            writer.WriteElementString("link", url);
            writer.WriteElementString("guid", url);
            writer.WriteElementString("pubDate", post.FrontMatter.Date.UtcDateTime.ToString("R", CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        foreach (var page in contentPages
                     .Where(page => page.IsIncludedIn(GeneratedPageDerivedSurfaces.Rss))
                     .Take(Math.Max(0, 20 - posts.Count)))
        {
            var url = configuration.Routes.AbsoluteUrl(page.Route);
            writer.WriteStartElement("item");
            writer.WriteElementString("title", page.Metadata.Title ?? page.EntryId.Value);
            writer.WriteElementString("description", page.Metadata.Description ?? string.Empty);
            writer.WriteElementString("link", url);
            writer.WriteElementString("guid", url);
            writer.WriteElementString(
                "pubDate",
                (page.Metadata.PublishFrom ?? configuration.BuildTimestamp)
                    .UtcDateTime
                    .ToString("R", CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
        writer.Flush();
        return stringWriter.ToString();
    }

    private string RenderSitemap(
        RenderContext configuration,
        IReadOnlyList<MarkdownPost> posts,
        IReadOnlyList<IntegratedContentPage> contentPages,
        bool docs = false)
    {
        var settings = new XmlWriterSettings { Indent = true, Encoding = Encoding.UTF8, NewLineChars = "\n" };
        using var stringWriter = new Utf8StringWriter();
        using var writer = XmlWriter.Create(stringWriter, settings);
        writer.WriteStartDocument();
        writer.WriteStartElement("urlset", "http://www.sitemaps.org/schemas/sitemap/0.9");
        WriteSitemapUrl(writer, configuration.Routes.AbsoluteUrl(configuration.Routes.Home));
        if (!docs)
        {
            WriteSitemapUrl(writer, configuration.Routes.AbsoluteUrl(configuration.Routes.Archives));
            WriteSitemapUrl(writer, configuration.Routes.AbsoluteUrl(configuration.Routes.Tags));
        }
        foreach (var extraPage in configuration.ExtraPages)
        {
            if (extraPage.IncludeInSitemap)
            {
                WriteSitemapUrl(
                    writer,
                    configuration.Routes.AbsoluteUrl(configuration.Routes.ExtraPage(extraPage)));
            }
        }

        WriteSitemapUrl(writer, configuration.Routes.AbsoluteUrl(configuration.Routes.SearchPage));
        foreach (var post in posts)
        {
            WriteSitemapUrl(
                writer,
                configuration.Routes.AbsoluteUrl(configuration.Routes.Post(post)),
                post.FrontMatter.Date);
        }

        foreach (var page in contentPages
                     .Where(page => page.IsIncludedIn(GeneratedPageDerivedSurfaces.Sitemap)))
        {
            WriteSitemapUrl(
                writer,
                configuration.Routes.AbsoluteUrl(page.Route),
                page.Metadata.PublishFrom);
        }

        writer.WriteEndElement();
        writer.WriteEndDocument();
        writer.Flush();
        return stringWriter.ToString();
    }

    private static void WriteSitemapUrl(XmlWriter writer, string loc, DateTimeOffset? lastModified = null)
    {
        writer.WriteStartElement("url");
        writer.WriteElementString("loc", loc);
        if (lastModified is not null)
        {
            writer.WriteElementString("lastmod", lastModified.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        writer.WriteEndElement();
    }

    private static async Task WriteTextAsync(string outputRoot, string relativePath, string contents, List<string> generated, CancellationToken cancellationToken)
    {
        var fullPath = SafeCombine(outputRoot, relativePath);
        CreateSafeDirectory(outputRoot, Path.GetDirectoryName(fullPath)!);
        await WriteNewFileAsync(
                fullPath,
                GetTextContentBytes(contents),
                cancellationToken)
            .ConfigureAwait(false);
        generated.Add(fullPath);
    }

    internal static string ComputeTextContentSha256(string contents) =>
        Convert.ToHexStringLower(SHA256.HashData(GetTextContentBytes(contents)));

    private static byte[] GetTextContentBytes(string contents) =>
        Encoding.UTF8.GetBytes(contents.ReplaceLineEndings("\n"));

    // Input admission compares existing physical directory spellings as well as lexical paths.
    // This catches case/Unicode aliases on insensitive volumes without conflating distinct inputs.
    private static bool ContainsInputDirectory(string root, string path)
    {
        if (ContainsDirectory(root, path))
            return true;
        return ContainsDirectory(CanonicalizeCacheBoundaryPath(root), CanonicalizeCacheBoundaryPath(path));
    }

    private static bool ContainsDirectory(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(NormalizePathComparisonIdentity(root));
        path = NormalizePathComparisonIdentity(path);
        return string.Equals(root, Path.TrimEndingDirectorySeparator(path), PathComparison)
            || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison);
    }

    private static FileStream OpenVerifiedContainedOutputRead(
        string outputRoot,
        string path,
        bool asynchronous = false) =>
        BuildInputFingerprint.OpenVerifiedContainedRead(outputRoot, path, asynchronous);

    private static async Task WriteBinaryAssetAsync(string outputRoot, string relativePath, byte[] contents, List<string> generated, CancellationToken cancellationToken)
    {
        var fullPath = SafeCombine(outputRoot, relativePath);
        CreateSafeDirectory(outputRoot, Path.GetDirectoryName(fullPath)!);
        if (File.Exists(fullPath))
        {
            await using var existing = OpenVerifiedContainedOutputRead(outputRoot, fullPath, asynchronous: true);
            if (existing.Length == contents.Length
                && (await SHA256.HashDataAsync(existing, cancellationToken).ConfigureAwait(false))
                    .AsSpan().SequenceEqual(SHA256.HashData(contents)))
            {
                generated.Add(fullPath);
                return;
            }
        }
        await WriteNewFileAsync(fullPath, contents, cancellationToken).ConfigureAwait(false);
        generated.Add(fullPath);
    }

    private static async Task WriteOutputManifestAsync(
        string outputRoot,
        IReadOnlyList<string> ownedArtifactPaths,
        List<string> generated,
        CancellationToken cancellationToken,
        string? buildCacheKey = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
                   stream,
                   new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", OutputManifestVersion);
            if (buildCacheKey is not null)
                writer.WriteString("buildCache", buildCacheKey);
            writer.WritePropertyName("files");
            writer.WriteStartArray();
            foreach (var path in ownedArtifactPaths)
            {
                writer.WriteStringValue(path);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var bytes = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n") + "\n");
        await WriteBinaryAssetAsync(
                outputRoot,
                OutputManifestRelativePath,
                bytes,
                generated,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<GeneratedArtifactState>> CreateArtifactStatesAsync(
        string outputRoot,
        IReadOnlyCollection<string> generatedFiles,
        CancellationToken cancellationToken)
    {
        var artifacts = new List<GeneratedArtifactState>(generatedFiles.Count);
        foreach (var generatedFile in generatedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(outputRoot, generatedFile)
                .Replace('\\', '/');
            ValidateOwnedArtifactPath(relativePath, "generated output");
            artifacts.Add(new GeneratedArtifactState(
                relativePath,
                await ComputeFileSha256Async(generatedFile, cancellationToken)
                    .ConfigureAwait(false)));
        }

        EnsureNoArtifactPathAliases(artifacts, "generated output");
        return artifacts
            .OrderBy(static artifact => artifact.Path, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task WriteOwnershipStateAsync(
        string path,
        OutputOwnershipState state,
        CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
                   memory,
                   new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", OutputOwnershipStateVersion);
            writer.WriteString("outputIdentity", state.OutputIdentity);
            writer.WritePropertyName("artifacts");
            writer.WriteStartArray();
            foreach (var artifact in state.Artifacts)
            {
                writer.WriteStartObject();
                writer.WriteString("path", artifact.Path);
                writer.WriteString("sha256", artifact.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var bytes = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(memory.ToArray()).ReplaceLineEndings("\n") + "\n");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 4096,
            Options = FileOptions.Asynchronous | FileOptions.WriteThrough
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(path, options);
        EnsureOpenedFilePath(stream, path);
        OutputTransaction.RestrictTransactionPathToOwner(path, isDirectory: false);
        OutputTransaction.EnsureTransactionPathIsOwnerRestricted(
            path,
            isDirectory: false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static async Task<OutputOwnershipState?> ReadOwnershipStateAsync(
        string path,
        string expectedOutputIdentity,
        CancellationToken cancellationToken)
    {
        var attributes = GetAttributes(path);
        if (attributes is null)
        {
            return null;
        }

        EnsureNotNameSurrogateReparsePoint(path, attributes.Value);
        if ((attributes.Value & FileAttributes.Directory) != 0)
        {
            throw new InvalidOperationException(
                $"Output ownership state '{path}' is not a regular file.");
        }

        OutputTransaction.EnsureTransactionPathIsOwnerRestricted(
            path,
            isDirectory: false);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            EnsureOpenedFilePath(stream, path);
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Count() != 3
                || !root.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var versionValue)
                || versionValue != OutputOwnershipStateVersion
                || !root.TryGetProperty("outputIdentity", out var outputIdentity)
                || outputIdentity.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("artifacts", out var artifactsElement)
                || artifactsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"Output ownership state '{path}' has an unsupported format.");
            }

            var actualOutputIdentity = outputIdentity.GetString()!;
            if (!IsSha256(actualOutputIdentity)
                || !string.Equals(
                    actualOutputIdentity,
                    expectedOutputIdentity,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Output ownership state '{path}' does not match its canonical output identity.");
            }

            var artifacts = new List<GeneratedArtifactState>();
            foreach (var item in artifactsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || item.EnumerateObject().Count() != 2
                    || !item.TryGetProperty("path", out var artifactPath)
                    || artifactPath.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("sha256", out var sha256)
                    || sha256.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidOperationException(
                        $"Output ownership state '{path}' contains an invalid artifact.");
                }

                var relativePath = artifactPath.GetString()!;
                ValidateOwnedArtifactPath(relativePath, path);
                var fingerprint = sha256.GetString()!;
                if (!IsSha256(fingerprint))
                {
                    throw new InvalidOperationException(
                        $"Output ownership state '{path}' contains an invalid fingerprint.");
                }

                artifacts.Add(new GeneratedArtifactState(relativePath, fingerprint));
            }

            EnsureNoArtifactPathAliases(artifacts, path);
            return new OutputOwnershipState(actualOutputIdentity, artifacts);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"Output ownership state '{path}' is invalid.",
                exception);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"Output ownership state '{path}' contains an unsafe path.",
                exception);
        }
    }

    private static async Task<string> ComputeFileSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        EnsureOpenedFilePath(stream, path);
        var attributes = File.GetAttributes(stream.SafeFileHandle);
        if ((attributes
             & (FileAttributes.Directory
                | FileAttributes.Device
                | FileAttributes.ReparsePoint)) != 0)
        {
            throw new InvalidOperationException(
                $"Generated artifact '{path}' is not a regular file.");
        }

        return Convert.ToHexStringLower(
            await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static void ValidateOwnedArtifactPath(string path, string stateDescription)
    {
        var normalized = SiteRoute.NormalizeRelativeOutputPath(path);
        if (!string.Equals(path, normalized, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Output ownership state '{stateDescription}' contains unsafe path '{path}'.");
        }
    }

    private static void EnsureNoArtifactPathAliases(
        IReadOnlyCollection<GeneratedArtifactState> artifacts,
        string stateDescription)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in artifacts)
        {
            var identity = artifact.Path.Normalize(NormalizationForm.FormC);
            if (OperatingSystem.IsWindows())
            {
                identity = identity.ToUpperInvariant();
            }

            if (!identities.Add(identity))
            {
                throw new InvalidOperationException(
                    $"Output ownership state '{stateDescription}' contains aliased or duplicate paths.");
            }
        }
    }

    private static bool IsSha256(string value) =>
        value.Length == 64
        && value.All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static async Task WriteNewFileAsync(
        string path,
        byte[] contents,
        CancellationToken cancellationToken)
    {
        var attributes = GetAttributes(path);
        if (attributes is not null)
        {
            EnsureNotNameSurrogateReparsePoint(path, attributes.Value);
            if ((attributes.Value & FileAttributes.Directory) != 0)
            {
                throw new IOException($"Output file path '{path}' is occupied by a directory.");
            }

            File.Delete(path);
        }

        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous);
        EnsureOpenedFilePath(stream, path);
        await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteBundledFaviconAssetsAsync(string outputRoot, RenderContext configuration, List<string> generated, CancellationToken cancellationToken)
    {
        foreach (var assetFile in BundledFaviconAssets)
        {
            await WriteBinaryAssetAsync(
                    outputRoot,
                    configuration.Routes.Favicon(assetFile).RelativeOutputPath,
                    LoadBundledBytes(configuration.FaviconSourceDirectory, assetFile, "favicon asset"),
                    generated,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static byte[] LoadBundledBytes(string sourceDirectory, string fileName, string assetDescription)
    {
        var sourcePath = Path.Combine(sourceDirectory, fileName);
        if (!File.Exists(sourcePath))
        {
            throw new InvalidOperationException($"Bundled {assetDescription} '{sourcePath}' does not exist.");
        }

        return File.ReadAllBytes(sourcePath);
    }

    internal static string CreateTemporaryDirectory(string prefix)
    {
        var temporary = Directory.CreateTempSubdirectory(prefix);
        var segments = new Stack<string>();
        for (var directory = temporary; directory.Parent is not null; directory = directory.Parent)
            segments.Push(directory.Name);
        var physicalRoot = Path.GetPathRoot(temporary.FullName)!;
        while (segments.TryPop(out var segment))
        {
            var directory = new DirectoryInfo(Path.Combine(physicalRoot, segment));
            physicalRoot = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
        }
        return physicalRoot;
    }

    private static string SafeCombine(string root, string relativePath)
    {
        relativePath = relativePath.Replace('/', Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows()
            && root.StartsWith(@"\\?\", StringComparison.Ordinal)
            && (Path.IsPathRooted(relativePath)
                || relativePath.Split(Path.DirectorySeparatorChar).Any(static segment => segment is "." or "..")))
        {
            throw new InvalidOperationException($"Output path '{relativePath}' escapes output directory.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        var normalizedRoot = root.AsSpan().TrimEnd([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        if (!fullPath.AsSpan().StartsWith(normalizedRoot, PathComparison)
            || fullPath.Length <= normalizedRoot.Length
            || fullPath[normalizedRoot.Length] != Path.DirectorySeparatorChar)
        {
            throw new InvalidOperationException($"Output path '{relativePath}' escapes output directory.");
        }

        return fullPath;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static void CreateSafeDirectory(string root, string directory)
    {
        EnsureNotNameSurrogateReparsePoint(root);
        var relativePath = Path.GetRelativePath(root, directory);
        if (OperatingSystem.IsWindows()
            && root.StartsWith(@"\\?\", StringComparison.Ordinal)
            && relativePath == ".")
        {
            Directory.CreateDirectory(root);
            EnsureNotNameSurrogateReparsePoint(root);
            return;
        }

        var current = root;
        foreach (var segment in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current))
            {
                throw new IOException($"Output directory path '{current}' is occupied by a file.");
            }

            if (!Directory.Exists(current))
            {
                Directory.CreateDirectory(current);
            }

            EnsureNotNameSurrogateReparsePoint(current);
        }
    }

    internal static void EnsureContainedPathHasNoNameSurrogateReparsePoints(
        string root,
        string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        var relativePath = Path.GetRelativePath(fullRoot, fullPath);
        if (Path.IsPathRooted(relativePath)
            || relativePath == ".."
            || relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
            || relativePath.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Path '{path}' escapes root '{fullRoot}'.");
        }

        EnsureNotNameSurrogateReparsePoint(fullRoot);
        var current = fullRoot;
        foreach (var segment in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            EnsureNotNameSurrogateReparsePoint(current);
        }
    }

    private static void EnsureNotNameSurrogateReparsePoint(string path)
    {
        var attributes = GetAttributes(path);
        if (attributes is not null)
        {
            EnsureNotNameSurrogateReparsePoint(path, attributes.Value);
        }
    }

    private static void EnsureNotNameSurrogateReparsePoint(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return;
        }

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException(
                $"Output path '{path}' contains a symbolic link or name-surrogate reparse point.");
        }
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static void EnsureOpenedFilePath(FileStream stream, string expectedPath)
    {
        var fullPath = Path.GetFullPath(expectedPath);
        EnsureNotNameSurrogateReparsePoint(fullPath);
        var comparisonPath = OperatingSystem.IsWindows()
            ? NormalizeWindowsCacheNamespacePath(fullPath)
            : fullPath;
        BuildInputFingerprint.VerifyOpenedContainedFile(
            Path.GetDirectoryName(comparisonPath)!, comparisonPath, stream.SafeFileHandle);
    }

    /// <summary>Opt-in phase counters; no allocations when disabled.</summary>
    internal sealed class BuildTimingRecorder(bool enabled)
    {
        private readonly long start = Stopwatch.GetTimestamp();
        private long last = Stopwatch.GetTimestamp();
        private long plan, transaction, cacheLoad, execution, verificationTimestampTicks, quality, commit;
        private int verifiedArtifacts;

        private void Advance(ref long field)
        {
            if (!enabled)
                return;
            var now = Stopwatch.GetTimestamp();
            field += (long)Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
            last = now;
        }

        internal void MarkPlan() => Advance(ref plan);

        internal void MarkTransaction() => Advance(ref transaction);

        internal void MarkCacheLoad() => Advance(ref cacheLoad);

        internal void MarkExecution() => Advance(ref execution);

        internal void MarkQuality() => Advance(ref quality);

        internal void MarkCommit() => Advance(ref commit);

        internal void AddVerificationTimestampTicks(long timestampTicks)
        {
            if (enabled)
                Interlocked.Add(ref verificationTimestampTicks, timestampTicks);
        }

        internal void CountVerifiedArtifact()
        {
            if (enabled)
                Interlocked.Increment(ref verifiedArtifacts);
        }

        internal long VerificationTimestampTicks => Interlocked.Read(ref verificationTimestampTicks);

        internal SiteBuildTimings? ToTimings() => enabled
            ? new SiteBuildTimings(plan, transaction, cacheLoad, execution,
                (long)Stopwatch.GetElapsedTime(0, VerificationTimestampTicks).TotalMilliseconds, quality, commit,
                (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, Volatile.Read(ref verifiedArtifacts))
            : null;
    }

    private sealed class OutputTransaction
        : IAsyncDisposable
    {
        private const string RetainedBackupDiagnosticId = "LST001";
        private const string RetainedStagingRegistrationDiagnosticId = "LST002";
        private const string RetainedOwnershipStateRegistrationDiagnosticId = "LST003";
        private static readonly TimeSpan LockAcquisitionTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(50);
        private const int WindowsFileLockRetryCount = 4;
        private static readonly TimeSpan WindowsFileLockRetryDelay = TimeSpan.FromMilliseconds(50);
        private readonly string _outputRoot;
        private readonly string _parentRoot;
        private readonly string _backupRoot;
        private readonly string _outputIdentity;
        private readonly string _ownershipStatePath;
        private readonly string _pendingOwnershipStatePath;
        private readonly OutputLock _outputLock;
        private readonly bool _preserveExisting;
        private volatile bool _existingOutputCopied;
        private readonly Lock _existingOutputCopyGate = new();
        private Task? _existingOutputCopyTask;
        private readonly List<FileSystemMetadata> _copiedDirectoryMetadata = [];
        private readonly List<FileSystemMetadata> _copiedFileMetadata = [];
        private readonly List<SiteDiagnostic> _diagnostics = [];
        private OutputOwnershipState? _previousOwnershipState;
        private bool _pendingOwnershipStateRegistered;

        private OutputTransaction(
            string outputRoot,
            string parentRoot,
            string stagingRoot,
            string backupRoot,
            string outputIdentity,
            string ownershipStatePath,
            string pendingOwnershipStatePath,
            OutputLock outputLock,
            bool preserveExisting)
        {
            _outputRoot = outputRoot;
            _parentRoot = parentRoot;
            StagingRoot = stagingRoot;
            _backupRoot = backupRoot;
            _outputIdentity = outputIdentity;
            _ownershipStatePath = ownershipStatePath;
            _pendingOwnershipStatePath = pendingOwnershipStatePath;
            _outputLock = outputLock;
            _preserveExisting = preserveExisting;
        }

        public string StagingRoot { get; }

        /// <summary>The published output tree that a bypassing build reads and verifies in place.</summary>
        internal string PublishedRoot => _outputRoot;

        internal string OutputIdentity => _outputIdentity;

        internal async Task<string?> ReadPreviousBuildCacheKeyAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owned = _previousOwnershipState?.Artifacts.FirstOrDefault(artifact =>
                string.Equals(artifact.Path, OutputManifestRelativePath, StringComparison.Ordinal));
            if (owned is null)
                return null;
            try
            {
                var manifestRoot = _existingOutputCopied ? StagingRoot : _outputRoot;
                var path = SafeCombine(manifestRoot, OutputManifestRelativePath);
                EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(path)!, path);
                await using var file = OpenVerifiedContainedOutputRead(manifestRoot, path, asynchronous: true);
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
                var bytes = buffer.ToArray();
                if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != owned.Sha256)
                    return null;
                using var document = JsonDocument.Parse(bytes);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("version", out var version) || !version.TryGetInt32(out var number) || number != OutputManifestVersion
                    || !root.TryGetProperty("buildCache", out var cache) || cache.ValueKind != JsonValueKind.String)
                    return null;
                var digest = cache.GetString();
                return digest is not null && IsSha256(digest) && digest == digest.ToLowerInvariant() ? digest : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or JsonException
                or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }

        /// <summary>
        /// Copies the published output into staging. Deferred so that a full no-op build can verify
        /// the published tree in place instead of copying it. Idempotent.
        /// </summary>
        internal Task MaterializeExistingOutputCopyAsync(CancellationToken cancellationToken)
        {
            lock (_existingOutputCopyGate)
            {
                return _existingOutputCopyTask ??= MaterializeExistingOutputCopyCoreAsync(cancellationToken);
            }
        }

        private async Task MaterializeExistingOutputCopyCoreAsync(CancellationToken cancellationToken)
        {
            _existingOutputCopied = true;
            if (_preserveExisting && GetAttributes(_outputRoot) is not null)
            {
                await CopyDirectoryAsync(_outputRoot, StagingRoot, cancellationToken, includeRootMetadata: true)
                    .ConfigureAwait(false);
            }
        }

        /// <summary>
        /// True when the published output already contains every owned artifact of the current plan,
        /// so a build that reuses every cache entry can verify it in place without staging a copy.
        /// </summary>
        internal bool CanBypassPublishedOutput(IEnumerable<string> currentOwnedPaths)
        {
            if (_previousOwnershipState is null)
                return false;
            var current = currentOwnedPaths.Select(ArtifactPathIdentity).ToHashSet(StringComparer.Ordinal);
            return _previousOwnershipState.Artifacts.All(artifact => current.Contains(ArtifactPathIdentity(artifact.Path)));
        }

        public IReadOnlyList<SiteDiagnostic> Diagnostics => _diagnostics;
        public bool RetainedRecoveryState => _diagnostics.Count != 0;

        /// <summary>Runs a cache operation under the same per-output lock as generation.</summary>
        internal static async Task<T> WithOutputLockAsync<T>(string outputRoot, Func<T> operation)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
            ArgumentNullException.ThrowIfNull(operation);
            outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
            var parentRoot = Path.GetDirectoryName(outputRoot);
            var outputName = Path.GetFileName(outputRoot);
            if (parentRoot is null || string.IsNullOrEmpty(outputName))
            {
                throw new InvalidOperationException("The file system root cannot be used as the output directory.");
            }

            if (!Directory.Exists(parentRoot))
            {
                throw new DirectoryNotFoundException($"The output parent directory '{parentRoot}' does not exist.");
            }

            CreateSafeAbsoluteDirectory(parentRoot);
            var ownershipScope = CreateOwnershipScope(parentRoot, outputName);
            var lockIdentity = CreateLockIdentity(outputRoot);
            await using var outputLock = await OutputLock.AcquireAsync(
                Path.Combine(parentRoot, $".lithosharp-lock-{lockIdentity}.lock"),
                lockIdentity,
                ownershipScope,
                CancellationToken.None).ConfigureAwait(false);
            return operation();
        }

        public static async Task<OutputTransaction> CreateAsync(
            string outputRoot,
            bool preserveExisting,
            CancellationToken cancellationToken,
            bool deferExistingCopy = false,
            SiteGenerationOptions? cacheOptions = null)
        {
            outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
            var parentRoot = Path.GetDirectoryName(outputRoot);
            var outputName = Path.GetFileName(outputRoot);
            if (parentRoot is null || string.IsNullOrEmpty(outputName))
            {
                throw new InvalidOperationException("The file system root cannot be used as the output directory.");
            }

            if (cacheOptions is not null)
                ValidateCachePathAncestry(outputRoot, cacheOptions);
            CreateSafeAbsoluteDirectory(parentRoot);
            var ownershipScope = CreateOwnershipScope(parentRoot, outputName);
            var lockIdentity = CreateLockIdentity(outputRoot);
            var outputIdentity = CreateOutputIdentity(ownershipScope);
            if (cacheOptions?.PublicDirectory is not null)
            {
                var cacheRoot = Path.GetFullPath(cacheOptions.BuildCacheDirectory
                    ?? Path.Combine(parentRoot, DefaultBuildCacheDirectoryName));
                ValidateCachePartitionPublicInput(Path.Combine(cacheRoot, outputIdentity), cacheOptions);
            }
            var outputLock = await OutputLock.AcquireAsync(
                    Path.Combine(
                        parentRoot,
                        $".lithosharp-lock-{lockIdentity}.lock"),
                    lockIdentity,
                    ownershipScope,
                    cancellationToken)
                .ConfigureAwait(false);
            var suffix = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            var stagingRoot = Path.Combine(
                parentRoot,
                $".lithosharp-staging-{lockIdentity}-{suffix}");
            var backupRoot = Path.Combine(
                parentRoot,
                $".lithosharp-backup-{lockIdentity}-{suffix}");
            var ownershipStatePath = Path.Combine(
                parentRoot,
                $".lithosharp-ownership-{lockIdentity}-{outputIdentity}.json");
            var pendingOwnershipStatePath = Path.Combine(
                parentRoot,
                $".lithosharp-ownership-pending-{lockIdentity}-{outputIdentity}-{suffix}.json");
            EnsureOwnedSiblingPath(
                parentRoot,
                stagingRoot,
                "staging",
                lockIdentity);
            EnsureOwnedSiblingPath(
                parentRoot,
                backupRoot,
                "backup",
                lockIdentity);
            EnsureOwnershipStatePath(
                parentRoot,
                ownershipStatePath,
                lockIdentity,
                outputIdentity,
                pending: false);
            EnsureOwnershipStatePath(
                parentRoot,
                pendingOwnershipStatePath,
                lockIdentity,
                outputIdentity,
                pending: true);

            var transaction = new OutputTransaction(
                outputRoot,
                parentRoot,
                stagingRoot,
                backupRoot,
                outputIdentity,
                ownershipStatePath,
                pendingOwnershipStatePath,
                outputLock,
                preserveExisting);
            var initialized = false;
            try
            {
                await transaction.RecoverRegisteredTransactionsAsync()
                    .ConfigureAwait(false);
                transaction._previousOwnershipState =
                    await ReadOwnershipStateAsync(
                            ownershipStatePath,
                            outputIdentity,
                            cancellationToken)
                        .ConfigureAwait(false);
                var outputAttributes = GetAttributes(outputRoot);
                if (outputAttributes is not null
                    && (outputAttributes.Value & FileAttributes.Directory) == 0)
                {
                    throw new IOException($"Output path '{outputRoot}' is not a directory.");
                }

                if (outputAttributes is not null)
                {
                    EnsureTreeContainsNoNameSurrogateReparsePoints(outputRoot);
                }

                await outputLock.RegisterStagingAsync(stagingRoot).ConfigureAwait(false);
                CreateTransactionDirectory(stagingRoot);
                EnsureNotNameSurrogateReparsePoint(stagingRoot);
                if (!deferExistingCopy)
                {
                    await transaction.MaterializeExistingOutputCopyAsync(cancellationToken).ConfigureAwait(false);
                }

                initialized = true;
                return transaction;
            }
            finally
            {
                if (!initialized)
                {
                    try
                    {
                        await transaction.CleanupAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        await outputLock.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }

        public async Task<IReadOnlyList<string>> RemoveStaleOwnedFilesAsync(
            IReadOnlyCollection<string> currentOwnedPaths,
            CancellationToken cancellationToken,
            Func<string, bool>? inScope = null)
        {
            var removed = new List<string>();
            if (_previousOwnershipState is null)
            {
                return removed;
            }

            var current = currentOwnedPaths
                .Select(ArtifactPathIdentity)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var artifact in _previousOwnershipState.Artifacts
                         .Where(artifact => !current.Contains(ArtifactPathIdentity(artifact.Path)) && (inScope?.Invoke(artifact.Path) ?? true))
                         .OrderBy(static artifact => artifact.Path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = artifact.Path;
                var fullPath = SafeCombine(StagingRoot, relativePath);
                var attributes = GetAttributes(fullPath);
                if (attributes is null)
                {
                    continue;
                }

                EnsureNotNameSurrogateReparsePoint(fullPath, attributes.Value);
                if ((attributes.Value & FileAttributes.Directory) != 0)
                {
                    continue;
                }

                if (!string.Equals(
                        await ComputeFileSha256Async(fullPath, cancellationToken)
                            .ConfigureAwait(false),
                        artifact.Sha256,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                _copiedFileMetadata.RemoveAll(metadata =>
                    string.Equals(
                        metadata.DestinationPath,
                        fullPath,
                        PathComparison));
                File.SetAttributes(
                    fullPath,
                    attributes.Value & ~(FileAttributes.ReadOnly | FileAttributes.System));
                File.Delete(fullPath);
                removed.Add(relativePath);
                RemoveEmptyOwnedDirectories(Path.GetDirectoryName(fullPath)!);
            }

            return removed.Order(StringComparer.Ordinal).ToArray();
        }

        public async Task PrepareOwnershipStateAsync(
            IReadOnlyCollection<string> generatedFiles,
            CancellationToken cancellationToken,
            Func<string, bool>? inScope = null)
        {
            if (_pendingOwnershipStateRegistered)
            {
                throw new InvalidOperationException(
                    "Output ownership state has already been prepared.");
            }

            var artifacts = await CreateArtifactStatesAsync(
                    StagingRoot,
                    generatedFiles,
                    cancellationToken)
                .ConfigureAwait(false);
            if (inScope is not null && _previousOwnershipState is not null)
            {
                var current = artifacts.Select(artifact => artifact.Path).ToHashSet(StringComparer.Ordinal);
                artifacts = artifacts.Concat(_previousOwnershipState.Artifacts.Where(artifact => !inScope(artifact.Path) && !current.Contains(artifact.Path)))
                    .OrderBy(artifact => artifact.Path, StringComparer.Ordinal).ToArray();
            }
            await _outputLock.RegisterOwnershipStateAsync(_pendingOwnershipStatePath)
                .ConfigureAwait(false);
            _pendingOwnershipStateRegistered = true;
            await WriteOwnershipStateAsync(
                    _pendingOwnershipStatePath,
                    new OutputOwnershipState(_outputIdentity, artifacts),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public IReadOnlyList<string> MergeRetainedPaths(IReadOnlyList<string> current, Func<string, bool> inScope) => current
            .Concat((_previousOwnershipState?.Artifacts ?? []).Where(artifact => !inScope(artifact.Path) && artifact.Path != OutputManifestRelativePath).Select(artifact => artifact.Path))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        private void RemoveEmptyOwnedDirectories(string directory)
        {
            var current = directory;
            while (!string.Equals(current, StagingRoot, PathComparison)
                   && !Directory.EnumerateFileSystemEntries(current).Any())
            {
                _copiedDirectoryMetadata.RemoveAll(metadata =>
                    string.Equals(
                        metadata.DestinationPath,
                        current,
                        PathComparison));
                Directory.Delete(current);
                current = Path.GetDirectoryName(current)
                    ?? throw new InvalidOperationException(
                        $"Staging path '{directory}' has no parent.");
            }
        }

        public async Task CommitAsync(
            IReadOnlyCollection<string> generatedFiles,
            IReadOnlyCollection<string>? modifiedFiles = null)
        {
            if (!_pendingOwnershipStateRegistered
                || GetAttributes(_pendingOwnershipStatePath) is null)
            {
                throw new InvalidOperationException(
                    "Output ownership state must be prepared before committing output.");
            }

            EnsureTreeContainsNoNameSurrogateReparsePoints(StagingRoot);
            ApplyCopiedMetadata(modifiedFiles ?? generatedFiles);
            EnsureNotNameSurrogateReparsePoint(StagingRoot);

            var outputAttributes = GetAttributes(_outputRoot);
            if (outputAttributes is null)
            {
                await MoveDirectoryWithRetriesAsync(StagingRoot, _outputRoot).ConfigureAwait(false);
                try
                {
                    await PromoteOwnershipStateAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException)
                {
                    await RollbackPromotedOutputAsync(
                            exception,
                            restoreBackup: false)
                        .ConfigureAwait(false);
                }

                await TryUnregisterPromotedStagingAsync().ConfigureAwait(false);
                return;
            }

            if ((outputAttributes.Value & FileAttributes.Directory) == 0)
            {
                throw new IOException($"Output path '{_outputRoot}' is not a directory.");
            }

            EnsureTreeContainsNoNameSurrogateReparsePoints(_outputRoot);
            RestoreCopiedSourceDirectoryMetadata();
            await _outputLock.RegisterBackupAsync(_backupRoot).ConfigureAwait(false);
            EnsureOwnedDirectoryIsRenamable(_outputRoot);
            await MoveDirectoryWithRetriesAsync(_outputRoot, _backupRoot).ConfigureAwait(false);
            try
            {
                await MoveDirectoryWithRetriesAsync(StagingRoot, _outputRoot).ConfigureAwait(false);
            }
            catch (IOException commitException)
            {
                await RestorePreviousOutputAsync(commitException).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException commitException)
            {
                await RestorePreviousOutputAsync(commitException).ConfigureAwait(false);
            }

            try
            {
                await PromoteOwnershipStateAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException)
            {
                await RollbackPromotedOutputAsync(
                        exception,
                        restoreBackup: true)
                    .ConfigureAwait(false);
            }

            await TryUnregisterPromotedStagingAsync().ConfigureAwait(false);
            await TryCleanupCommittedBackupAsync(_backupRoot).ConfigureAwait(false);
        }

        public async Task CleanupAsync()
        {
            await DeleteOwnedDirectoryAsync(StagingRoot, "staging").ConfigureAwait(false);
            await _outputLock.UnregisterStagingAsync(StagingRoot).ConfigureAwait(false);
            await DeletePendingOwnershipStateAsync().ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() =>
            _outputLock.DisposeAsync();

        private async Task DeleteOwnedDirectoryAsync(string path, string kind)
        {
            EnsureOwnedSiblingPath(
                _parentRoot,
                path,
                kind,
                _outputLock.Identity);
            var attributes = GetAttributes(path);
            if (attributes is null)
            {
                return;
            }

            if ((attributes.Value & FileAttributes.Directory) == 0)
            {
                throw new IOException($"Owned {kind} path '{path}' is not a directory.");
            }

            EnsureTreeContainsNoNameSurrogateReparsePoints(path);
            PrepareOwnedTreeForDeletion(path);
            await DeleteDirectoryWithRetriesAsync(path).ConfigureAwait(false);
        }

        private async Task TryCleanupCommittedBackupAsync(string backupRoot)
        {
            try
            {
                await DeleteOwnedDirectoryAsync(backupRoot, "backup").ConfigureAwait(false);
                await _outputLock.UnregisterBackupAsync(backupRoot).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                RecordRetainedBackup(backupRoot, exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                RecordRetainedBackup(backupRoot, exception);
            }
            catch (InvalidOperationException exception)
            {
                RecordRetainedBackup(backupRoot, exception);
            }
        }

        private void RecordRetainedBackup(string backupRoot, Exception exception)
        {
            RecordCleanupDiagnostic(
                RetainedBackupDiagnosticId,
                "Committed output retained a backup for a later recovery cleanup.");
            System.Diagnostics.Trace.TraceWarning(
                "LithoSharp committed generated output but retained backup '{0}' for a later cleanup attempt: {1}",
                backupRoot,
                exception.Message);
        }

        private async Task TryUnregisterPromotedStagingAsync()
        {
            try
            {
                await _outputLock.UnregisterStagingAsync(StagingRoot).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                RecordCleanupDiagnostic(
                    RetainedStagingRegistrationDiagnosticId,
                    "Committed output retained a staging registration for a later recovery cleanup.");
                System.Diagnostics.Trace.TraceWarning(
                    "LithoSharp committed generated output but retained stale staging registration '{0}': {1}",
                    StagingRoot,
                    exception.Message);
            }
            catch (UnauthorizedAccessException exception)
            {
                RecordCleanupDiagnostic(
                    RetainedStagingRegistrationDiagnosticId,
                    "Committed output retained a staging registration for a later recovery cleanup.");
                System.Diagnostics.Trace.TraceWarning(
                    "LithoSharp committed generated output but retained stale staging registration '{0}': {1}",
                    StagingRoot,
                    exception.Message);
            }
        }

        private async Task PromoteOwnershipStateAsync()
        {
            EnsureOwnershipStatePath(
                _parentRoot,
                _pendingOwnershipStatePath,
                _outputLock.Identity,
                _outputIdentity,
                pending: true);
            EnsureOwnershipStatePath(
                _parentRoot,
                _ownershipStatePath,
                _outputLock.Identity,
                _outputIdentity,
                pending: false);
            var pendingAttributes = GetAttributes(_pendingOwnershipStatePath)
                ?? throw new IOException(
                    $"Pending output ownership state '{_pendingOwnershipStatePath}' is missing.");
            EnsureNotNameSurrogateReparsePoint(
                _pendingOwnershipStatePath,
                pendingAttributes);
            if ((pendingAttributes & FileAttributes.Directory) != 0)
            {
                throw new IOException(
                    $"Pending output ownership state '{_pendingOwnershipStatePath}' is a directory.");
            }

            var currentAttributes = GetAttributes(_ownershipStatePath);
            if (currentAttributes is not null)
            {
                EnsureNotNameSurrogateReparsePoint(
                    _ownershipStatePath,
                    currentAttributes.Value);
                if ((currentAttributes.Value & FileAttributes.Directory) != 0)
                {
                    throw new IOException(
                        $"Output ownership state '{_ownershipStatePath}' is a directory.");
                }
            }

            File.Move(
                _pendingOwnershipStatePath,
                _ownershipStatePath,
                overwrite: true);
            _pendingOwnershipStateRegistered = false;
            try
            {
                await _outputLock.UnregisterOwnershipStateAsync(
                        _pendingOwnershipStatePath)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                RecordCleanupDiagnostic(
                    RetainedOwnershipStateRegistrationDiagnosticId,
                    "Committed output retained an ownership-state registration for a later recovery cleanup.");
                System.Diagnostics.Trace.TraceWarning(
                    "LithoSharp committed generated output but retained stale ownership-state registration '{0}': {1}",
                    _pendingOwnershipStatePath,
                    exception.Message);
            }
        }

        private async Task RollbackPromotedOutputAsync(
            Exception stateException,
            bool restoreBackup)
        {
            try
            {
                await MoveDirectoryWithRetriesAsync(_outputRoot, StagingRoot)
                    .ConfigureAwait(false);
                if (restoreBackup)
                {
                    await MoveDirectoryWithRetriesAsync(_backupRoot, _outputRoot)
                        .ConfigureAwait(false);
                    await _outputLock.UnregisterBackupAsync(_backupRoot)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception rollbackException) when (
                rollbackException is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    "Atomic output ownership-state commit failed and the previous output "
                    + $"could not be restored. The previous output remains at '{_backupRoot}'.",
                    new AggregateException(stateException, rollbackException));
            }

            throw new IOException(
                restoreBackup
                    ? "Atomic output ownership-state commit failed; the previous output was restored."
                    : "Atomic output ownership-state commit failed; the newly promoted output was removed.",
                stateException);
        }

        private async Task DeletePendingOwnershipStateAsync()
        {
            if (!_pendingOwnershipStateRegistered)
            {
                return;
            }

            EnsureOwnershipStatePath(
                _parentRoot,
                _pendingOwnershipStatePath,
                _outputLock.Identity,
                _outputIdentity,
                pending: true);
            var attributes = GetAttributes(_pendingOwnershipStatePath);
            if (attributes is not null)
            {
                EnsureNotNameSurrogateReparsePoint(
                    _pendingOwnershipStatePath,
                    attributes.Value);
                if ((attributes.Value & FileAttributes.Directory) != 0)
                {
                    throw new IOException(
                        $"Pending output ownership state '{_pendingOwnershipStatePath}' is a directory.");
                }

                File.SetAttributes(
                    _pendingOwnershipStatePath,
                    attributes.Value & ~(FileAttributes.ReadOnly | FileAttributes.System));
                File.Delete(_pendingOwnershipStatePath);
            }

            await _outputLock.UnregisterOwnershipStateAsync(_pendingOwnershipStatePath)
                .ConfigureAwait(false);
            _pendingOwnershipStateRegistered = false;
        }

        private async Task RestorePreviousOutputAsync(Exception commitException)
        {
            try
            {
                await MoveDirectoryWithRetriesAsync(_backupRoot, _outputRoot).ConfigureAwait(false);
            }
            catch (IOException rollbackException)
            {
                throw CreateRollbackFailure(commitException, rollbackException);
            }
            catch (UnauthorizedAccessException rollbackException)
            {
                throw CreateRollbackFailure(commitException, rollbackException);
            }

            await _outputLock.UnregisterBackupAsync(_backupRoot).ConfigureAwait(false);
            throw new IOException(
                "Atomic output commit failed; the previous output was restored. "
                + "The platform did not permit the required same-volume directory rename.",
                commitException);
        }

        private IOException CreateRollbackFailure(
            Exception commitException,
            Exception rollbackException) =>
            new(
                $"Atomic output commit failed and the previous output could not be restored. "
                + $"The previous output remains at '{_backupRoot}'.",
                new AggregateException(commitException, rollbackException));

        private async Task CopyDirectoryAsync(
            string sourceRoot,
            string destinationRoot,
            CancellationToken cancellationToken,
            bool includeRootMetadata = false)
        {
            var sourceRootMetadata = FileSystemMetadata.Capture(
                sourceRoot,
                destinationRoot,
                isDirectory: true);
            if (includeRootMetadata)
            {
                _copiedDirectoryMetadata.Add(sourceRootMetadata);
            }

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(sourceRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attributes = File.GetAttributes(entry);
                    EnsureNotNameSurrogateReparsePoint(entry, attributes);
                    var destination = SafeCombine(
                        destinationRoot,
                        Path.GetRelativePath(sourceRoot, entry));
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        CreateSafeDirectory(destinationRoot, destination);
                        _copiedDirectoryMetadata.Add(
                            FileSystemMetadata.Capture(
                                entry,
                                destination,
                                isDirectory: true));
                        await CopyDirectoryAsync(
                                entry,
                                destination,
                                cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }

                    var metadata = FileSystemMetadata.Capture(
                        entry,
                        destination,
                        isDirectory: false);
                    CreateSafeDirectory(destinationRoot, Path.GetDirectoryName(destination)!);
                    try
                    {
                        await using var source = new FileStream(
                            entry,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.Read,
                            bufferSize: 81920,
                            FileOptions.Asynchronous | FileOptions.SequentialScan);
                        EnsureOpenedFilePath(source, entry);
                        await using var target = new FileStream(
                            destination,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None,
                            bufferSize: 81920,
                            FileOptions.Asynchronous);
                        EnsureOpenedFilePath(target, destination);
                        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        metadata.RestoreSourceAccessTime();
                    }

                    _copiedFileMetadata.Add(metadata);
                }
            }
            finally
            {
                sourceRootMetadata.RestoreSourceAccessTime();
            }
        }

        private static void CreateSafeAbsoluteDirectory(string directory)
        {
            var fullPath = Path.GetFullPath(directory);
            var root = Path.GetPathRoot(fullPath)
                ?? throw new InvalidOperationException($"Path '{directory}' has no file system root.");
            var current = root;
            foreach (var segment in fullPath[root.Length..].Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (File.Exists(current))
                {
                    throw new IOException($"Output parent path '{current}' is occupied by a file.");
                }

                if (!Directory.Exists(current))
                {
                    Directory.CreateDirectory(current);
                }

                EnsureNotNameSurrogateReparsePoint(current);
            }
        }

        private static void CreateTransactionDirectory(string path)
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path);
                RestrictTransactionPathToOwner(path, isDirectory: true);
                return;
            }

            Directory.CreateDirectory(
                path,
                UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute);
            RestrictTransactionPathToOwner(path, isDirectory: true);
        }

        internal static void RestrictTransactionPathToOwner(
            string path,
            bool isDirectory)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    path,
                    isDirectory
                        ? UnixFileMode.UserRead
                          | UnixFileMode.UserWrite
                          | UnixFileMode.UserExecute
                        : UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return;
            }

            RestrictWindowsTransactionPathToOwner(path, isDirectory);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static void RestrictWindowsTransactionPathToOwner(
            string path,
            bool isDirectory)
        {
            var owner = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException(
                    "The current Windows identity has no security identifier.");
            var inheritance = isDirectory
                ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
                : InheritanceFlags.None;
            FileSystemSecurity security = isDirectory
                ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            if (!owner.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            {
                security.SetOwner(owner);
            }
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(
                         includeExplicit: true,
                         includeInherited: false,
                         typeof(SecurityIdentifier)))
            {
                security.RemoveAccessRuleSpecific(rule);
            }

            security.AddAccessRule(new FileSystemAccessRule(
                owner,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));
            if (isDirectory)
            {
                new DirectoryInfo(path).SetAccessControl((DirectorySecurity)security);
            }
            else
            {
                new FileInfo(path).SetAccessControl((FileSecurity)security);
            }
        }

        internal static void EnsureTransactionPathIsOwnerRestricted(
            string path,
            bool isDirectory)
        {
            if (!OperatingSystem.IsWindows())
            {
                var expected = isDirectory
                    ? UnixFileMode.UserRead
                      | UnixFileMode.UserWrite
                      | UnixFileMode.UserExecute
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite;
                if (File.GetUnixFileMode(path) != expected)
                {
                    throw new InvalidOperationException(
                        $"Transaction path '{path}' is not restricted to its owner.");
                }

                return;
            }

            EnsureWindowsTransactionPathIsOwnerRestricted(path, isDirectory);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static void EnsureWindowsTransactionPathIsOwnerRestricted(
            string path,
            bool isDirectory)
        {
            var owner = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException(
                    "The current Windows identity has no security identifier.");
            FileSystemSecurity security = isDirectory
                ? new DirectoryInfo(path).GetAccessControl(
                    AccessControlSections.Access | AccessControlSections.Owner)
                : new FileInfo(path).GetAccessControl(
                    AccessControlSections.Access | AccessControlSections.Owner);
            if (!security.AreAccessRulesProtected
                || !owner.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            {
                throw new InvalidOperationException(
                    $"Transaction path '{path}' is not restricted to its owner.");
            }

            var rules = security.GetAccessRules(
                    includeExplicit: true,
                    includeInherited: true,
                    typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToArray();
            if (rules.Length == 0
                || rules.Any(rule =>
                    rule.AccessControlType != AccessControlType.Allow
                    || !owner.Equals(rule.IdentityReference)))
            {
                throw new InvalidOperationException(
                    $"Transaction path '{path}' is not restricted to its owner.");
            }
        }

        private static void PrepareOwnedTreeForDeletion(string root)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    PrepareOwnedTreeForDeletion(entry);
                }
                else
                {
                    RestrictTransactionPathToOwner(entry, isDirectory: false);
                }

                File.SetAttributes(
                    entry,
                    attributes & ~(FileAttributes.ReadOnly | FileAttributes.System));
            }

            RestrictTransactionPathToOwner(root, isDirectory: true);
            var rootAttributes = File.GetAttributes(root);
            File.SetAttributes(
                root,
                rootAttributes & ~(FileAttributes.ReadOnly | FileAttributes.System));
        }

        private static void EnsureTreeContainsNoNameSurrogateReparsePoints(string root)
        {
            EnsureNotNameSurrogateReparsePoint(root);
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                var attributes = File.GetAttributes(entry);
                EnsureNotNameSurrogateReparsePoint(entry, attributes);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    EnsureTreeContainsNoNameSurrogateReparsePoints(entry);
                }
            }
        }

        private void ApplyCopiedMetadata(IReadOnlyCollection<string> modifiedFiles)
        {
            var modifiedPaths = modifiedFiles.ToHashSet(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal);
            foreach (var metadata in _copiedFileMetadata)
            {
                metadata.Apply(
                    preserveTimestamps: !modifiedPaths.Contains(metadata.DestinationPath));
            }

            for (var index = _copiedDirectoryMetadata.Count - 1; index >= 0; index--)
            {
                _copiedDirectoryMetadata[index].Apply();
            }
        }

        private void RestoreCopiedSourceDirectoryMetadata()
        {
            for (var index = _copiedDirectoryMetadata.Count - 1; index >= 0; index--)
            {
                _copiedDirectoryMetadata[index].RestoreSource();
            }
        }

        private async Task RecoverRegisteredTransactionsAsync()
        {
            await RecoverRegisteredOwnershipStatesAsync().ConfigureAwait(false);
            var registeredBackups = _outputLock.RegisteredBackups.ToArray();
            string? restoredBackup = null;
            if (GetAttributes(_outputRoot) is null)
            {
                for (var index = registeredBackups.Length - 1; index >= 0; index--)
                {
                    var backup = registeredBackups[index];
                    EnsureOwnedSiblingPath(
                        _parentRoot,
                        backup,
                        "backup",
                        _outputLock.Identity);
                    if (GetAttributes(backup) is null)
                    {
                        await TryUnregisterRecoveredBackupAsync(backup).ConfigureAwait(false);
                        continue;
                    }

                    EnsureTreeContainsNoNameSurrogateReparsePoints(backup);
                    await MoveDirectoryWithRetriesAsync(backup, _outputRoot).ConfigureAwait(false);
                    await TryUnregisterRecoveredBackupAsync(backup).ConfigureAwait(false);
                    restoredBackup = backup;
                    break;
                }
            }

            foreach (var backup in registeredBackups)
            {
                if (string.Equals(backup, restoredBackup, PathComparison))
                {
                    continue;
                }

                if (GetAttributes(backup) is null)
                {
                    await TryUnregisterRecoveredBackupAsync(backup).ConfigureAwait(false);
                    continue;
                }

                await TryCleanupCommittedBackupAsync(backup).ConfigureAwait(false);
            }

            foreach (var staging in _outputLock.RegisteredStaging.ToArray())
            {
                EnsureOwnedSiblingPath(
                    _parentRoot,
                    staging,
                    "staging",
                    _outputLock.Identity);
                try
                {
                    await DeleteOwnedDirectoryAsync(staging, "staging").ConfigureAwait(false);
                    await _outputLock.UnregisterStagingAsync(staging).ConfigureAwait(false);
                }
                catch (IOException exception)
                {
                    RecordRetainedStaging(staging, exception);
                }
                catch (UnauthorizedAccessException exception)
                {
                    RecordRetainedStaging(staging, exception);
                }
                catch (InvalidOperationException exception)
                {
                    RecordRetainedStaging(staging, exception);
                }
            }
        }

        private async Task RecoverRegisteredOwnershipStatesAsync()
        {
            foreach (var pendingPath in _outputLock.RegisteredOwnershipStates.ToArray())
            {
                EnsureOwnershipStatePath(
                    _parentRoot,
                    pendingPath,
                    _outputLock.Identity,
                    _outputIdentity,
                    pending: true);
                var suffix = GetPendingOwnershipStateSuffix(pendingPath);
                var stagingPath = Path.Combine(
                    _parentRoot,
                    $".lithosharp-staging-{_outputLock.Identity}-{suffix}");
                EnsureOwnedSiblingPath(
                    _parentRoot,
                    stagingPath,
                    "staging",
                    _outputLock.Identity);
                var outputExists = GetAttributes(_outputRoot) is not null;
                var stagingExists = GetAttributes(stagingPath) is not null;
                if (outputExists && !stagingExists)
                {
                    EnsureTreeContainsNoNameSurrogateReparsePoints(_outputRoot);
                    var pendingState = await ReadOwnershipStateAsync(
                            pendingPath,
                            _outputIdentity,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    if (pendingState is not null)
                    {
                        await EnsureOutputMatchesOwnershipStateAsync(pendingState)
                            .ConfigureAwait(false);
                        File.Move(
                            pendingPath,
                            _ownershipStatePath,
                            overwrite: true);
                    }
                    else
                    {
                        var promotedState = await ReadOwnershipStateAsync(
                                _ownershipStatePath,
                                _outputIdentity,
                                CancellationToken.None)
                            .ConfigureAwait(false)
                            ?? throw new InvalidOperationException(
                                $"Registered output ownership state '{pendingPath}' is missing.");
                        await EnsureOutputMatchesOwnershipStateAsync(promotedState)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    DeleteRegisteredOwnershipState(pendingPath);
                }

                try
                {
                    await _outputLock.UnregisterOwnershipStateAsync(pendingPath)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    RecordCleanupDiagnostic(
                        RetainedOwnershipStateRegistrationDiagnosticId,
                        "Committed output retained an ownership-state registration for a later recovery cleanup.");
                    System.Diagnostics.Trace.TraceWarning(
                        "LithoSharp retained stale ownership-state registration '{0}' for a later cleanup attempt: {1}",
                        pendingPath,
                        exception.Message);
                }
            }
        }

        private void RecordRetainedStaging(string staging, Exception exception)
        {
            RecordCleanupDiagnostic(
                RetainedStagingRegistrationDiagnosticId,
                "Committed output retained a staging registration for a later recovery cleanup.");
            TraceRetainedStaging(staging, exception);
        }

        private async Task TryUnregisterRecoveredBackupAsync(string backup)
        {
            try
            {
                await _outputLock.UnregisterBackupAsync(backup).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                RecordRetainedBackup(backup, exception);
            }
        }

        private void RecordCleanupDiagnostic(string id, string message)
        {
            if (_diagnostics.All(diagnostic => diagnostic.Id != id))
            {
                _diagnostics.Add(new SiteDiagnostic(id, SiteDiagnosticSeverity.Warning, message));
            }
        }

        private async Task EnsureOutputMatchesOwnershipStateAsync(
            OutputOwnershipState state)
        {
            foreach (var artifact in state.Artifacts)
            {
                var path = SafeCombine(_outputRoot, artifact.Path);
                var attributes = GetAttributes(path)
                    ?? throw new InvalidOperationException(
                        $"Promoted output is missing generated artifact '{artifact.Path}'.");
                EnsureNotNameSurrogateReparsePoint(path, attributes);
                if ((attributes & FileAttributes.Directory) != 0
                    || !string.Equals(
                        await ComputeFileSha256Async(path, CancellationToken.None)
                            .ConfigureAwait(false),
                        artifact.Sha256,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Promoted output artifact '{artifact.Path}' does not match its ownership state.");
                }
            }
        }

        private static void DeleteRegisteredOwnershipState(string path)
        {
            var attributes = GetAttributes(path);
            if (attributes is null)
            {
                return;
            }

            EnsureNotNameSurrogateReparsePoint(path, attributes.Value);
            if ((attributes.Value & FileAttributes.Directory) != 0)
            {
                throw new InvalidOperationException(
                    $"Registered output ownership state '{path}' is a directory.");
            }

            RestrictTransactionPathToOwner(path, isDirectory: false);
            File.SetAttributes(
                path,
                attributes.Value & ~(FileAttributes.ReadOnly | FileAttributes.System));
            File.Delete(path);
        }

        private static string GetPendingOwnershipStateSuffix(string path)
        {
            var fileName = Path.GetFileName(path);
            var extensionLength = ".json".Length;
            return fileName[(fileName.LastIndexOf('-') + 1)..^extensionLength];
        }

        private static void TraceRetainedStaging(string stagingRoot, Exception exception) =>
            System.Diagnostics.Trace.TraceWarning(
                "LithoSharp retained registered staging directory '{0}' for a later cleanup attempt: {1}",
                stagingRoot,
                exception.Message);

        private static string CreateLockIdentity(string outputRoot)
        {
            if (OperatingSystem.IsWindows())
                outputRoot = NormalizeWindowsCacheNamespacePath(outputRoot);
            var normalizedPath = outputRoot
                .Normalize(NormalizationForm.FormC)
                .ToUpperInvariant();
            return Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)))
                .ToLowerInvariant();
        }

        // Admission must precede public input reads and extension code. A future
        // parent is resolved read-only through its closest existing ancestor.
        internal static string CreateProspectiveOwnershipScope(string parentRoot, string outputName)
        {
            if (Directory.Exists(parentRoot))
                return CreateOwnershipScope(parentRoot, outputName);
            var canonicalParent = CanonicalizeCacheBoundaryPath(parentRoot);
            var prospectiveName = OperatingSystem.IsMacOS()
                ? outputName.Normalize(NormalizationForm.FormD)
                : outputName;
            return NormalizeOutputOwnershipIdentity(Path.Combine(canonicalParent, prospectiveName));
        }

        internal static string CreateOwnershipScope(
            string parentRoot,
            string outputName)
        {
            var canonicalParent = ResolveExistingDirectoryPath(parentRoot);
            var requestedOutput = Path.Combine(canonicalParent, outputName);
            var entries = Directory.EnumerateFileSystemEntries(canonicalParent).ToArray();
            var exact = entries.SingleOrDefault(entry =>
                string.Equals(Path.GetFileName(entry), outputName, StringComparison.Ordinal));
            if (exact is not null)
            {
                return NormalizeOutputOwnershipIdentity(Path.TrimEndingDirectorySeparator(Path.GetFullPath(exact)));
            }

            if (Directory.Exists(requestedOutput))
            {
                var aliases = entries
                    .Where(Directory.Exists)
                    .Where(entry => FileSystemNamesAlias(
                        Path.GetFileName(entry),
                        outputName))
                    .ToArray();
                if (aliases.Length != 1)
                {
                    throw new InvalidOperationException(
                        $"Output path '{requestedOutput}' has an ambiguous physical identity.");
                }

                return NormalizeOutputOwnershipIdentity(Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(aliases[0])));
            }

            var prospectiveName = OperatingSystem.IsMacOS()
                ? outputName.Normalize(NormalizationForm.FormD)
                : outputName;
            return NormalizeOutputOwnershipIdentity(Path.Combine(canonicalParent, prospectiveName));
        }

        // Identity-only normalization: all parent enumeration and output I/O
        // above continue to use their original namespace spelling.
        private static string NormalizeOutputOwnershipIdentity(string identity)
            => OperatingSystem.IsWindows() ? NormalizeWindowsCacheNamespacePath(identity) : identity;

        private static string ResolveExistingDirectoryPath(string path)
        {
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(fullPath)
                ?? throw new InvalidOperationException($"Path '{path}' has no file system root.");
            var current = root;
            foreach (var segment in fullPath[root.Length..].Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var entries = Directory.EnumerateDirectories(current).ToArray();
                var exact = entries.SingleOrDefault(entry =>
                    string.Equals(Path.GetFileName(entry), segment, StringComparison.Ordinal));
                if (exact is not null)
                {
                    current = exact;
                    continue;
                }

                var requested = Path.Combine(current, segment);
                if (!Directory.Exists(requested))
                {
                    throw new DirectoryNotFoundException(
                        $"Output parent directory '{requested}' was not found.");
                }

                var aliases = entries
                    .Where(entry => FileSystemNamesAlias(
                        Path.GetFileName(entry),
                        segment))
                    .ToArray();
                if (aliases.Length != 1)
                {
                    throw new InvalidOperationException(
                        $"Output parent path '{requested}' has an ambiguous physical identity.");
                }

                current = aliases[0];
            }

            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
        }

        private static bool FileSystemNamesAlias(string left, string right)
        {
            if (OperatingSystem.IsWindows())
            {
                return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            }

            if (OperatingSystem.IsMacOS())
            {
                return string.Equals(
                    left.Normalize(NormalizationForm.FormD),
                    right.Normalize(NormalizationForm.FormD),
                    StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(left, right, StringComparison.Ordinal);
        }

        internal static string CreateOutputIdentity(string canonicalOutputRoot) =>
            Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(canonicalOutputRoot)));

        private static string ArtifactPathIdentity(string relativePath)
        {
            var identity = relativePath.Normalize(NormalizationForm.FormC);
            return OperatingSystem.IsWindows()
                ? identity.ToUpperInvariant()
                : identity;
        }

        private static void EnsureOwnershipStatePath(
            string parentRoot,
            string path,
            string lockIdentity,
            string outputIdentity,
            bool pending)
        {
            var fullPath = Path.GetFullPath(path);
            var fileName = Path.GetFileName(fullPath);
            var validName = pending
                ? IsPendingOwnershipStateName(
                    fileName,
                    lockIdentity,
                    outputIdentity)
                : string.Equals(
                    fileName,
                    $".lithosharp-ownership-{lockIdentity}-{outputIdentity}.json",
                    StringComparison.Ordinal);
            if (!string.Equals(
                    NormalizePathComparisonIdentity(Path.GetDirectoryName(fullPath)!),
                    NormalizePathComparisonIdentity(parentRoot),
                    PathComparison)
                || !validName)
            {
                throw new InvalidOperationException(
                    $"Refusing to operate on unresolved output ownership state path '{path}'.");
            }
        }

        private static bool IsPendingOwnershipStateName(
            string fileName,
            string lockIdentity,
            string outputIdentity)
        {
            var prefix =
                $".lithosharp-ownership-pending-{lockIdentity}-{outputIdentity}-";
            if (!fileName.StartsWith(prefix, StringComparison.Ordinal)
                || !fileName.EndsWith(".json", StringComparison.Ordinal))
            {
                return false;
            }

            var suffix = fileName[prefix.Length..^".json".Length];
            return suffix.Length == 32
                   && suffix.All(static character =>
                       character is >= '0' and <= '9' or >= 'a' and <= 'f');
        }

        private static void EnsureOwnedSiblingPath(
            string parentRoot,
            string path,
            string kind,
            string lockIdentity)
        {
            var fullPath = Path.GetFullPath(path);
            var expectedPrefix =
                $".lithosharp-{kind}-{lockIdentity}-";
            if (!string.Equals(
                    NormalizePathComparisonIdentity(Path.GetDirectoryName(fullPath)!),
                    NormalizePathComparisonIdentity(parentRoot),
                    PathComparison)
                || !Path.GetFileName(fullPath).StartsWith(
                    expectedPrefix,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Refusing to operate on unresolved {kind} path '{path}'.");
            }
        }

        /// <summary>
        /// Restores owner-write on an owned directory so rename() accepts it.
        /// Linux renames read-only directories, but macOS returns EACCES without
        /// owner-write on the moved directory itself (verified on macos-15).
        /// Only the top directory needs the bit; contents are untouched.
        /// </summary>
        private static void EnsureOwnedDirectoryIsRenamable(string path)
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            var mode = File.GetUnixFileMode(path);
            if ((mode & UnixFileMode.UserWrite) == 0)
            {
                File.SetUnixFileMode(path, mode | UnixFileMode.UserWrite);
            }
        }

        private static async Task MoveDirectoryWithRetriesAsync(string source,
            string destination)
        {
            // Directory.Move compares roots before reaching Win32. Equivalent
            // ordinary and extended roots must use one spelling for this move.
            if (OperatingSystem.IsWindows()
                && source.StartsWith(@"\\?\", StringComparison.Ordinal)
                    != destination.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                source = NormalizeWindowsCacheNamespacePath(source);
                destination = NormalizeWindowsCacheNamespacePath(destination);
            }

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Move(source, destination);
                    return;
                }
                catch (IOException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }
                catch (UnauthorizedAccessException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }

                await Task.Delay(WindowsFileLockRetryDelay).ConfigureAwait(false);
            }
        }

        private static async Task DeleteDirectoryWithRetriesAsync(string path)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Delete(path, recursive: true);
                    return;
                }
                catch (IOException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }
                catch (UnauthorizedAccessException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }

                await Task.Delay(WindowsFileLockRetryDelay).ConfigureAwait(false);
            }
        }

        private static async Task MoveFileWithRetriesAsync(
            string source,
            string destination,
            bool overwrite)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(source, destination, overwrite);
                    return;
                }
                catch (IOException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }
                catch (UnauthorizedAccessException) when (
                    OperatingSystem.IsWindows()
                    && attempt < WindowsFileLockRetryCount)
                {
                }

                await Task.Delay(WindowsFileLockRetryDelay).ConfigureAwait(false);
            }
        }

        private sealed class OutputLock : IAsyncDisposable
        {
            private readonly FileStream _stream;
            private readonly List<TransactionRegistration> _registeredBackups;
            private readonly List<TransactionRegistration> _registeredStaging;
            private readonly List<TransactionRegistration> _registeredOwnershipStates;
            private readonly string _scope;

            private OutputLock(
                FileStream stream,
                string identity,
                string scope,
                TransactionState state)
            {
                _stream = stream;
                Identity = identity;
                _scope = scope;
                _registeredBackups = state.Backups;
                _registeredStaging = state.Staging;
                _registeredOwnershipStates = state.OwnershipStates;
            }

            public string Identity { get; }

            public IReadOnlyList<string> RegisteredBackups =>
                _registeredBackups
                    .Where(registration => ScopeMatches(registration.Scope))
                    .Select(registration => registration.Path)
                    .ToArray();

            public IReadOnlyList<string> RegisteredStaging =>
                _registeredStaging
                    .Where(registration => ScopeMatches(registration.Scope))
                    .Select(registration => registration.Path)
                    .ToArray();

            public IReadOnlyList<string> RegisteredOwnershipStates =>
                _registeredOwnershipStates
                    .Where(registration => ScopeMatches(registration.Scope))
                    .Select(registration => registration.Path)
                    .ToArray();

            public static async Task<OutputLock> AcquireAsync(
                string lockPath,
                string identity,
                string scope,
                CancellationToken cancellationToken)
            {
                PrepareWindowsLockFile(lockPath);
                var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                IOException? lastContention = null;
                while (System.Diagnostics.Stopwatch.GetElapsedTime(startedAt)
                       < LockAcquisitionTimeout)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attributes = GetAttributes(lockPath);
                    if (attributes is not null)
                    {
                        if ((attributes.Value & FileAttributes.Directory) != 0)
                        {
                            throw new IOException(
                                $"Output transaction lock path '{lockPath}' is a directory.");
                        }

                        EnsureNotNameSurrogateReparsePoint(lockPath, attributes.Value);
                    }

                    FileStream? stream = null;
                    try
                    {
                        stream = CreateLockStream(lockPath);
                        EnsureOpenedFilePath(stream, lockPath);
                        if (!OperatingSystem.IsWindows())
                        {
                            RestrictTransactionPathToOwner(
                                lockPath,
                                isDirectory: false);
                        }

                        return new OutputLock(
                            stream,
                            identity,
                            scope,
                            ReadTransactionState(stream, scope));
                    }
                    catch (IOException exception)
                    {
                        stream?.Dispose();
                        lastContention = exception;
                    }
                    catch (InvalidOperationException)
                    {
                        stream?.Dispose();
                        throw;
                    }

                    await Task.Delay(LockRetryDelay, cancellationToken).ConfigureAwait(false);
                }

                throw new TimeoutException(
                    $"Timed out acquiring the output transaction lock for '{lockPath}'.",
                    lastContention);
            }

            private static void PrepareWindowsLockFile(string lockPath)
            {
                if (!OperatingSystem.IsWindows() || GetAttributes(lockPath) is not null)
                {
                    return;
                }

                try
                {
                    using (new FileStream(
                               lockPath,
                               FileMode.CreateNew,
                               FileAccess.ReadWrite,
                               FileShare.None))
                    {
                    }
                }
                catch (IOException) when (GetAttributes(lockPath) is not null)
                {
                    return;
                }

                RestrictTransactionPathToOwner(lockPath, isDirectory: false);
            }

            public async Task RegisterBackupAsync(string backupRoot)
            {
                if (!_registeredBackups.Any(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == backupRoot))
                {
                    _registeredBackups.Add(new TransactionRegistration(_scope, backupRoot));
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public async Task UnregisterBackupAsync(string backupRoot)
            {
                if (_registeredBackups.RemoveAll(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == backupRoot) > 0)
                {
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public async Task RegisterStagingAsync(string stagingRoot)
            {
                if (!_registeredStaging.Any(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == stagingRoot))
                {
                    _registeredStaging.Add(new TransactionRegistration(_scope, stagingRoot));
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public async Task UnregisterStagingAsync(string stagingRoot)
            {
                if (_registeredStaging.RemoveAll(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == stagingRoot) > 0)
                {
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public async Task RegisterOwnershipStateAsync(string pendingStatePath)
            {
                if (!_registeredOwnershipStates.Any(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == pendingStatePath))
                {
                    _registeredOwnershipStates.Add(
                        new TransactionRegistration(_scope, pendingStatePath));
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public async Task UnregisterOwnershipStateAsync(string pendingStatePath)
            {
                if (_registeredOwnershipStates.RemoveAll(registration =>
                        ScopeMatches(registration.Scope)
                        && registration.Path == pendingStatePath) > 0)
                {
                    await PersistAsync().ConfigureAwait(false);
                }
            }

            public ValueTask DisposeAsync()
            {
                _stream.Dispose();
                return ValueTask.CompletedTask;
            }

            private bool ScopeMatches(string scope) =>
                string.Equals(
                    scope,
                    _scope,
                    StringComparison.Ordinal);

            private static FileStream CreateLockStream(string lockPath)
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    BufferSize = 4096,
                    Options = FileOptions.Asynchronous | FileOptions.WriteThrough
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode =
                        UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                return new FileStream(lockPath, options);
            }

            private static TransactionState ReadTransactionState(
                FileStream stream,
                string currentScope)
            {
                stream.Position = 0;
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true,
                    leaveOpen: true);
                var backups = new List<TransactionRegistration>();
                var staging = new List<TransactionRegistration>();
                var ownershipStates = new List<TransactionRegistration>();
                foreach (var line in reader.ReadToEnd()
                    .Split(
                        ['\r', '\n'],
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (line.StartsWith("S|", StringComparison.Ordinal))
                    {
                        staging.Add(DecodeRegistration(line[2..], currentScope));
                    }
                    else if (line.StartsWith("B|", StringComparison.Ordinal))
                    {
                        backups.Add(DecodeRegistration(line[2..], currentScope));
                    }
                    else if (line.StartsWith("O|", StringComparison.Ordinal))
                    {
                        ownershipStates.Add(
                            DecodeRegistration(line[2..], currentScope));
                    }
                    else
                    {
                        backups.Add(new TransactionRegistration(currentScope, line));
                    }
                }

                return new TransactionState(
                    backups.Distinct().ToList(),
                    staging.Distinct().ToList(),
                    ownershipStates.Distinct().ToList());
            }

            private async Task PersistAsync()
            {
                var contents = string.Join(
                    '\n',
                    _registeredBackups.Select(registration =>
                            $"B|{EncodeRegisteredPath(registration.Scope)}|{EncodeRegisteredPath(registration.Path)}")
                        .Concat(_registeredStaging.Select(registration =>
                            $"S|{EncodeRegisteredPath(registration.Scope)}|{EncodeRegisteredPath(registration.Path)}"))
                        .Concat(_registeredOwnershipStates.Select(registration =>
                            $"O|{EncodeRegisteredPath(registration.Scope)}|{EncodeRegisteredPath(registration.Path)}")));
                if (contents.Length > 0)
                {
                    contents += '\n';
                }

                var bytes = Encoding.UTF8.GetBytes(contents);
                _stream.Position = 0;
                _stream.SetLength(0);
                await _stream.WriteAsync(bytes).ConfigureAwait(false);
                await _stream.FlushAsync().ConfigureAwait(false);
                _stream.Flush(flushToDisk: true);
            }

            private static string EncodeRegisteredPath(string path) =>
                Convert.ToBase64String(Encoding.UTF8.GetBytes(path));

            private static TransactionRegistration DecodeRegistration(
                string value,
                string currentScope)
            {
                var separator = value.IndexOf('|');
                return separator < 0
                    ? new TransactionRegistration(
                        currentScope,
                        DecodeRegisteredPath(value))
                    : new TransactionRegistration(
                        DecodeRegisteredPath(value[..separator]),
                        DecodeRegisteredPath(value[(separator + 1)..]));
            }

            private static string DecodeRegisteredPath(string value) =>
                Encoding.UTF8.GetString(Convert.FromBase64String(value));

            private sealed record TransactionState(
                List<TransactionRegistration> Backups,
                List<TransactionRegistration> Staging,
                List<TransactionRegistration> OwnershipStates);

            private sealed record TransactionRegistration(
                string Scope,
                string Path);
        }

        private sealed record FileSystemMetadata(
            string SourcePath,
            string DestinationPath,
            bool IsDirectory,
            FileAttributes Attributes,
            DateTime CreationTimeUtc,
            DateTime LastAccessTimeUtc,
            DateTime LastWriteTimeUtc,
            UnixFileMode? UnixMode,
            byte[]? WindowsSecurityDescriptor)
        {
            public static FileSystemMetadata Capture(
                string sourcePath,
                string destinationPath,
                bool isDirectory)
            {
                var attributes = File.GetAttributes(sourcePath);
                FileSystemInfo sourceInfo = isDirectory
                    ? new DirectoryInfo(sourcePath)
                    : new FileInfo(sourcePath);
                sourceInfo.Refresh();
                return new(
                    sourcePath,
                    destinationPath,
                    isDirectory,
                    attributes,
                    sourceInfo.CreationTimeUtc,
                    sourceInfo.LastAccessTimeUtc,
                    sourceInfo.LastWriteTimeUtc,
                    OperatingSystem.IsWindows()
                        ? null
                        : File.GetUnixFileMode(sourcePath),
                    CaptureWindowsSecurityDescriptor(sourcePath, isDirectory));
            }

            public void Apply(bool preserveTimestamps = true)
            {
                ApplyTo(
                    DestinationPath,
                    applyWindowsSecurity: true,
                    preserveTimestamps);
            }

            public void RestoreSource()
            {
                ApplyTo(
                    SourcePath,
                    applyWindowsSecurity: false,
                    preserveTimestamps: true);
            }

            private void ApplyTo(
                string path,
                bool applyWindowsSecurity,
                bool preserveTimestamps)
            {
                if (!OperatingSystem.IsWindows() && UnixMode is not null)
                {
                    File.SetUnixFileMode(path, UnixMode.Value);
                }

                if (preserveTimestamps && IsDirectory)
                {
                    Directory.SetCreationTimeUtc(path, CreationTimeUtc);
                    Directory.SetLastAccessTimeUtc(path, LastAccessTimeUtc);
                    Directory.SetLastWriteTimeUtc(path, LastWriteTimeUtc);
                }
                else if (preserveTimestamps)
                {
                    File.SetCreationTimeUtc(path, CreationTimeUtc);
                    File.SetLastAccessTimeUtc(path, LastAccessTimeUtc);
                    File.SetLastWriteTimeUtc(path, LastWriteTimeUtc);
                }

                File.SetAttributes(path, Attributes);
                if (applyWindowsSecurity && WindowsSecurityDescriptor is not null)
                {
                    ApplyWindowsSecurityDescriptor(
                        path,
                        IsDirectory,
                        WindowsSecurityDescriptor);
                }
            }

            public void RestoreSourceAccessTime()
            {
                if (IsDirectory)
                {
                    Directory.SetLastAccessTimeUtc(SourcePath, LastAccessTimeUtc);
                }
                else
                {
                    File.SetLastAccessTimeUtc(SourcePath, LastAccessTimeUtc);
                }
            }

            private static byte[]? CaptureWindowsSecurityDescriptor(
                string path,
                bool isDirectory)
            {
                if (!OperatingSystem.IsWindows())
                {
                    return null;
                }

                const AccessControlSections sections =
                    AccessControlSections.Access
                    | AccessControlSections.Owner
                    | AccessControlSections.Group;
                FileSystemSecurity security = isDirectory
                    ? new DirectoryInfo(path).GetAccessControl(sections)
                    : new FileInfo(path).GetAccessControl(sections);
                return security.GetSecurityDescriptorBinaryForm();
            }

            private static void ApplyWindowsSecurityDescriptor(
                string path,
                bool isDirectory,
                byte[] securityDescriptor)
            {
                if (!OperatingSystem.IsWindows())
                {
                    return;
                }

                if (isDirectory)
                {
                    var security = new DirectorySecurity();
                    security.SetSecurityDescriptorBinaryForm(
                        securityDescriptor,
                        AccessControlSections.Access);
                    new DirectoryInfo(path).SetAccessControl(security);
                }
                else
                {
                    var fileSecurity = new FileSecurity();
                    fileSecurity.SetSecurityDescriptorBinaryForm(
                        securityDescriptor,
                        AccessControlSections.Access);
                    new FileInfo(path).SetAccessControl(fileSecurity);
                }

                var expected = new RawSecurityDescriptor(securityDescriptor, 0);
                FileSystemSecurity current = isDirectory
                    ? new DirectoryInfo(path).GetAccessControl(
                        AccessControlSections.Owner | AccessControlSections.Group)
                    : new FileInfo(path).GetAccessControl(
                        AccessControlSections.Owner | AccessControlSections.Group);
                var changed = false;
                if (expected.Owner is not null
                    && !expected.Owner.Equals(current.GetOwner(typeof(SecurityIdentifier))))
                {
                    current.SetOwner(expected.Owner);
                    changed = true;
                }

                if (expected.Group is not null
                    && !expected.Group.Equals(current.GetGroup(typeof(SecurityIdentifier))))
                {
                    current.SetGroup(expected.Group);
                    changed = true;
                }

                if (!changed)
                {
                    return;
                }

                if (isDirectory)
                {
                    new DirectoryInfo(path).SetAccessControl((DirectorySecurity)current);
                }
                else
                {
                    new FileInfo(path).SetAccessControl((FileSecurity)current);
                }
            }
        }
    }

    private static string BuildGoogleAnalyticsSnippet(RenderContext configuration)
    {
        var measurementId = ResolveGoogleAnalyticsMeasurementId(configuration);
        if (string.IsNullOrWhiteSpace(measurementId))
        {
            return string.Empty;
        }

        var normalizedMeasurementId = measurementId.Trim();
        if (!AnalyticsMeasurementIdRegex().IsMatch(normalizedMeasurementId))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"<script async src=\"https://www.googletagmanager.com/gtag/js?id={normalizedMeasurementId}\"></script>");
        builder.AppendLine("<script>");
        builder.AppendLine("  window.dataLayer = window.dataLayer || [];");
        builder.AppendLine("  function gtag(){dataLayer.push(arguments);}");
        builder.AppendLine("  gtag('js', new Date());");
        builder.AppendLine($"  gtag('config', {JsonSerializer.Serialize(normalizedMeasurementId)});");
        builder.Append("</script>");
        return builder.ToString();
    }

    private static string ResolveGoogleAnalyticsMeasurementId(RenderContext configuration)
    {
        if (!string.IsNullOrWhiteSpace(configuration.Site.GoogleAnalyticsMeasurementId))
        {
            return configuration.Site.GoogleAnalyticsMeasurementId.Trim();
        }

        var fromEnvironment = Environment.GetEnvironmentVariable("GA_MEASUREMENT_ID");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment.Trim();
        }

        fromEnvironment = Environment.GetEnvironmentVariable("GOOGLE_ANALYTICS_MEASUREMENT_ID");
        return string.IsNullOrWhiteSpace(fromEnvironment) ? string.Empty : fromEnvironment.Trim();
    }

    private static string BuildFaviconLinks(RenderContext configuration)
    {
        if (!configuration.HasFaviconAssets)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"              <link rel=\"icon\" type=\"image/x-icon\" sizes=\"any\" href=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.Favicon("favicon.ico")))}\">");
        foreach (var (fileName, sizes) in PngFaviconAssets)
        {
            builder.AppendLine($"              <link rel=\"icon\" type=\"image/png\" sizes=\"{sizes}\" href=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.Favicon(fileName)))}\">");
        }

        builder.AppendLine($"              <link rel=\"apple-touch-icon\" sizes=\"180x180\" href=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.Favicon("apple-touch-icon.png")))}\">");
        builder.Append($"              <link rel=\"manifest\" href=\"{Html.Encode(configuration.Routes.PublicPath(configuration.Routes.WebManifest))}\">");
        return builder.ToString();
    }

    private static string BuildHomeIconSvg() => """
        <svg aria-hidden="true" viewBox="0 0 24 24">
          <path d="M4.5 10.5L12 4.5l7.5 6v8.25a.75.75 0 0 1-.75.75h-4.5a.75.75 0 0 1-.75-.75V15a1.5 1.5 0 0 0-3 0v3.75a.75.75 0 0 1-.75.75h-4.5a.75.75 0 0 1-.75-.75z" />
        </svg>
        """;

    private static string BuildMenuIconSvg() => """
        <svg aria-hidden="true" viewBox="0 0 24 24">
          <path d="M4.5 7.5h15M4.5 12h15M4.5 16.5h15" />
        </svg>
        """;

    private static string BuildWebManifest(RenderContext configuration)
    {
        var manifest = new
        {
            name = configuration.Site.Title,
            short_name = configuration.Site.Title,
            description = configuration.Site.Description,
            start_url = configuration.Routes.PublicPath(configuration.Routes.Home),
            scope = configuration.Routes.PublicPath(configuration.Routes.Root),
            display = "standalone",
            background_color = configuration.Theme.ThemeColor,
            theme_color = configuration.Theme.ThemeColor,
            icons = ManifestIconAssets.Select(asset => new
            {
                src = configuration.Routes.PublicPath(configuration.Routes.Favicon(asset.FileName)),
                sizes = asset.Sizes,
                type = "image/png"
            })
        };

        return JsonSerializer.Serialize(manifest, WebManifestSerializerOptions);
    }

    private static string BuildDocsCss(RenderContext configuration) =>
        BuildBaseCss(configuration.Theme.EnableThemeSwitching).Replace("__LITHOSHARP_BRAND_PREFIX__", configuration.Theme.BrandPrefix, StringComparison.Ordinal) + """

        @layer layout {
          .docs-body {
            min-block-size: 100svh; display: flex; flex-direction: column;
            font-family: system-ui, "Segoe UI", "Yu Gothic UI", sans-serif;
            background: var(--surface);
            line-height: 1.75;
          }
          .docs-header,
          .docs-shell,
          .docs-footer {
            inline-size: 100%;
            margin-inline: auto;
          }
          .docs-header {
            inline-size: 100%;
            min-block-size: 4.25rem;
            padding-inline: 1.25rem;
            display: flex;
            justify-content: space-between;
            align-items: center;
            position: sticky;
            inset-block-start: 0;
            z-index: 20;
            border-block-end: 1px solid var(--border);
            background: var(--surface);
            border-block-start: 3px solid var(--accent);
            gap: 1rem;
          }
          .docs-body > .docs-header, .docs-body > .docs-footer { flex: 0 0 auto; }
          .docs-shell {
            flex: 1 0 auto; min-block-size: 0;
            display: grid;
            grid-template-columns: var(--docs-sidebar-width, 16rem) minmax(0, 1fr) minmax(12rem, 15rem);
            gap: clamp(1.5rem, 3vw, 3rem);
            align-items: start;
            padding: 3rem 1.25rem 4rem;
          }
          .docs-main {
            inline-size: 100%;
            min-inline-size: 0;
          }
          .docs-sidebar {
            position: sticky;
            inset-block-start: calc(var(--docs-header-height, 4.25rem) + 1.5rem);
            max-block-size: max(8rem, calc(100svh - var(--docs-header-height, 4.25rem) - var(--docs-footer-height, 6.25rem) - var(--docs-shell-block-spacing, 7rem)));
            overflow-y: auto;
            padding-inline-end: 1rem;
            border-inline-end: 1px solid var(--border);
          }
          .docs-footer {
            padding: 1.5rem 1.25rem 3rem;
            color: var(--muted);
            border-block-start: 1px solid var(--border);
          }
        }

        @layer components {
          .docs-skip-link {
            position: fixed;
            inset-block-start: 0.5rem;
            inset-inline-start: 1rem;
            z-index: 30;
            padding: 0.65rem 1rem;
            color: var(--accent-contrast);
            background: var(--accent);
            border-radius: 0.4rem;
            transform: translateY(-150%);
          }
          .docs-skip-link:focus { transform: none; }
          .docs-body :focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
          .docs-content { overflow-wrap: anywhere; }
          .docs-content :where(h1, h2, h3, h4, h5, h6) {
            color: var(--text);
            scroll-margin-block-start: calc(var(--docs-header-height, 4.25rem) + 1.75rem);
          }
          .docs-content :where(img, video) { max-inline-size: 100%; height: auto; }
          .docs-content table { display: block; overflow-x: auto; border-collapse: collapse; }
          .docs-content :where(th, td) { padding: 0.65rem 1rem; border: 1px solid var(--border); }
          .docs-content th { background: var(--panel); }
          .docs-body :where(pre, code) { color: var(--text); border-radius: 0.2rem; }
          .docs-body :where(h1, h2, h3, h4) { color: var(--text); }
          .docs-body :where(.surface, .hero, .card, .source, .post, .archive-panel) {
            background: var(--panel);
            box-shadow: none;
          }
          .docs-body #search-input { background: var(--panel); color: var(--text); }
          .docs-body .card :where(a, mark) { color: var(--text); }
          .docs-header-actions { display: flex; gap: 0.5rem; flex-shrink: 0; }
          .docs-header-with-search { flex-wrap: wrap; position: static; }
          .docs-enhanced .docs-header-with-search { position: sticky; }
          .docs-header-with-search .docs-header-actions {
            flex: 1 1 18rem;
            min-inline-size: 0;
            flex-wrap: wrap;
            align-items: center;
          }
          .docs-header .site-header-search { flex: 1 1 12rem; min-inline-size: 0; max-inline-size: 32rem; position: relative; }
          .docs-header .site-header-search input { inline-size:100%; min-inline-size:0; }
          .site-autocomplete-panel { position:absolute; inset-inline:0; inset-block-start:calc(100% + .35rem); z-index:30; padding:.5rem; background:var(--surface); border:1px solid var(--border); border-radius:var(--radius); max-block-size:min(60svh,32rem); overflow-y:auto; overscroll-behavior:contain; }
          .site-autocomplete-panel[hidden] { display:none; }
          .site-autocomplete-panel :is([data-results],article,a,p) { min-inline-size:0; max-inline-size:100%; white-space:normal; overflow-wrap:anywhere; }
          .site-autocomplete-panel [role=status] { font-size:.8rem; color:var(--muted); margin:.35rem .5rem; }
          .site-autocomplete-panel article { padding:0; border-radius:var(--radius); cursor:pointer; }
          .site-autocomplete-panel article:has([aria-selected=true]), .site-autocomplete-panel article:hover { background:var(--panel-strong); }
          .site-autocomplete-panel a { display:block; padding:.65rem .75rem; color:var(--text); font-weight:650; text-decoration:none; }
          .site-autocomplete-panel p { margin:.25rem 0 0; color:var(--muted); font-size:.85rem; line-height:1.5; overflow-wrap:anywhere; }
          .site-autocomplete-panel article p { font-weight:400; display:-webkit-box; -webkit-box-orient:vertical; -webkit-line-clamp:2; overflow:hidden; }
          .site-autocomplete-panel mark { background:transparent; color:var(--accent); font-weight:700; }
          .docs-content:has(> .api-category-grid) { max-inline-size:none; margin-inline:0; }
        .api-category-grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(100%,22rem),1fr)); gap:1rem; align-items:start; margin-block:1.5rem; }
        .api-category-card { margin:0; border:1px solid var(--border); border-radius:.6rem; background:var(--surface); overflow:hidden; scroll-margin-top:6rem; }
        .api-category-card > summary { cursor:pointer; padding:1rem; display:flex; align-items:center; gap:.75rem; list-style:none; }
        .api-category-card > summary::-webkit-details-marker { display:none; }
        .api-category-card > summary::before { content:''; flex:none; inline-size:.4rem; block-size:.4rem; border-inline-end:2px solid var(--muted); border-block-end:2px solid var(--muted); transform:rotate(-45deg); margin-inline-end:.25rem; }
        .api-category-card[open] > summary::before { transform:rotate(45deg); }
        .api-category-card > summary:hover { background:var(--panel); }
        .api-category-card > summary:focus-visible { outline:2px solid var(--accent); outline-offset:-3px; }
        .docs-content .api-category-card > summary h2 { flex:1; min-inline-size:0; margin:0; padding:0; border:0; font-size:1rem; line-height:1.5; overflow-wrap:anywhere; }
        .api-category-count { white-space:nowrap; color:var(--muted); font-size:.8rem; }
        .api-category-card .api-type-list { margin:0; padding:0 1rem 1rem; list-style:none; }
        .api-type-list > li { padding:.75rem 0; border-block-start:1px solid var(--border); }
        .api-type-list > li > p { margin:.3rem 0 0; color:var(--muted); font-size:.85rem; line-height:1.5; }
        .api-type-list a { overflow-wrap:anywhere; }
        .api-category-navigation { display:flex; flex-wrap:wrap; list-style:none; gap:.5rem; padding:0; }
          .api-category-navigation a { display:block; padding:.4rem .7rem; border:1px solid var(--border); border-radius:.35rem; text-decoration:none; }
          .api-category { margin-block:2rem; }
          .api-table-scroll { max-inline-size:100%; overflow-x:auto; }
          .api-member-table { inline-size:100%; border-collapse:collapse; display:table; }
          .api-member-table :is(th,td) { padding:.65rem .8rem; text-align:start; vertical-align:top; border-block-end:1px solid var(--border); }
          .api-breadcrumbs ol { display:flex; flex-wrap:wrap; gap:.5rem; list-style:none; padding:0; font-size:.85rem; }
          .api-breadcrumbs li+li::before { content:'/'; margin-inline-end:.5rem; color:var(--muted); }
          .api-deprecated { color:var(--muted); font-size:.8rem; }
          .docs-nav-topic > summary { display: block; cursor: pointer; padding: 0.5rem 0.75rem; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
          .docs-nav-topic > summary::-webkit-details-marker { display:none; }
          .docs-nav-topic > summary::before { content:'▸'; display:inline-block; inline-size:1rem; margin-inline-end:.25rem; }
          .docs-nav-topic[open] > summary::before { content:'▾'; }
          .docs-nav-list, .docs-nav-list :is(li,ul,details) { min-inline-size:0; }
          .docs-nav-link { white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          .docs-sidebar-resizer { position:absolute; inset-inline-end:-4px; inset-block:0; inline-size:9px; cursor:col-resize; touch-action:none; z-index:5; }
          .docs-sidebar-resizer:hover, .docs-sidebar-resizer:focus-visible { background:var(--accent); opacity:.6; }
          .docs-sidebar-resizing { cursor:col-resize; user-select:none; }
          .docs-sidebar-resizer[hidden] { display:none; }
          @media(max-width:52rem) { .docs-sidebar-resizer { display:none; } }
          .docs-nav-topic[open] > summary { color: var(--accent); }
          .docs-hero.docs-hero-compact { padding: 1rem; }
          .docs-hero.docs-hero-compact h1 { font-size: clamp(1.75rem, 4vw, 2.5rem); }
          .docs-topic-cards { display: grid; gap: 1rem; margin-block-start: 2rem; }
          .docs-topic-card { min-inline-size: 0; padding: 1rem; border: 1px solid var(--border); border-radius: var(--radius); }
          .docs-content .docs-topic-card h2 { margin-block: 0 0.5rem; padding: 0; border: 0; }
          .docs-brand {
            display: inline-flex;
            align-items: center;
            gap: 0.75rem;
            min-inline-size: 0;
            overflow-wrap: anywhere;
            color: var(--text);
            font-size: 1.15rem;
            font-weight: 750;
            text-decoration: none;
          }
          .docs-brand::before {
            content: "";
            flex: 0 0 1.4rem;
            inline-size: 1.4rem;
            block-size: 1.6rem;
            border: 1px solid var(--accent);
            border-inline-start-width: 0.4rem;
            box-shadow: inset 0 -0.35rem var(--surface), inset 0 -0.45rem var(--accent);
            transform: skewY(-12deg);
          }
          .docs-menu-toggle {
            display: none;
            padding: 0.45rem 0.8rem;
            color: var(--text);
            background: var(--panel);
            border: 1px solid var(--border);
            border-radius: 0.2rem;
            cursor: pointer;
          }
          .docs-nav-list,
          .docs-nav-list ul {
            display: grid;
            gap: 0.12rem;
          }
          .docs-nav-list ul {
            margin: 0.25rem 0 0.5rem 0.7rem;
            padding-inline-start: 0.7rem;
            border-inline-start: 0;
          }
          .docs-nav-folder > span {
            display: block;
            margin: 1rem 0 0.5rem;
            color: var(--text);
            font-size: 0.78rem;
            font-weight: 700;
            letter-spacing: 0.04em;
            text-transform: uppercase;
          }
          .docs-nav-folder.is-ancestor > span {
            color: var(--accent);
          }
          .docs-nav-link {
            display: block;
            padding: 0.5rem 0.75rem;
            color: var(--muted);
            border-radius: 0;
            text-decoration: none;
          }
          .docs-nav-link:hover,
          .docs-nav-link:focus-visible {
            color: var(--text);
            background: var(--panel);
          }
          .docs-nav-link.is-current {
            color: var(--accent);
            font-weight: 600;
            background: var(--panel);
            box-shadow: inset 2px 0 var(--accent);
          }
          .docs-content {
            inline-size: min(100%, 48rem);
            margin-inline: auto;
          }
          .docs-content h1 {
            margin-block: 0 1rem;
            font-family: inherit;
            font-weight: 700;
            font-size: clamp(1.75rem, 3vw, 2.5rem);
            line-height: 1.3;
            letter-spacing: -0.02em;
          }
          .docs-content h1::before {
            content: "";
            display: block;
            inline-size: 3rem;
            block-size: 3px;
            margin-block-end: 1.5rem;
            background: var(--accent);
          }
          .docs-content h2 {
            margin-block: 2.5rem 0.8rem;
            padding-block-start: 1.25rem;
            border-block-start: 1px solid var(--border);
            font-size: 1.4rem;
            font-weight: 600;
          }
          .docs-content h3 {
            margin-block: 1.8rem 0.6rem;
          }
          .docs-content :where(p, ul, ol, blockquote, pre) {
            margin-block: 1rem;
          }
          .docs-content :where(ul, ol) {
            padding-inline-start: 1.5rem;
          }
          .docs-content ul {
            list-style: disc;
          }
          .docs-content ol {
            list-style: decimal;
          }
          .docs-content li + li {
            margin-block-start: 0.35rem;
          }
          .docs-content blockquote {
            padding-inline-start: 1rem;
            color: var(--muted);
            border-inline-start: 0.25rem solid var(--accent);
          }
          .docs-description {
            color: var(--muted);
            font-size: 1.1rem;
          }
          .docs-hero {
            padding: clamp(2rem, 7vw, 5rem);
            border: 1px solid var(--border);
            border-radius: var(--radius);
            border-inline-start: 3px solid var(--accent);
            background: var(--panel);
          }
          .docs-hero h1 {
            margin-block: 0.5rem 1rem;
          }
          .docs-kicker {
            color: var(--accent);
            font-weight: 700;
            letter-spacing: 0.08em;
            text-transform: uppercase;
          }
          .docs-primary-link {
            display: inline-block;
            margin-block-start: 1rem;
            padding: 0.65rem 1rem;
            color: var(--accent-contrast);
            background: var(--accent);
            border-radius: 0.45rem;
            font-weight: 700;
            text-decoration: none;
          }
          .docs-toc {
            margin: 0;
            padding: 0;
            border: 0;
            border-radius: 0;
            background: transparent;
            box-shadow: none;
          }
          .docs-toc.post-toc {
            position: sticky;
            inset-block-start: calc(var(--docs-header-height, 4.25rem) + 1.5rem);
            font-size: 0.875rem;
            border-inline-start: 1px solid var(--border);
            padding-inline-start: 1rem;
          }
          .docs-toc.post-toc h2 { font-size: 0.875rem; font-weight: 650; }
          .docs-toc.post-toc a { transform: none; overflow-wrap: anywhere; }
          .docs-toc .toc-track, .docs-toc .toc-indicator, .docs-toc .toc-list li::before { display: none; }
          .docs-toc .toc-list { padding: 0; gap: 0.75rem; }
          .docs-toc .toc-list a { padding: 0; color: var(--muted); font-weight: 400; }
          .docs-toc .toc-list a { border-inline-start:2px solid transparent; padding-inline-start:.65rem; }
          .docs-toc .toc-list a.docs-toc-current { color:var(--accent); border-inline-start-color:var(--accent); background:var(--panel); font-weight:650; }
          .docs-toc .toc-list .toc-link-active { color: var(--accent) !important; }
          .docs-toc.post-toc h2 { color: var(--accent); letter-spacing: 0.08em; text-transform: uppercase; }
          .docs-pagination {
            display: grid;
            grid-template-columns: repeat(2, minmax(0, 1fr));
            gap: 1rem;
            margin-block-start: 3rem;
            padding-block-start: 1.5rem;
            border-block-start: 1px solid var(--border);
          }
          .docs-pagination a {
            display: grid;
            gap: 0.25rem;
            padding: 0.85rem;
            color: var(--text);
            border-block-end: 1px solid var(--border);
            border-radius: 0;
            text-decoration: none;
          }
          .docs-pagination a:hover,
          .docs-pagination a:focus-visible {
            border-color: var(--accent);
            background: var(--panel);
          }
          .docs-pagination-next {
            text-align: end;
          }
          .docs-pagination small {
            color: var(--muted);
          }
        }

        @layer layout {
          .docs-shell { grid-template-areas: "sidebar main toc"; }
          .docs-shell > .docs-sidebar { grid-area: sidebar; }
          .docs-shell > .docs-main { grid-area: main; }
          .docs-shell > .post-toc { grid-area: toc; }
          .docs-shell-no-toc { grid-template-columns: var(--docs-sidebar-width, 16rem) minmax(0, 1fr) minmax(12rem, 15rem); grid-template-areas: "sidebar main toc"; }
          .docs-shell-no-sidebar { grid-template-columns: minmax(0, 1fr) minmax(12rem, 15rem); grid-template-areas: "main toc"; }
          .docs-shell-no-toc.docs-shell-no-sidebar { grid-template-columns: minmax(0, 1fr) minmax(12rem, 15rem); grid-template-areas: "main toc"; }
        }
        .docs-enhanced .docs-menu-toggle { display: inline-flex; min-block-size: 2.75rem; }
        @media (min-width: 52.01rem) {
          .docs-enhanced.docs-sidebar-collapsed .docs-sidebar { display: none; }
          .docs-enhanced.docs-sidebar-collapsed .docs-shell { grid-template-columns: minmax(0, 1fr) minmax(12rem, 15rem); grid-template-areas: "main toc"; }
          .docs-enhanced.docs-sidebar-collapsed .docs-shell-no-toc { grid-template-columns: minmax(0, 1fr) minmax(12rem, 15rem); grid-template-areas: "main toc"; }
        }

        @media (min-width: 70.01rem) {
          .docs-shell:has(> .docs-main .api-category-grid) { grid-template-columns: var(--docs-sidebar-width, 16rem) minmax(0, 1fr); grid-template-areas: "sidebar main"; }
          .docs-shell.docs-shell-no-sidebar:has(.api-category-grid), .docs-enhanced.docs-sidebar-collapsed .docs-shell:has(.api-category-grid) { grid-template-columns: minmax(0, 1fr); grid-template-areas: "main"; }
        }
        @media (max-width: 70rem) and (min-width: 52.01rem) {
          .docs-enhanced.docs-sidebar-collapsed .docs-shell { grid-template-columns: minmax(0, 1fr); grid-template-areas: "toc" "main"; }
          .docs-enhanced.docs-sidebar-collapsed .docs-toc.post-toc { grid-column: 1; }
          .docs-enhanced.docs-sidebar-collapsed .docs-shell.docs-shell-no-toc { grid-template-areas: "main"; }
        }

        @media (max-width: 70rem) and (min-width: 52.01rem) {
          .docs-shell { grid-template-columns: var(--docs-sidebar-width, 14rem) minmax(0, 1fr); grid-template-areas: "sidebar toc" "sidebar main"; }
          .docs-shell-no-toc { grid-template-areas: "sidebar main"; }
          .docs-shell-no-sidebar { grid-template-columns: minmax(0, 1fr); grid-template-areas: "toc" "main"; }
          .docs-toc.post-toc { grid-column: 2; position: static; }
          .docs-shell-no-sidebar > .post-toc { grid-column: 1; }
          .docs-shell-no-sidebar.docs-shell-no-toc { grid-template-areas: "main"; }
        }

        @media (max-width: 52rem) {
          .docs-header { padding-inline: 0.75rem; gap: 0.75rem; }
          .docs-brand { font-size: 0.9rem; gap: 0.5rem; }
          .docs-brand::before { flex-basis: 1rem; inline-size: 1rem; block-size: 1.35rem; }
          .docs-shell {
            grid-template-columns: minmax(0, 1fr);
          }
          .docs-body.docs-enhanced .docs-sidebar {
            position: fixed;
            inset-block: var(--docs-header-height, 4.25rem) 0;
            inset-inline-start: 0;
            z-index: 15;
            inline-size: min(19rem, 85vw);
            max-block-size: none;
            padding: 1rem;
            border-inline-end: 1px solid var(--border);
            background: var(--surface);
            box-shadow: var(--shadow);
            visibility: hidden;
          }
          .docs-body.docs-enhanced .docs-sidebar.docs-sidebar-open {
            visibility: visible;
          }
          .docs-enhanced .docs-menu-toggle {
            display: inline-flex;
            min-block-size: 2.75rem;
          }
        }

        @media (max-width: 52rem) {
          .docs-shell {
            grid-template-columns: 1fr;
            grid-template-areas: "sidebar" "toc" "main";
            padding-block-start: 1.25rem;
          }
          .docs-toc.post-toc {
            position: static;
            grid-column: 1;
            border-inline-start: 0;
            max-block-size: none;
            padding-block-start: 1.25rem;
            border-block-start: 1px solid var(--border);
          }
          .docs-shell-no-toc { grid-template-areas: "sidebar" "main"; }
          .docs-shell-no-sidebar { grid-template-areas: "toc" "main"; }
          .docs-shell-no-toc.docs-shell-no-sidebar { grid-template-areas: "main"; }
          .docs-enhanced .docs-shell { grid-template-areas: "toc" "main"; }
          .docs-enhanced .docs-shell-no-toc { grid-template-areas: "main"; }
          .docs-sidebar { position: static; max-block-size: none; }
        }
        """ + "\n" + configuration.Theme.AdditionalCss;

    private static string BuildCss(RenderContext configuration)
    {
        var css = BuildBaseCss(configuration.Theme.EnableThemeSwitching).Replace("__LITHOSHARP_BRAND_PREFIX__", configuration.Theme.BrandPrefix, StringComparison.Ordinal);
        var additional = configuration.Theme.AdditionalCss;
        return string.IsNullOrEmpty(additional) ? css : css + "\n\n" + additional;
    }

    private static string BuildDocsScript(RenderContext configuration) =>
        BuildSiteScript(configuration) + DocsLayoutScript.BrowserScript + DocsSidebarScript.BrowserScript + DocsTocScript.BrowserScript + """

        (() => {
          "use strict";

          const toggle = document.querySelector("[data-docs-menu-toggle]");
          const sidebar = document.querySelector("[data-docs-sidebar]");
          if (!toggle || !sidebar) {
            return;
          }
          document.body.classList.add("docs-enhanced");

          const compact = matchMedia('(max-width: 52rem)');
          let desktopOpen = true;
          const setOpen = (isOpen) => {
            if (!isOpen && sidebar.contains(document.activeElement)) toggle.focus();
            toggle.setAttribute("aria-expanded", String(isOpen));
            sidebar.classList.toggle("docs-sidebar-open", isOpen);
            document.body.classList.toggle("docs-sidebar-collapsed", !isOpen);
            sidebar.inert = !isOpen;
            if (!compact.matches) desktopOpen = isOpen;
          };

          toggle.addEventListener("click", () => {
            setOpen(toggle.getAttribute("aria-expanded") !== "true");
          });

          for (const link of sidebar.querySelectorAll("a")) {
            link.addEventListener("click", () => { if (compact.matches) setOpen(false); });
          }

          document.addEventListener("keydown", (event) => {
            if (event.key === "Escape" && toggle.getAttribute("aria-expanded") === "true") {
              setOpen(false);
              toggle.focus();
            }
          });

          compact.addEventListener("change", () => setOpen(!compact.matches && desktopOpen));
          setOpen(!compact.matches);
        })();
        """;

    private static string BuildBaseCss(bool enableThemeSwitching) => """
        @layer reset, base, layout, components, utilities;
        @layer components {
          .ls-code-tools { display: flex; flex-wrap: wrap; align-items: center; gap: 0.75rem; margin-block-start: 1rem; }
          .ls-code-copy { min-block-size: 2.5rem; padding: 0.35rem 0.75rem; font: inherit; cursor: pointer; }
          .ls-code-status { font-size: 0.875rem; }
        }

        @view-transition { navigation: auto; }

        :root {
          color-scheme: __LITHOSHARP_COLOR_SCHEME__;
          --surface: light-dark(#f6f3ec, #191c1b);
          --panel: light-dark(#ede9df, #222725);
          --panel-strong: light-dark(#e3dfd4, #2c322f);
          --text: light-dark(#292e29, #eee9df);
          --muted: light-dark(#60685e, #aaafa6);
          --accent: light-dark(#785324, #ddbc86);
          --accent-contrast: light-dark(#ffffff, #191c1b);
          --border: light-dark(#cccfc3, #3b423d);
          --success: light-dark(#35623c, #89b68c);
          --attention: light-dark(#785324, #ddbc86);
          --danger: light-dark(#a33128, #f29083);
          --done: light-dark(#675080, #bca5d2);
          --radius: 0.25rem;
          --shadow: 0 1rem 3rem rgba(1, 4, 9, 0.65);
          --measure: min(72rem, 100% - 2.5rem);
          --space: clamp(1rem, 0.6rem + 1.6vw, 1.75rem);
          scrollbar-color: var(--accent) transparent;
          accent-color: var(--accent);
        }

        :root[data-site-theme="light"] { color-scheme: light; }
        :root[data-site-theme="dark"] { color-scheme: dark; }

        @layer reset {
          *, *::before, *::after { box-sizing: border-box; }
          body, h1, h2, h3, h4, p, figure, ul { margin: 0; }
          ul { padding: 0; list-style: none; }
          :focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; border-radius: 0.35rem; }
          img { max-inline-size: 100%; block-size: auto; }
          button, input { font: inherit; }
        }

        @layer base {
          body {
            font-family: system-ui, "Segoe UI", "Yu Gothic UI", sans-serif;
            background: var(--surface);
            color: var(--text);
            line-height: 1.7;
            text-wrap: pretty;
            -webkit-text-size-adjust: 100%;
            min-block-size: 100svb;
            display: flex;
            flex-direction: column;
          }
          a { color: var(--accent); text-underline-offset: 0.2em; }
          a:hover:not(:where(.brand, .card a)) { text-decoration-thickness: 2px; }
          h1, h2, h3 { text-wrap: balance; line-height: 1.15; }
          :where(h1, h2, h3) { letter-spacing: -0.01em; }
          h1, h2, h3, h4 { color: var(--text); }
          pre, code { font-family: Consolas, "Cascadia Code", monospace; }
          pre, code { background: var(--panel-strong); border-radius: 0.5rem; color: var(--text); }
          code { padding-inline: 0.3em; padding-block: 0.1em; }
          pre { overflow-x: auto; padding: 1rem; border: 1px solid var(--border); }
          pre code { background: none; padding: 0; }
          .blog-body { overflow-wrap: anywhere; }
          .blog-body :where(main, article) { min-inline-size: 0; }
          .blog-body :where(h1, h2, h3, h4, h5, h6) { scroll-margin-block-start: 10rem; }
        }

        @layer layout {
          .site-header, main, .site-footer { inline-size: var(--measure); margin-inline: auto; }
          main { flex: 1; }
          .site-header {
            display: flex;
            justify-content: space-between;
            align-items: center;
            gap: 1rem;
            flex-wrap: wrap;
            padding-block: 1.25rem;
            position: sticky;
            inset-block-start: 0;
            z-index: 20;
            background: var(--surface);
            border-block-start: 3px solid var(--accent);
            border-block-end: 1px solid var(--border);
          }
          .site-nav-shell {
            display: grid;
            grid-template-columns: auto minmax(0, 1fr) auto auto;
            align-items: center;
            gap: 0.75rem;
            flex: 0 1 28rem;
            min-inline-size: 0;
            margin-inline-start: auto;
            position: relative;
          }
          .site-nav {
            position: absolute;
            inset-block-start: calc(100% + 0.65rem);
            inset-inline-end: 0;
            display: none;
            flex-direction: column;
            gap: 0.35rem;
            min-inline-size: min(18rem, calc(100vw - 2rem));
            padding: 0.5rem;
            border: 1px solid var(--border);
            border-radius: var(--radius);
            background: var(--panel);
          }
          .site-nav.site-nav-open { display: flex; }
          .site-footer { padding-block: 2rem 3rem; color: var(--muted); border-block-start: 1px solid var(--border); }
          section { margin-block: clamp(2rem, 5vw, 3.5rem); }
        }

        @layer components {
          .site-theme-toggle {
            inline-size: 2.75rem;
            block-size: 2.75rem;
            padding: 0.6rem;
            border: 1px solid var(--border);
            border-radius: 0.2rem;
            background: var(--panel);
            color: var(--text);
            cursor: pointer;
          }
          .site-theme-toggle svg { inline-size: 100%; block-size: 100%; }
          .site-skip-link {
            position: fixed;
            inset-block-start: 0.5rem;
            inset-inline-start: 1rem;
            z-index: 30;
            padding: 0.65rem 1rem;
            background: var(--accent);
            color: var(--accent-contrast);
            transform: translateY(-150%);
          }
          .site-skip-link:focus { transform: none; }
          .brand { font-weight: 700; font-size: 1.15rem; color: var(--text); text-decoration: none; }
          .brand::before { content: "__LITHOSHARP_BRAND_PREFIX__"; color: var(--accent); }
          .site-home-link,
          .site-menu-toggle { display: inline-flex; }
          .site-nav a {
            color: var(--muted);
            text-decoration: none;
            padding: 0.5rem 0.85rem;
            border-radius: 999px;
            min-block-size: 2.75rem;
            display: inline-flex;
            align-items: center;
            inline-size: 100%;
            justify-content: flex-start;
            transition: background-color 0.2s, color 0.2s;
          }
          .site-nav a:hover,
          .site-nav a:focus-visible { color: var(--text); background: var(--panel-strong); }
          .site-nav-home { display: none; }
          .site-icon-button {
            inline-size: 2.75rem;
            block-size: 2.75rem;
            justify-content: center;
            align-items: center;
            padding: 0;
            color: var(--text);
            border: 1px solid var(--border);
            background: var(--panel);
            border-radius: var(--radius);
            text-decoration: none;
            display: inline-flex;
            appearance: none;
            cursor: pointer;
            transition: background-color 0.2s, color 0.2s, border-color 0.2s;
          }
          .site-icon-button:hover,
          .site-icon-button:focus-visible {
            color: var(--text);
            background: var(--panel-strong);
            border-color: var(--accent);
          }
          .site-icon-button svg {
            inline-size: 1.25rem;
            block-size: 1.25rem;
            fill: none;
            stroke: currentColor;
            stroke-width: 1.8;
            stroke-linecap: round;
            stroke-linejoin: round;
          }

          .site-footer-additional { overflow-wrap: anywhere; }
          .site-footer-additional ul { display: flex; flex-wrap: wrap; gap: 0.5rem 1.25rem; padding: 0; list-style: none; }
          .visually-hidden {
            position: absolute;
            inline-size: 1px;
            block-size: 1px;
            overflow: hidden;
            clip: rect(0 0 0 0);
            white-space: nowrap;
            clip-path: inset(50%);
          }

          .surface, .hero, .card, .source, .post, .post-toc, .archive-panel {
            background: var(--panel);
            border: 1px solid var(--border);
            border-radius: var(--radius);
            padding: var(--space);
          }

          .hero {
            padding: clamp(2rem, 6vw, 5rem) 0;
            border: 0;
            border-block-end: 1px solid var(--border);
            border-radius: 0;
            background: transparent;
          }
          .hero h1 { font-size: clamp(2.25rem, 6vw, 4.25rem); line-height: 1.05; margin-block: 0.4rem 0.75rem; }
          .hero h1, .post-title { font-family: Georgia, "Yu Mincho", serif; font-weight: 500; letter-spacing: -0.035em; }
          .hero > p:last-child { max-inline-size: 42rem; color: var(--muted); font-size: 1.1rem; }
          .eyebrow { color: var(--success); font-weight: 600; letter-spacing: 0.04em; text-transform: uppercase; font-size: 0.8rem; }

          .browser-search {
            display: grid;
            grid-template-columns: minmax(0, 1fr) auto;
            align-items: center;
            gap: 0.5rem;
            min-block-size: 3rem;
            padding: 0 0.1rem 0 0.8rem;
            border: 1px solid var(--border);
            border-radius: var(--radius);
            background: var(--panel);
          }
          .browser-search input {
            inline-size: 100%;
            min-inline-size: 0;
            border: 0;
            color: var(--text);
            background: transparent;
            outline: 0;
          }
          .browser-search input::placeholder { color: var(--muted); }
          .browser-search button {
            min-inline-size: 2.75rem;
            min-block-size: 2.75rem;
            border: 0;
            padding: 0.2rem;
            color: var(--accent);
            background: transparent;
            text-decoration: none;
            line-height: 1;
            cursor: pointer;
            display: inline-flex;
            justify-content: center;
            align-items: center;
            transition: color 0.2s;
          }
          .browser-search:focus-within {
            border-color: var(--accent);
            outline: 2px solid var(--accent);
            outline-offset: 2px;
          }
          .browser-search button:hover,
          .browser-search button:focus-visible {
            color: var(--text);
          }
          .browser-search button svg {
            inline-size: 1.1rem;
            block-size: 1.1rem;
            fill: none;
            stroke: currentColor;
            stroke-width: 1.8;
            stroke-linecap: round;
            stroke-linejoin: round;
          }
          .site-header-search {
            display: grid;
            inline-size: 100%;
            min-inline-size: 0;
            margin: 0;
          }

          .post-list, .source-grid {
            display: grid;
            grid-template-columns: repeat(auto-fill, minmax(min(100%, 17rem), 1fr));
            gap: 1rem;
            container-type: inline-size;
          }
          .featured-post-list {
            display: grid;
            grid-template-columns: minmax(0, 1fr);
          }
          .tag-cloud {
            display: flex;
            flex-wrap: wrap;
            gap: 0.75rem;
          }
          .tag-link {
            display: inline-flex;
            align-items: center;
            gap: 0.6rem;
            padding: 0.7rem 0.95rem;
            border: 1px solid var(--border);
            border-radius: 999px;
            background: var(--panel);
            color: var(--text);
            text-decoration: none;
            transition: border-color 0.2s ease, transform 0.2s ease, background-color 0.2s ease;
          }
          .tag-link span {
            color: var(--done);
            font-weight: 700;
          }
          .tag-link small { color: var(--muted); }
          .tag-link:hover,
          .tag-link:focus-visible {
            border-color: var(--accent);
            background: var(--panel);
            transform: translateY(-1px);
          }
          .archive-post-list {
            display: grid;
            gap: 0.65rem;
          }

          .card {
            display: flex;
            flex-direction: column;
            gap: 0.4rem;
            transition: transform 0.2s ease, box-shadow 0.2s ease, border-color 0.2s ease;
          }
          .card:has(a:hover), .card:has(a:focus-visible) { border-color: var(--accent); }
          .card h3 { margin: 0; font-size: 1.2rem; }
          .card a { color: var(--text); text-decoration: none; }
          .card a::after { content: ""; position: absolute; inset: 0; }
          .card { position: relative; }
          .card time, .card p, .source small { color: var(--muted); }
          .card time { font-variant-numeric: tabular-nums; font-size: 0.85rem; }
          .blog-body section > h2 { margin-block-end: 1.25rem; font-size: 0.85rem; letter-spacing: 0.1em; text-transform: uppercase; color: var(--accent); }
          .blog-body .post-list .card { background: transparent; border: 0; border-block-start: 1px solid var(--border); border-radius: 0; padding-inline: 0; }
          .blog-body .card h3 { line-height: 1.35; }
          .featured-card {
            display: grid;
            grid-template-columns: minmax(16rem, 22rem) minmax(0, 1fr);
            grid-template-areas:
              "time summary"
              "title summary";
            gap: 0.75rem 1.75rem;
            align-items: start;
            padding: clamp(1.35rem, 3vw, 2rem);
            background: var(--panel);
            border-inline-start: 3px solid var(--accent);
          }
          .featured-card time { grid-area: time; }
          .featured-card h3 { grid-area: title; font-size: clamp(1.5rem, 3.5vw, 2.3rem); }
          .featured-card p {
            grid-area: summary;
            margin: 0;
            font-size: 1rem;
            line-height: 1.75;
          }
          .archive-row {
            display: grid;
            grid-template-columns: minmax(12rem, 15rem) minmax(7rem, 10rem) minmax(0, 1fr);
            align-items: center;
            gap: 1rem;
            padding: 0.9rem 1rem;
            border: 1px solid var(--border);
            border-radius: 1rem;
            background: var(--panel);
            transition: border-color 0.2s ease, background-color 0.2s ease, transform 0.2s ease;
          }
          .archive-row:hover,
          .archive-row:focus-within {
            border-color: var(--accent);
            background: var(--panel);
            transform: translateY(-1px);
          }
          .archive-row time,
          .archive-row p {
            color: var(--muted);
            margin: 0;
            font-size: 0.92rem;
          }
          .archive-row time {
            font-variant-numeric: tabular-nums;
            white-space: nowrap;
          }
          .archive-row h3 {
            margin: 0;
            min-inline-size: 0;
            font-size: 1rem;
          }
          .archive-row a {
            color: var(--text);
            text-decoration: none;
          }
          .archive-row a:hover,
          .archive-row a:focus-visible {
            color: var(--accent);
          }
          .archive-row h3,
          .archive-row p {
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
          }

          .source { display: grid; gap: 0.25rem; color: var(--text); text-decoration: none; }
          .source span { color: var(--success); font-weight: 600; }

          .archive-panels {
            display: grid;
            gap: 1rem;
          }
          .archive-panel {
            overflow: clip;
          }
          .archive-panel summary {
            display: flex;
            justify-content: space-between;
            align-items: center;
            gap: 1rem;
            cursor: pointer;
            color: var(--done);
            font-weight: 700;
            list-style: none;
          }
          .archive-panel summary::-webkit-details-marker { display: none; }
          .archive-panel summary::before {
            content: "▶";
            color: var(--accent);
            transition: transform 0.2s ease;
          }
          .archive-panel[open] summary::before { transform: rotate(90deg); }
          .archive-panel summary span { flex: 1; }
          .archive-panel summary small { color: var(--muted); font-weight: 400; }
          .archive-panel .archive-post-list {
            margin-block-start: 1rem;
          }

          .post-layout {
            display: grid;
            grid-template-columns: minmax(0, 7fr) minmax(16rem, 3fr);
            gap: clamp(1rem, 3vw, 2rem);
            align-items: start;
            margin-block: 2rem;
          }
          .post { margin-block: 0; border: 0; background: transparent; padding: 0; max-inline-size: 48rem; }
          .post :where(ul, ol) { padding-inline-start: 1.5rem; }
          .post ul { list-style: disc; }
          .post ol { list-style: decimal; }
          .post blockquote { border-inline-start: 3px solid var(--accent); margin-inline: 0; padding-inline-start: 1.25rem; color: var(--muted); }
          .post table { display: block; overflow-x: auto; border-collapse: collapse; }
          .post :where(th, td) { padding: 0.65rem 1rem; border: 1px solid var(--border); }
          .post th { background: var(--panel); }
          .post-title { font-size: clamp(1.9rem, 4.5vw, 3.25rem); }
          .post .summary { color: var(--muted); font-size: 1.1rem; }
          .post :where(h2, h3) { scroll-margin-top: 6.5rem; }
          .post :where(h2, h3) { margin-block-start: 2rem; }
          .post h4 {
            margin-block: 1.35rem 0.35rem;
            font-size: 1rem;
            line-height: 1.45;
          }
          .post h4 a {
            color: var(--accent);
            text-decoration: none;
            border-block-end: 1px solid var(--border);
          }
          .post h4 a:hover,
          .post h4 a:focus-visible {
            color: var(--accent);
            border-block-end-color: currentColor;
          }
          .post :where(p, ul, ol) { margin-block: 1rem; }
          .post a { word-break: break-word; }
          .post-toc {
            position: sticky;
            inset-block-start: 5.5rem;
            max-block-size: calc(100svh - 7rem);
            overflow: auto;
            border: 0;
            border-inline-start: 1px solid var(--border);
            border-radius: 0;
            background: transparent;
            font-size: 0.875rem;
          }
          .post-toc h2 {
            margin: 0 0 1rem;
            color: var(--text);
            font-size: 1.2rem;
          }
          .toc-nav {
            position: relative;
          }
          .toc-track,
          .toc-indicator {
            position: absolute;
            inset-inline-start: calc(0.75rem - 1px);
            inline-size: 2px;
            border-radius: 999px;
            pointer-events: none;
          }
          .toc-track {
            inset-block: 0.85rem 0.85rem;
            background: var(--border);
          }
          .toc-indicator {
            inset-block-start: 0.85rem;
            block-size: 2.2rem;
            background: var(--accent);
            transition: transform 0.2s ease, block-size 0.2s ease, opacity 0.2s ease;
            opacity: 0;
          }
          .toc-list {
            display: grid;
            gap: 0.55rem;
            margin: 0;
            padding: 0 0 0 1.75rem;
            list-style: none;
          }
          .toc-list li {
            position: relative;
          }
          .toc-list li::before {
            content: "";
            position: absolute;
            inset-inline-start: -1.25rem;
            inset-block-start: 0.6rem;
            inline-size: 0.5rem;
            block-size: 0.5rem;
            border-radius: 50%;
            background: var(--accent);
            transition: transform 0.2s ease, background-color 0.2s ease, box-shadow 0.2s ease;
          }
          .post-toc a {
            display: block;
            color: var(--muted);
            text-decoration: none;
            padding-inline-start: 0.35rem;
            transition: color 0.2s ease, transform 0.2s ease;
          }
          .toc-depth-1 a {
            color: var(--accent);
            font-weight: 700;
          }
          .toc-depth-2 a {
            color: var(--text);
          }
          .toc-link-active {
            color: var(--accent) !important;
          }
          .toc-list li.toc-item-active::before {
            background: var(--accent);
            transform: scale(1.15);
          }
          .post-toc a:hover,
          .post-toc a:focus-visible {
            color: var(--text);
          }
          .toc-depth-2 { padding-inline-start: 0.9rem; }
          .toc-depth-3 { padding-inline-start: 1.8rem; }

          .tags { display: flex; gap: 0.5rem; flex-wrap: wrap; margin-block: 1rem; }
          .tags span {
            border: 1px solid var(--border);
            border-radius: 999px;
            padding: 0.25rem 0.7rem;
            color: var(--done);
            background: rgba(188, 140, 255, 0.1);
            font-size: 0.85rem;
          }

          .search-box { margin-block-start: 1.25rem; }
          #search-input {
            inline-size: 100%;
            font: inherit;
            font-size: 1.1rem;
            padding: 0.85rem 1.1rem;
            min-block-size: 3rem;
            color: var(--text);
            background: var(--panel);
            border: 1px solid var(--border);
            border-radius: 999px;
            transition: border-color 0.2s, box-shadow 0.2s;
          }
          #search-input:focus-visible {
            outline: none;
            border-color: var(--accent);
            outline: 2px solid var(--accent);
            outline-offset: 2px;
          }
          .search-scope {
            color: var(--done);
            font-size: 0.92rem;
            margin-block: 1rem 0 0.35rem;
          }
          .search-status { color: var(--muted); font-size: 0.9rem; margin-block: 1rem; }
          #search-app { margin-block-start: 1.5rem; }
          .release-note-list {
            display: grid;
            gap: 1.25rem;
          }
          .release-note {
            display: grid;
            gap: 1rem;
          }
          .release-note-header {
            display: grid;
            gap: 0.45rem;
          }
          .release-note-meta {
            color: var(--muted);
            font-size: 0.9rem;
          }
          .card mark {
            background: rgba(210, 153, 34, 0.35);
            color: var(--text);
            border-radius: 0.2rem;
            padding-inline: 0.1em;
          }
          .search-empty { color: var(--muted); }
        }

        @media (max-width: 40rem) {
          .site-header {
            padding-block: 0.9rem;
          }
          .site-header .brand {
            display: block;
            font-size: 1rem;
          }
          .site-nav-shell {
            inline-size: 100%;
            flex-basis: 100%;
            gap: 0.65rem;
          }
          .site-home-link,
          .site-menu-toggle,
          .site-header-search {
            display: inline-flex;
          }
          .site-header-search {
            display: grid;
            grid-template-columns: minmax(0, 1fr) auto;
            min-block-size: 2.75rem;
            padding: 0 0 0 0.65rem;
            gap: 0.35rem;
          }
          .site-header-search input {
            font-size: 0.95rem;
          }
          .site-header-search button {
            padding: 0;
          }
          .site-menu-toggle {
            justify-self: end;
          }
          .site-nav {
            inline-size: 100%;
            grid-column: 1 / -1;
            min-inline-size: 0;
            margin-block-start: 0.65rem;
            position: static;
            inset-block-start: auto;
            inset-inline-end: auto;
          }
          .site-nav.site-nav-open {
            display: flex;
          }
          .site-nav a { font-size: 0.95rem; }
        }

        @media (max-width: 54rem) {
          .archive-row {
            grid-template-columns: 1fr;
            gap: 0.35rem;
            align-items: start;
          }
          .archive-row h3,
          .archive-row p {
            white-space: normal;
          }
          .featured-card {
            grid-template-columns: 1fr;
            grid-template-areas:
              "time"
              "title"
              "summary";
          }
          .post-layout {
            grid-template-columns: 1fr;
          }
          .post-toc {
            position: static;
            max-block-size: none;
            order: -1;
          }
        }

        @media (prefers-reduced-motion: reduce) {
          @view-transition { navigation: none; }
          *, *::before, *::after { animation-duration: 0.01ms !important; transition-duration: 0.01ms !important; }
        }
        .blog-body:not(.site-enhanced) .site-menu-toggle { display: none; }
        .blog-body:not(.site-enhanced) .site-nav { display: flex; position: static; grid-column: 1 / -1; }
        """.Replace("__LITHOSHARP_COLOR_SCHEME__", enableThemeSwitching ? "light dark" : "light", StringComparison.Ordinal);

    private static string BuildSearchScript(SiteText text, bool contextual = false)
    {
        var messages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["browseAll"] = text.SearchStatusBrowseAll,
            ["hits"] = text.SearchStatusHits,
            ["hitsInTag"] = text.SearchStatusHitsInTag,
            ["showingTopSuffix"] = text.SearchStatusShowingTopSuffix,
            ["taggedPosts"] = text.SearchStatusTaggedPosts,
            ["noMatch"] = text.SearchStatusNoMatch,
            ["noMatchInTag"] = text.SearchStatusNoMatchInTag,
            ["noPostsInTag"] = text.SearchStatusNoPostsInTag,
            ["noPosts"] = text.SearchStatusNoPosts,
            ["scopeTag"] = text.SearchScopeTag,
            ["loadError"] = text.SearchStatusLoadError,
        };
        return (contextual ? ContextualSearchTemplate() : SearchScriptTemplate)
            .Replace("__LITHOSHARP_SEARCH_MESSAGES__", SerializeSearchMessages(messages), StringComparison.Ordinal)
            .Replace("/*__LITHOSHARP_LOCAL_SEARCH__*/", LocalSearch.BrowserScript + "\n" + LocalSearch.AutocompleteScript, StringComparison.Ordinal);
    }

    private static string SerializeSearchMessages(Dictionary<string, string> messages)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var (key, value) in messages)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            builder.Append('"').Append(key).Append("\":").Append(JsonSerializer.Serialize(value, SearchMessageSerializerOptions));
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string ContextualSearchTemplate() => SearchScriptTemplate
        .Replace("""
          const matchTag = (doc) => !normalizedSelectedTag
            || (doc.tagsNormalized || []).includes(normalizedSelectedTag);
        """, """
          const matchTag = (doc) => (!normalizedSelectedTag
            || (doc.tagsNormalized || []).includes(normalizedSelectedTag))
            && ["collection", "version", "locale"].every(key => !pageParams.get(key) || doc[key] === pageParams.get(key));
        """, StringComparison.Ordinal)
        .Replace("""
            const rows = entries.map(({ doc }) => (
        """, """
            const rows = entries.map(({ doc, section, url, body }) => {
              const target = url || doc.url;
              return (
        """, StringComparison.Ordinal)
        .Replace("""
              '<h3><a href="' + escapeHtml(safeUrl(doc.url)) + '">' + highlight(doc.title, tokens) + "</a></h3>" +
              "<p>" + highlight(doc.summary, tokens) + "</p>" +
        """, """
              '<h3><a href="' + escapeHtml(safeUrl(target)) + '">' + highlight(doc.title + (section ? " — " + section.title : ""), tokens) + "</a></h3>" +
              "<p>" + highlight((body || doc.summary || doc.body).slice(0, 240), tokens) + "</p>" +
        """, StringComparison.Ordinal)
        .Replace("""
            ));
        """, """
            ); });
        """, StringComparison.Ordinal)
        .Replace("""
              date: doc.date || "",
        """, """
              date: doc.date || "",
              collection: doc.collection, version: doc.version, locale: doc.locale,
              sections: doc.sections || [],
        """, StringComparison.Ordinal)
        .Replace("""
          });
        """, """
          });
          input.addEventListener("keydown", event => { if (event.key === "ArrowDown") { const first = results.querySelector("a"); if (first) { event.preventDefault(); first.focus(); } } });
          results.addEventListener("keydown", event => {
            const links = [...results.querySelectorAll("a")]; const index = links.indexOf(document.activeElement);
            if (event.key === "Escape") input.focus();
            if (event.key === "ArrowDown" || event.key === "ArrowUp") { event.preventDefault(); links[(index + (event.key === "ArrowDown" ? 1 : links.length - 1)) % links.length]?.focus(); }
          });
        """, StringComparison.Ordinal);

    private const string SearchScriptTemplate = """
        (() => {
          "use strict";
          /*__LITHOSHARP_LOCAL_SEARCH__*/
          const app = document.getElementById("search-app");
          const input = document.getElementById("search-input");
          const results = document.getElementById("search-results");
          const status = document.getElementById("search-status");
          const scope = document.getElementById("search-scope");
          if (!app || !input || !results || !status) {
            return;
          }

          const indexUrl = app.dataset.index;
          let docs = null;
          const RESULT_LIMIT = 30;
          const RECENT_LIMIT = 20;
          const pageParams = new URLSearchParams(window.location.search);
          const selectedTag = (pageParams.get("tag") || "").trim();
          const MESSAGES = __LITHOSHARP_SEARCH_MESSAGES__;
          const fmt = (template, values) =>
            Object.keys(values).reduce((acc, key) => acc.split("{" + key + "}").join(String(values[key])), template);

          const escapeHtml = (value) =>
            value.replace(/[&<>"']/g, (ch) => ({
              "&": "&amp;",
              "<": "&lt;",
              ">": "&gt;",
              '"': "&quot;",
              "'": "&#39;",
            })[ch]);

          const normalizeText = (value) =>
            String(value || "")
              .toLowerCase()
              .normalize("NFKC")
              .replace(/[!"#$%&'()*+,./:;<=>?@[\\\]^_`{|}~-]+/g, " ")
              .replace(/\s+/g, " ")
              .trim();

          const normalizedSelectedTag = normalizeText(selectedTag);

          const highlight = (text, tokens) => {
            if (!tokens.length) {
              return escapeHtml(text);
            }
            const lower = text.toLowerCase();
            const ranges = [];
            for (const token of tokens) {
              let from = 0;
              let at = lower.indexOf(token, from);
              while (at !== -1) {
                ranges.push([at, at + token.length]);
                from = at + token.length;
                at = lower.indexOf(token, from);
              }
            }
            if (!ranges.length) {
              return escapeHtml(text);
            }
            ranges.sort((a, b) => a[0] - b[0]);
            const merged = [];
            for (const range of ranges) {
              const last = merged[merged.length - 1];
              if (last && range[0] <= last[1]) {
                last[1] = Math.max(last[1], range[1]);
              } else {
                merged.push(range.slice());
              }
            }
            let html = "";
            let pos = 0;
            for (const [start, end] of merged) {
              html += escapeHtml(text.slice(pos, start));
              html += "<mark>" + escapeHtml(text.slice(start, end)) + "</mark>";
              pos = end;
            }
            html += escapeHtml(text.slice(pos));
            return html;
          };

          const safeUrl = (url) => {
            const value = String(url || "");
            if (/^(https?:\/\/|\/|\.\/|\.\.\/|#)/.test(value)) {
              return value;
            }
            return "#";
          };

          const matchTag = (doc) => !normalizedSelectedTag
            || (doc.tagsNormalized || []).includes(normalizedSelectedTag);

          const render = (entries, tokens, query, total) => {
            if (!entries.length) {
              results.innerHTML = "";
              if (query && selectedTag) {
                status.textContent = fmt(MESSAGES.noMatchInTag, { tag: selectedTag, query: query });
              } else if (query) {
                status.textContent = fmt(MESSAGES.noMatch, { query: query });
              } else if (selectedTag) {
                status.textContent = fmt(MESSAGES.noPostsInTag, { tag: selectedTag });
              } else {
                status.textContent = MESSAGES.noPosts;
              }
              return;
            }

            const matched = total ?? entries.length;
            const topSuffix = matched > entries.length ? fmt(MESSAGES.showingTopSuffix, { shown: entries.length }) : "";
            if (query && selectedTag) {
              status.textContent = fmt(MESSAGES.hitsInTag, { count: matched, tag: selectedTag }) + topSuffix;
            } else if (query) {
              status.textContent = fmt(MESSAGES.hits, { count: matched }) + topSuffix;
            } else if (selectedTag) {
              status.textContent = fmt(MESSAGES.taggedPosts, { count: matched, tag: selectedTag });
            } else {
              status.textContent = fmt(MESSAGES.browseAll, { count: docs.length });
            }

            const rows = entries.map(({ doc }) => (
              '<article class="archive-row">' +
              "<time>" + escapeHtml(doc.date) + "</time>" +
              '<h3><a href="' + escapeHtml(safeUrl(doc.url)) + '">' + highlight(doc.title, tokens) + "</a></h3>" +
              "<p>" + highlight(doc.summary, tokens) + "</p>" +
              "</article>"
            ));
            results.innerHTML = rows.join("");
          };

          const search = (raw) => {
            if (!docs) {
              return;
            }
            const query = raw.trim();
            const normalized = normalizeText(query);
            const scopedDocs = docs.filter((doc) => matchTag(doc));
            if (!normalized) {
              render(scopedDocs.slice(0, RECENT_LIMIT).map((doc) => ({ doc, score: 0 })), [], "", scopedDocs.length);
              return;
            }
            const tokens = normalized.split(/\s+/).filter(Boolean);
            const matches = queryDocuments(scopedDocs, query, {fuzzy: true, limit: Number.MAX_SAFE_INTEGER})
              .map(hit => ({...hit, doc: hit.document}));
            render(matches.slice(0, RESULT_LIMIT), tokens, query, matches.length);
          };

          const prepare = (data) => {
            docs = (data.documents || []).map((doc) => ({
              title: doc.title || "",
              summary: doc.summary || "",
              tags: doc.tags || [],
              tagsNormalized: (doc.tags || []).map((tag) => normalizeText(tag)),
              url: doc.url || "#",
              date: doc.date || "",
              body: doc.body || "",
            }));
            if (scope && selectedTag) {
              scope.hidden = false;
              scope.textContent = fmt(MESSAGES.scopeTag, { tag: selectedTag });
            }
            search(input.value);
          };

          let timer = 0;
          input.addEventListener("input", () => {
            window.clearTimeout(timer);
            timer = window.setTimeout(() => {
              search(input.value);
              const params = new URLSearchParams(window.location.search);
              const value = input.value.trim();
              if (value) {
                params.set("q", value);
              } else {
                params.delete("q");
              }
              const next = params.toString();
              window.history.replaceState(null, "", next ? "?" + next : window.location.pathname);
            }, 90);
          });

          input.form?.addEventListener("submit", (event) => {
            event.preventDefault();
            search(input.value);
          });

          const initial = new URLSearchParams(window.location.search).get("q");
          if (initial) {
            input.value = initial;
          }

          const load = () => {
            fetch(indexUrl, { cache: "no-cache" })
              .then((response) => {
                if (!response.ok) {
                  throw new Error("failed to load search index");
                }
                return response.json();
              })
              .then(prepare)
              .catch(() => {
                status.textContent = MESSAGES.loadError;
              });
          };

          if ("requestIdleCallback" in window) {
            window.requestIdleCallback(load, { timeout: 1000 });
          } else {
            window.setTimeout(load, 0);
          }
        })();
        """;

    private static string BuildSiteScript(RenderContext configuration) => CodeCopyScript.BrowserScript + "\n" + (configuration.Theme.EnableThemeSwitching ? ThemeScript.Start(SiteUrl.ForDirectory("", configuration.Site.BaseUrl).Value) : string.Empty) + """

        (() => {
          "use strict";
          const menuToggle = document.querySelector("[data-site-menu-toggle]");
          const siteNav = document.querySelector("[data-site-nav]");

          if (menuToggle && siteNav) {
            document.body.classList.add("site-enhanced");
            const setMenuOpen = (isOpen) => {
              menuToggle.setAttribute("aria-expanded", String(isOpen));
              siteNav.classList.toggle("site-nav-open", isOpen);
            };

            const closeMenu = () => {
              setMenuOpen(false);
            };

            menuToggle.addEventListener("click", () => {
              const isOpen = menuToggle.getAttribute("aria-expanded") === "true";
              setMenuOpen(!isOpen);
            });

            for (const link of siteNav.querySelectorAll("a")) {
              link.addEventListener("click", () => {
                closeMenu();
              });
            }

            document.addEventListener("click", (event) => {
              const target = event.target;
              if (!(target instanceof Node)) {
                return;
              }
              if (!siteNav.contains(target) && !menuToggle.contains(target)) {
                closeMenu();
              }
            });

            document.addEventListener("keydown", (event) => {
              if (event.key === "Escape" && menuToggle.getAttribute("aria-expanded") === "true") {
                closeMenu();
                menuToggle.focus();
              }
            });

            window.addEventListener("resize", closeMenu);

            closeMenu();
          }

          if (document.body.classList.contains("docs-body")) return;
          const toc = document.querySelector(".post-toc");
          if (!toc) {
            return;
          }

          const nav = toc.querySelector(".toc-nav");
          const links = Array.from(toc.querySelectorAll("[data-toc-link]"));
          const indicator = toc.querySelector(".toc-indicator");
          if (!nav || !indicator || links.length === 0) {
            return;
          }

          const entries = links
            .map((link) => {
              const href = link.getAttribute("href") || "";
              const id = href.startsWith("#") ? href.slice(1) : "";
              const heading = id ? document.getElementById(id) : null;
              const item = link.closest("[data-toc-item]");
              return heading && item ? { link, heading, item } : null;
            })
            .filter(Boolean);

          if (entries.length === 0) {
            return;
          }

          let active = entries[0];

          const updateIndicator = (entry) => {
            active = entry;
            for (const candidate of entries) {
              const isActive = candidate === entry;
              candidate.link.classList.toggle("toc-link-active", isActive);
              candidate.item.classList.toggle("toc-item-active", isActive);
              if (isActive) {
                candidate.link.setAttribute("aria-current", "location");
              }
              else {
                candidate.link.removeAttribute("aria-current");
              }
            }

            const navRect = nav.getBoundingClientRect();
            const itemRect = entry.item.getBoundingClientRect();
            indicator.style.opacity = "1";
            indicator.style.transform = `translateY(${Math.max(0, itemRect.top - navRect.top + 8)}px)`;
            indicator.style.height = `${Math.max(24, itemRect.height - 4)}px`;
          };

          const pickActive = () => {
            const threshold = window.innerHeight * 0.24;
            let current = entries[0];
            for (const entry of entries) {
              const rect = entry.heading.getBoundingClientRect();
              if (rect.top <= threshold) {
                current = entry;
              }
              else {
                break;
              }
            }

            updateIndicator(current);
          };

          let rafId = 0;
          const requestUpdate = () => {
            if (rafId !== 0) {
              return;
            }

            rafId = window.requestAnimationFrame(() => {
              rafId = 0;
              pickActive();
            });
          };

          window.addEventListener("scroll", requestUpdate, { passive: true });
          window.addEventListener("resize", requestUpdate);
          requestUpdate();
        })();
        """;

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
