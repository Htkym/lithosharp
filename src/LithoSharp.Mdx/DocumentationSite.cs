using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.HtmlParsing;
using LithoSharp.Inspection;
using LithoSharp.Internal;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using LithoSharp.Pages;
using LithoSharp.Publishing;
using LithoSharp.Routing;
using LithoSharp.Search;

namespace LithoSharp.Mdx;

/// <summary>How a collection handles documents missing from a translated variant.</summary>
public enum MissingDocumentPolicy
{
    /// <summary>Publish only translated documents and report missing IDs in inspection.</summary>
    Exclude,
    /// <summary>Fail the build before publication.</summary>
    Error
}

/// <summary>A document collection with independently configured variants and navigation.</summary>
public sealed record DocumentationCollection(string Id, IReadOnlyList<DocumentVariant> Variants)
{
    /// <summary>Uses official MDX for .mdx and .md. False uses the existing Markdown renderer without Node.</summary>
    public bool UseMdx { get; init; }
    /// <summary>Sidebars keyed by stable names. An empty map uses automatic navigation.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<SidebarItem>> Sidebars { get; init; } = new Dictionary<string, IReadOnlyList<SidebarItem>>();
    /// <summary>The default canonical sidebar. Null selects the first declared sidebar.</summary>
    public string? DefaultSidebar { get; init; }
    /// <summary>An absolute repository edit URL prefix; source paths are appended by segment.</summary>
    public string? EditUrl { get; init; }
    /// <summary>Reads the last committed date and author with Git. Explicit last_update fields take precedence.</summary>
    public bool GitMetadata { get; init; }
    /// <summary>The source locale used to check translation completeness; defaults to the first declared locale for each version.</summary>
    public string? SourceLocale { get; init; }
    /// <summary>The explicit behavior when translated document IDs are missing.</summary>
    public MissingDocumentPolicy MissingDocuments { get; init; } = MissingDocumentPolicy.Exclude;
    /// <summary>Reports page revisions that have not received an explicit translation review.</summary>
    public bool TrackTranslationReviews { get; init; }
    /// <summary>Explicitly reviewed source and translation revisions; builds never update these records.</summary>
    public IReadOnlyList<DocumentTranslationReview> TranslationReviews { get; init; } = [];
    /// <summary>Explicit ordinary-document constraints. OKF bundles use their own conformance policy.</summary>
    public DocumentSemanticRuleSet? SemanticRules { get; init; }
}

/// <summary>Builds Markdown or MDX documentation through the existing typed collections and asset registry.</summary>
public sealed partial class DocumentationSite : ISiteBuildExtension, ISiteCatalogPreparationExtension, IAsyncDisposable
{
    private readonly MdxSite mdx;
    private readonly MdxBlogSite blogs;
    private readonly List<Registration> registrations = [];
    private DocumentCatalog catalog = new([]);
    private readonly SemaphoreSlim inspectionGate = new(1, 1);
    private readonly ConditionalWeakTable<DocumentFrontMatter, DocumentRenderState> renderStates = new();
    private readonly List<DocumentKey> missingTranslations = [];

    [GeneratedRegex("^[A-Za-z0-9]+$")]
    private static partial Regex AlgoliaApplicationIdRegex();

    /// <summary>Optional progressive navigation and theme controls.</summary>
    public DocumentationBrowserOptions? Browser { get; init; }
    /// <summary>The public C# layout contract, including sidebar, body, table of contents and head regions.</summary>
    public IPageLayout<PageLayoutContent> Layout { get; init; } = new DocsPageLayout();
    /// <summary>Creates a documentation extension. Node is started only for an MDX collection on a cache miss.</summary>
    public DocumentationSite(MdxOptions options)
    {
        mdx = new(options);
        blogs = new(mdx);
    }
    /// <summary>Registers a blog in the same MDX graph, sharing React and all common chunks with documentation.</summary>
    public void AddBlog(MdxBlogCollection blog) => blogs.AddCollection(blog);
    /// <summary>Registers independent typed MDX pages in the same graph as documentation and blogs.</summary>
    public void AddPages<TFrontMatter>(IContentCollectionLoader<TFrontMatter, MdxDocument> loader,
        Func<ContentEntry<TFrontMatter, MdxDocument>, MdxPublicData>? publicData = null,
        ContentPageRenderer<TFrontMatter, MdxDocument>? renderer = null) where TFrontMatter : notnull => mdx.AddCollection(loader, publicData, renderer);
    /// <summary>The most recently prepared published document catalog.</summary>
    public DocumentCatalog Catalog => catalog;
    /// <summary>Measured MDX work, including valid no-op cache hits.</summary>
    public MdxBuildMetrics MdxMetrics => mdx.Metrics;
    /// <inheritdoc />
    public JsonElement? GetInspection() => JsonSerializer.SerializeToElement(new
    {
        kind = "documentation",
        mdx = mdx.GetInspection(),
        variants = registrations.Select(value => new { collection = value.Options.Id, value.Variant.Version, value.Variant.Locale, value.Variant.RoutePrefix }),
        pages = catalog.Pages.Select(page => new { page.Key, page.Route.PublicPath, page.FrontMatter.Unlisted }),
        missingTranslations,
        translationReviews = TranslationReviewResults,
        semanticResults = SemanticResults,
        semanticSnapshot = SemanticSnapshot is { } snapshot ? (JsonElement?)JsonSerializer.Deserialize<JsonElement>(snapshot.ToJson()) : null,
        semanticRules = registrations.Where(registration => registration.Options.SemanticRules is not null)
            .GroupBy(registration => registration.Options.Id).ToDictionary(group => group.Key,
                group => JsonSerializer.Deserialize<JsonElement>(group.First().Options.SemanticRules!.ToJson()), StringComparer.Ordinal)
    });
    /// <summary>Optional shared UI messages for C# and React.</summary>
    public TranslationCatalog? Translations { get; init; }
    /// <summary>The explicit behavior for untranslated UI messages.</summary>
    public MissingTranslationPolicy TranslationPolicy { get; init; } = MissingTranslationPolicy.Source;
    /// <summary>Additional message keys used by site components, including dynamically selected keys.</summary>
    public IReadOnlyList<string> MessageKeys { get; init; } = [];
    /// <summary>The translation review assessments from the most recently prepared snapshot.</summary>
    public IReadOnlyList<DocumentTranslationReviewResult> TranslationReviewResults { get; private set; } = [];
    /// <summary>Assessments from the latest metadata capture; deferred constraints are not validated.</summary>
    public IReadOnlyList<DocumentSemanticAssessment> SemanticResults { get; private set; } = [];
    /// <summary>The latest captured catalog and metadata, or null while capture is unavailable.</summary>
    public DocumentSemanticSnapshot? SemanticSnapshot { get; private set; }

    /// <summary>Registers a collection and all its explicit version/language inputs.</summary>
    public void AddCollection(DocumentationCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        _ = new ContentCollectionId(collection.Id);
        if (collection.Variants.Count == 0)
            throw new ArgumentException("A documentation collection requires a variant.");
        if (registrations.Any(value => value.Options.Id == collection.Id))
            throw new ArgumentException("Duplicate documentation collection.");
        foreach (var variant in collection.Variants)
        {
            _ = SiteRoute.ForDirectoryIndex(variant.RoutePrefix);
            _ = new ContentEntryId(variant.Version);
            _ = System.Globalization.CultureInfo.GetCultureInfo(variant.Locale);
            if (collection.Variants.Count(value => value.Version == variant.Version && value.Locale == variant.Locale) != 1)
                throw new ArgumentException("Duplicate document variant.");
            var registration = new Registration(collection, variant);
            registrations.Add(registration);
            if (collection.UseMdx)
                mdx.AddCollection(registration, entry => PublicData(RenderState(entry.FrontMatter), entry),
                (entry, context) => Render(RenderState(entry.FrontMatter), entry, context));
        }
    }

    /// <inheritdoc />
    public async Task<SiteBuildContribution> PrepareAsync(SiteBuildContext context, CancellationToken cancellationToken = default) =>
        await (await InspectForGenerationAsync(context, cancellationToken).ConfigureAwait(false))
            .PrepareAsync(context, cancellationToken).ConfigureAwait(false);

    Task<SiteCatalogPreparation> ISiteCatalogPreparationExtension.InspectForGenerationAsync(
        SiteBuildContext context, CancellationToken cancellationToken) => InspectForGenerationAsync(context, cancellationToken);

    internal async Task<SiteCatalogPreparation> InspectForGenerationAsync(SiteBuildContext context, CancellationToken cancellationToken)
    {
        await inspectionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SemanticSnapshot = null;
            SemanticResults = Array.AsReadOnly(SemanticResults.Select(result => new DocumentSemanticAssessment(
                result.Document, result.Rule, DocumentSemanticState.Deferred,
                [new LithoSharp.Diagnostics.SiteDiagnostic("LSDOC214", LithoSharp.Diagnostics.SiteDiagnosticSeverity.Info,
                    "The current document capture is unavailable; this semantic constraint was not validated.")])).ToArray());
            TranslationReviewResults = DocumentTranslationReviewResult.Inspect([],
                TranslationReviewResults.ToDictionary(result => result.Translation, result => result.Source), [], isComplete: false);
            return await InspectDocumentationAsync(context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            inspectionGate.Release();
        }
    }

    private async Task<SiteCatalogPreparation> InspectDocumentationAsync(SiteBuildContext context, CancellationToken cancellationToken)
    {
        var registrations = this.registrations.Select(registration => new Registration(registration.Options with
        {
            Variants = registration.Options.Variants.ToArray(),
            TranslationReviews = registration.Options.TranslationReviews.ToArray(),
            Sidebars = registration.Options.Sidebars.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<SidebarItem>)pair.Value.ToArray())
        }, registration.Variant)).ToArray();
        var browserOptions = Browser is null ? null : Browser with { Navbar = Browser.Navbar.ToArray(), Footer = Browser.Footer.ToArray() };
        var layout = Layout;
        var catalog = new DocumentCatalog([]);
        var browserHead = "";
        var missingTranslations = new List<DocumentKey>();
        var inputs = new Dictionary<string, DocumentationInput>(InputPathComparer);
        var manifests = registrations.Select(registration => new DocumentationInputManifest(
            Path.GetFullPath(registration.Variant.InputDirectory), registration.Options.UseMdx,
            CaptureInputFiles(registration.Variant.InputDirectory, registration.Options.UseMdx, cancellationToken))).ToArray();
        var blogConfiguration = blogs.CaptureConfiguration();
        var contributeBlogs = blogs.CaptureContribution();
        var documents = new List<DocumentPage>();
        var revisions = new List<DocumentRevision>();
        var semanticDocuments = new List<DocumentSemanticDocument>();
        var browserAssets = new List<SiteGeneratedAsset>();
        var loadDiagnostics = new List<LithoSharp.Diagnostics.SiteDiagnostic>();
        var componentInputs = new List<BuildInput>();
        if (browserOptions is { Offline: true } && context.Options.Markdown.Components is { } componentRegistry)
            foreach (var registration in componentRegistry.Registrations)
                foreach (var dependency in registration.Dependencies.Where(dependency => dependency.Kind == ContentDependencyKind.File))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var root = registration.DependencyRoot!;
                    var hash = BuildInputFingerprint.FromContainedFile(root, dependency.PhysicalFilePath);
                    CaptureInput(inputs, root, Path.GetFullPath(dependency.PhysicalFilePath, root), hash);
                    componentInputs.Add(BuildInput.FromFile("markdown-components/" + registration.Name + "/" + dependency.Key, hash));
                }

        if (browserOptions is { } browser)
        {
            if (!Enum.IsDefined(browser.SearchScope))
                throw new ArgumentOutOfRangeException(nameof(browser.SearchScope));
            if (browser.Analytics is { } analytics && (analytics.Provider is not ("plausible" or "json") || !Uri.TryCreate(analytics.Endpoint.Value, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")))
                throw new ArgumentException("Analytics requires an explicit HTTP(S) endpoint and a supported provider.");
            if (browser.Algolia is { } algolia && (!AlgoliaApplicationIdRegex().IsMatch(algolia.ApplicationId) || string.IsNullOrWhiteSpace(algolia.SearchOnlyApiKey) || string.IsNullOrWhiteSpace(algolia.IndexName)))
                throw new ArgumentException("Algolia requires an application ID, public search-only key and index name.");
            string Resource(string name)
            {
                using var stream = typeof(DocumentationSite).Assembly.GetManifestResourceStream("LithoSharp.Mdx.Browser." + name)!;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            string Asset(string id, string extension, string source)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(source);
                var path = "_docs/" + id + "-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))[..16] + extension;
                browserAssets.Add(new("docs:" + id, path, bytes));
                return SiteUrl.ForFile(path, context.Site.BaseUrl).ToAttributeValue().ToString();
            }
            var config = JsonSerializer.Serialize(new
            {
                basePath = SiteUrl.ForDirectory("", context.Site.BaseUrl).Value,
                navigation = browser.Navigation,
                theme = browser.Theme,
                announcement = browser.Announcement,
                navbar = browser.Navbar.Select(link => new { label = link.Label, url = link.Url.Value }),
                footer = browser.Footer.Select(link => new { label = link.Label, url = link.Url.Value }),
                offline = browser.Offline,
                search = browser.Search,
                searchScope = browser.SearchScope.ToString(),
                algolia = browser.Algolia is { } search ? new { applicationId = search.ApplicationId, searchOnlyApiKey = search.SearchOnlyApiKey, indexName = search.IndexName } : null,
                analytics = browser.Analytics is { } provider ? new { endpoint = provider.Endpoint.Value, domain = provider.Domain, provider = provider.Provider } : null
            });
            var script = Asset("client", ".js", ThemeScript.BrowserScript + "\n" + CodeCopyScript.BrowserScript + "\n" + DocsLayoutScript.BrowserScript + "\n" + DocsSidebarScript.BrowserScript + "\n" + DocsTocScript.BrowserScript + "\n" + Resource("client.mjs").Replace("/*__LITHOSHARP_LOCAL_SEARCH__*/", LocalSearch.BrowserScript, StringComparison.Ordinal)
                + "\nstart(" + config + ");\n");
            var css = Asset("theme", ".css", Resource("theme.css"));
            var themeScript = browser.Theme ? Asset("theme-restoration", ".js", ThemeScript.BrowserScript + "\n" + Resource("theme.js").Replace("/*__BASE_PATH__*/", JsonSerializer.Serialize(SiteUrl.ForDirectory("", context.Site.BaseUrl).Value), StringComparison.Ordinal)) : null;
            browserHead = (themeScript is null ? "" : "<script src=\"" + themeScript + "\"></script>") + "<link rel=\"stylesheet\" href=\"" + css + "\"><script type=\"module\" src=\"" + script + "\"></script>";
        }
        foreach (var registration in registrations)
        {
            var options = registration.Options;
            var variant = registration.Variant;
            var collectionId = new ContentCollectionId($"docs:{options.Id}:{variant.Version}:{variant.Locale}");
            SiteRoute Route(ContentEntry<DocumentFrontMatter, MdxDocument> entry) => SiteRoute.ForDirectoryIndex(
                variant.RoutePrefix.Trim('/') + "/" + (entry.FrontMatter.Slug ?? entry.Id.Value).Trim('/'), context.Site.BaseUrl);
            PageMetadata Metadata(ContentEntry<DocumentFrontMatter, MdxDocument> entry) => new(entry.FrontMatter.Title,
                entry.FrontMatter.Description, entry.FrontMatter.Draft, entry.FrontMatter.PublishFrom, entry.FrontMatter.PublishUntil)
            {
                Language = variant.Locale,
                RightToLeft = variant.RightToLeft,
                NoIndex = variant.NoIndex || entry.FrontMatter.Unlisted,
                Document = new(options.Id, variant.Version, variant.Locale, entry.Id.Value),
                Alternates = catalog.Alternates(new(options.Id, variant.Version, variant.Locale, entry.Id.Value))
            };
            ContentCollection<DocumentFrontMatter, MdxDocument> raw;
            if (options.UseMdx)
            {
                var result = await new MdxContentCollectionLoader<DocumentFrontMatter>(collectionId, variant.InputDirectory, Route, Metadata)
                { IncludeMarkdown = true, TransformationFingerprint = "docs-v1" }.LoadAsync(cancellationToken).ConfigureAwait(false);
                if (!result.IsSuccess)
                    throw new SiteBuildExtensionException(result.Diagnostics);
                loadDiagnostics.AddRange(result.Diagnostics);
                raw = result.Collection!;
            }
            else
            {
                var result = await new MarkdownContentCollectionLoader<DocumentFrontMatter>(collectionId, variant.InputDirectory,
                    _ => SiteRoute.ForDirectoryIndex("unused"), entry => new PageMetadata(entry.FrontMatter.Title))
                    .LoadAsync(cancellationToken).ConfigureAwait(false);
                if (!result.IsSuccess)
                    throw new SiteBuildExtensionException(result.Diagnostics);
                loadDiagnostics.AddRange(result.Diagnostics);
                raw = new(collectionId, variant.InputDirectory, result.Collection!.Entries.Select(entry => new ContentEntry<DocumentFrontMatter, MdxDocument>(
                    entry.Id, entry.SourcePath, entry.SourceFingerprint, entry.FrontMatter, new(entry.Body) { CapturedInputs = entry.CapturedInputs }, entry.SourceLocation)
                {
                    DeclaredDependencies = entry.DeclaredDependencies,
                    CapturedInputs = entry.CapturedInputs,
                    FrontMatterValues = entry.FrontMatterValues,
                    BodyAnalysis = entry.BodyAnalysis,
                    BodySource = entry.BodySource,
                    DerivedSurfaces = entry.DerivedSurfaces
                }), Route, Metadata);
            }
            var entries = raw.Entries.Where(entry => !MdxContentCollectionLoader<DocumentFrontMatter>.IsPartial(entry.SourcePath)).Select(entry => new ContentEntry<DocumentFrontMatter, MdxDocument>(
                new(entry.FrontMatter.Id ?? DocumentCatalog.DefaultId(entry.SourcePath)), entry.SourcePath, entry.SourceFingerprint,
                entry.FrontMatter, entry.Body, entry.SourceLocation)
            {
                DeclaredDependencies = entry.DeclaredDependencies,
                CapturedInputs = entry.CapturedInputs,
                FrontMatterValues = entry.FrontMatterValues,
                BodyAnalysis = entry.BodyAnalysis,
                BodySource = entry.BodySource,
                DerivedSurfaces = entry.FrontMatter.Unlisted ? GeneratedPageDerivedSurfaces.None : (GeneratedPageDerivedSurfaces.Default | GeneratedPageDerivedSurfaces.Navigation) & (entry.FrontMatter.SearchExclude ? ~GeneratedPageDerivedSurfaces.Search : GeneratedPageDerivedSurfaces.All)
            }).ToArray();
            foreach (var input in entries.SelectMany(entry => entry.CapturedInputs))
                CaptureInput(inputs, variant.InputDirectory, input.File, input.Hash);
            if (options.TrackTranslationReviews || options.TranslationReviews.Count > 0)
            {
                foreach (var entry in entries)
                {
                    var sourceIdentity = Path.GetFullPath(entry.SourcePath, variant.InputDirectory).Normalize(System.Text.NormalizationForm.FormC);
                    var captured = entry.CapturedInputs.FirstOrDefault(input =>
                        InputPathComparer.Equals(input.File.Normalize(System.Text.NormalizationForm.FormC), sourceIdentity))
                        ?? throw MdxWorker.Failure("LSMDX005", "A document revision requires the captured raw source bytes; retry the build.");
                    revisions.Add(new(new(options.Id, variant.Version, variant.Locale, entry.Id.Value), captured.File, captured.Hash));
                }
            }
            registration.Collection = new(collectionId, variant.InputDirectory, entries, Route, Metadata,
                transformationId: new("docs-v1"), isCacheable: true);
            if (options.GitMetadata)
                foreach (var entry in entries)
                    entry.FrontMatter.LastUpdate ??= await ReadGitUpdateAsync(variant.InputDirectory, entry.SourcePath, cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                var published = PagePublicationPolicy.ShouldPublish(Metadata(entry), context.BuildTimestamp, context.Options.EnvironmentName);
                var sourceIdentity = Path.GetFullPath(entry.SourcePath, variant.InputDirectory).Normalize(System.Text.NormalizationForm.FormC);
                var capturedSource = entry.CapturedInputs.FirstOrDefault(input =>
                    InputPathComparer.Equals(input.File.Normalize(System.Text.NormalizationForm.FormC), sourceIdentity));
                semanticDocuments.Add(DocumentSemanticDocument.FromLocated(
                    new(options.Id, variant.Version, variant.Locale, entry.Id.Value),
                    capturedSource?.File ?? Path.GetFullPath(entry.SourcePath, variant.InputDirectory), entry.FrontMatterValues,
                    published ? DocumentSemanticPublication.Published : DocumentSemanticPublication.Unpublished, isComplete: capturedSource is not null));
                if (published)
                    documents.Add(new(new(options.Id, variant.Version, variant.Locale, entry.Id.Value), entry.SourcePath, entry.FrontMatter, Route(entry)));
            }
            registration.Categories = await ReadCategoriesAsync(variant.InputDirectory, inputs, cancellationToken).ConfigureAwait(false);
            foreach (var (directory, category) in registration.Categories.Where(pair => pair.Value.Link?.Type == "generated-index"))
            {
                var frontMatter = new DocumentFrontMatter
                {
                    Id = "category:" + directory,
                    Title = category.Link!.Title ?? category.Label ?? DocumentCatalog.RemoveNumericPrefix(Path.GetFileName(directory)),
                    Description = category.Link.Description,
                    Slug = category.Link.Slug ?? DocumentCatalog.DefaultId(directory + ".md")
                };
                documents.Add(new(new(options.Id, variant.Version, variant.Locale, frontMatter.Id), (directory + "/_category_.json").TrimStart('/'), frontMatter,
                    SiteRoute.ForDirectoryIndex(variant.RoutePrefix.Trim('/') + "/" + frontMatter.Slug.Trim('/'), context.Site.BaseUrl)));
            }
        }
        foreach (var registration in registrations)
        {
            var sourceLocale = registration.Options.SourceLocale ?? registration.Options.Variants.First(variant => variant.Version == registration.Variant.Version).Locale;
            if (!registration.Options.Variants.Any(variant => variant.Version == registration.Variant.Version && variant.Locale == sourceLocale))
                throw new ArgumentException("The source locale must be registered for each version.");
            var translated = documents.Where(page => page.Key.Collection == registration.Options.Id && page.Key.Version == registration.Variant.Version && page.Key.Locale == registration.Variant.Locale).Select(page => page.Key.Id).ToHashSet(StringComparer.Ordinal);
            var missing = documents.Where(page => page.Key.Collection == registration.Options.Id && page.Key.Version == registration.Variant.Version && page.Key.Locale == sourceLocale && !translated.Contains(page.Key.Id))
                .Select(page => page.Key with { Locale = registration.Variant.Locale }).ToArray();
            missingTranslations.AddRange(missing);
            if (registration.Options.MissingDocuments == MissingDocumentPolicy.Error && missing.Length > 0)
                throw new SiteBuildExtensionException(missing.Select(key => new LithoSharp.Diagnostics.SiteDiagnostic("LSDOC001", LithoSharp.Diagnostics.SiteDiagnosticSeverity.Error, "Missing translated document: " + key)));
        }
        catalog = new(documents);
        var semanticSnapshot = new DocumentSemanticSnapshot(catalog, semanticDocuments, isComplete: true,
            registrations.Select(registration => new DocumentSemanticScope(registration.Options.Id, registration.Variant.Version, registration.Variant.Locale)));
        var rules = registrations.GroupBy(registration => registration.Options.Id)
            .ToDictionary(group => group.Key, group => group.First().Options.SemanticRules, StringComparer.Ordinal);
        var results = Array.AsReadOnly(semanticDocuments.SelectMany(document => rules[document.Key.Collection]?.Evaluate(document, semanticSnapshot) ?? []).ToArray());
        SemanticSnapshot = semanticSnapshot;
        SemanticResults = results;
        var diagnostics = results.SelectMany(result => result.Diagnostics).ToArray();
        loadDiagnostics.AddRange(diagnostics);
        if (diagnostics.Any(diagnostic => diagnostic.Severity == LithoSharp.Diagnostics.SiteDiagnosticSeverity.Error))
            throw new SiteBuildExtensionException(diagnostics);
        var reviewResults = new List<DocumentTranslationReviewResult>();
        foreach (var registration in registrations.Where(value => value.Options.TrackTranslationReviews || value.Options.TranslationReviews.Count > 0))
        {
            var options = registration.Options;
            var variant = registration.Variant;
            var sourceLocale = options.SourceLocale ?? options.Variants.First(value => value.Version == variant.Version).Locale;
            if (variant.Locale == sourceLocale)
            {
                continue;
            }
            var ids = revisions.Where(revision => revision.Key.Collection == options.Id && revision.Key.Version == variant.Version
                && (revision.Key.Locale == sourceLocale || revision.Key.Locale == variant.Locale)).Select(revision => revision.Key.Id)
                .Concat(options.TranslationReviews.Where(review => review.Translation.Key.Collection == options.Id
                    && review.Translation.Key.Version == variant.Version && review.Translation.Key.Locale == variant.Locale)
                    .Select(review => review.Translation.Key.Id)).Distinct(StringComparer.Ordinal);
            var sources = ids.ToDictionary(id => new DocumentKey(options.Id, variant.Version, variant.Locale, id),
                id => new DocumentKey(options.Id, variant.Version, sourceLocale, id));
            reviewResults.AddRange(DocumentTranslationReviewResult.Inspect(revisions, sources, options.TranslationReviews, isComplete: true));
        }
        loadDiagnostics.AddRange(reviewResults.Select(result => result.Diagnostic).OfType<LithoSharp.Diagnostics.SiteDiagnostic>());
        foreach (var registration in registrations)
        {
            var sidebars = registration.Options.Sidebars;
            registration.Messages = UiMessages(registration);
            registration.Navigation = sidebars.Count == 0
                ? new Dictionary<string, IReadOnlyList<DocumentNavigationItem>> { ["default"] = catalog.Sidebar(registration.Options.Id, registration.Variant.Version, registration.Variant.Locale, categories: registration.Categories) }
                : sidebars.ToDictionary(pair => pair.Key, pair => catalog.Sidebar(registration.Options.Id, registration.Variant.Version, registration.Variant.Locale, pair.Value, registration.Categories));
            if (browserOptions is { Search: true, Algolia: null })
                registration.SearchUrl = SiteUrl.ForFile(browserOptions.SearchScope == DocumentationSearchScope.Site ? "search-index.json" : registration.Variant.RoutePrefix.Trim('/') + "/_search.json", context.Site.BaseUrl).Value;
            var collection = registration.Collection!;
            registration.Collection = new(collection.Id, collection.InputRoot, collection.Entries, collection.RouteConvention, collection.PublicationMapper,
                declaredDependencies: [ContentDependency.FromValue("docs.navigation", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { registration.Navigation, registration.Options.Variants,
                    Switches = catalog.Pages.Select(page => new { page.Key, page.Route.PublicPath, page.FrontMatter }), browserHead, Messages = registration.Messages, Layout = layout.GetType().FullName })))),
                    .. browserAssets.Select(asset => ContentDependency.FromAsset(asset.Id))], transformationId: collection.TransformationId, isCacheable: collection.IsCacheable);
        }
        var state = new DocumentationPreparation(registrations, catalog, browserHead, browserOptions, layout,
            missingTranslations.ToArray(), reviewResults.AsReadOnly(), semanticSnapshot, componentInputs);
        for (var index = 0; index < registrations.Length; index++)
        {
            this.registrations[index].Collection = registrations[index].Collection;
            foreach (var entry in registrations[index].Collection!.Entries)
            {
                var messages = new Dictionary<string, string>(registrations[index].Messages, StringComparer.Ordinal);
                if (registrations[index].Options.UseMdx && Translations is not null)
                    foreach (var pair in Translations.Select(registrations[index].Variant.Locale,
                        MessageKeys.Concat(TranslationCatalog.ExtractKeys(entry.Body.Body)), TranslationPolicy))
                        messages[pair.Key] = pair.Value;
                renderStates.Add(entry.FrontMatter, new(registrations[index], state, messages));
            }
        }
        var mdxSnapshot = await mdx.InspectForGenerationAsync(context, cancellationToken).ConfigureAwait(false);
        var prepared = contributeBlogs(new() { ContentCollections = mdxSnapshot.ContentCollections, Diagnostics = mdxSnapshot.Contribution.Diagnostics }, context);
        var catalogAssets = new List<SiteGeneratedAsset>(browserAssets);
        if (browserOptions is not null)
        {
            catalogAssets.Add(new("docs:service-worker", "lithosharp-sw.js", ReadOnlyMemory<byte>.Empty));
            if (browserOptions.Offline)
                catalogAssets.Add(new("docs:manifest", "site.webmanifest", ReadOnlyMemory<byte>.Empty));
        }
        var inspected = new SiteBuildContribution
        {
            DocumentSemantics = [.. prepared.DocumentSemantics, .. state.DocumentSemantics],
            ScopedSearch = [.. prepared.ScopedSearch, .. state.ScopedSearch],
            ContentCollections = AddDocumentationCollections(prepared, state, context),
            Assets = [.. prepared.Assets, .. catalogAssets],
            Diagnostics = [.. loadDiagnostics, .. prepared.Diagnostics]
        };
        return SiteCatalogPreparation.FromContribution(inspected, context,
            (prepareContext, token) => PrepareDocumentationAsync(state, mdxSnapshot, contributeBlogs, browserAssets, loadDiagnostics, prepareContext, token),
            async token =>
            {
                if (blogConfiguration != blogs.CaptureConfiguration())
                    throw MdxWorker.Failure("LSMDX005", "Blog registration changed after documentation inspection; retry the build.");
                await ValidateDocumentationInputsAsync(inputs, manifests, token).ConfigureAwait(false);
                await mdxSnapshot.ValidateInputsAsync(token).ConfigureAwait(false);
            }, cancellationToken, mdxSnapshot.DeferredReasons, mdxSnapshot.SourceErrorDiagnostics);
    }

    private async Task<SiteBuildContribution> PrepareDocumentationAsync(
        DocumentationPreparation state, SiteCatalogPreparation mdxSnapshot,
        Func<SiteBuildContribution, SiteBuildContext, SiteBuildContribution> contributeBlogs,
        List<SiteGeneratedAsset> browserAssets, IReadOnlyList<LithoSharp.Diagnostics.SiteDiagnostic> loadDiagnostics,
        SiteBuildContext context, CancellationToken cancellationToken)
    {
        var registrations = state.Registrations;
        var catalog = state.Catalog;
        var browserHead = state.BrowserHead;
        var browserOptions = state.Browser;
        var prepared = contributeBlogs(await mdxSnapshot.PrepareAsync(context, cancellationToken).ConfigureAwait(false), context);
        if (browserOptions is { Offline: true })
        {
            var urls = catalog.Pages.Where(page => !page.FrontMatter.Unlisted).Select(page => page.Route.PublicPath)
                .Concat(prepared.Assets.Concat(browserAssets).Select(asset => SiteUrl.ForFile(asset.RelativeOutputPath, context.Site.BaseUrl).Value))
                .Concat(state.ScopedSearch.Select(projection => SiteUrl.ForFile(projection.RelativeOutputPath, context.Site.BaseUrl).Value))
                .Concat(new[] { "assets/site.css" }.Select(path => SiteUrl.ForFile(path, context.Site.BaseUrl).Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var revision = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                urls,
                context.Site,
                markdown = context.Options.Markdown.Fingerprint,
                runtime = MdxSite.CompiledRuntimeFingerprint,
                componentFiles = state.ComponentInputs,
                sources = registrations.SelectMany(registration => registration.Collection!.Entries).Select(entry => entry.SourceFingerprint),
                assembly = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(DocumentationSite).Assembly.Location))
            })))[..24];
            var prefix = "lithosharp:" + SiteUrl.ForDirectory("", context.Site.BaseUrl).Value + ":";
            using var resource = typeof(DocumentationSite).Assembly.GetManifestResourceStream("LithoSharp.Mdx.Browser/offline.mjs".Replace('/', '.'))!;
            using var reader = new StreamReader(resource);
            var workerSource = "const config=" + JsonSerializer.Serialize(new { urls, cache = prefix + revision, prefix }) + ";\n" + reader.ReadToEnd();
            browserAssets.Add(new("docs:service-worker", "lithosharp-sw.js", System.Text.Encoding.UTF8.GetBytes(workerSource)));
            var manifest = JsonSerializer.Serialize(new
            {
                name = context.Site.Title,
                short_name = context.Site.Title,
                start_url = urls.FirstOrDefault(url => url.EndsWith('/')) ?? SiteUrl.ForDirectory("", context.Site.BaseUrl).Value,
                scope = SiteUrl.ForDirectory("", context.Site.BaseUrl).Value,
                display = "standalone",
                lang = context.Site.Language
            });
            browserAssets.Add(new("docs:manifest", "site.webmanifest", System.Text.Encoding.UTF8.GetBytes(manifest)));
            browserHead += "<link rel=\"manifest\" href=\"" + SiteUrl.ForFile("site.webmanifest", context.Site.BaseUrl).ToAttributeValue() + "\">";
        }
        else if (browserOptions is not null)
        {
            var prefix = JsonSerializer.Serialize("lithosharp:" + SiteUrl.ForDirectory("", context.Site.BaseUrl).Value + ":");
            var retire = "self.addEventListener('install',()=>self.skipWaiting());self.addEventListener('activate',event=>event.waitUntil((async()=>{for(const key of await caches.keys())if(key.startsWith(" + prefix + "))await caches.delete(key);await self.registration.unregister();for(const client of await self.clients.matchAll({type:'window'}))client.postMessage({type:'lithosharp:offline-retired'});})()));";
            browserAssets.Add(new("docs:service-worker", "lithosharp-sw.js", System.Text.Encoding.UTF8.GetBytes(retire)));
        }
        var clientIndex = browserAssets.FindIndex(asset => asset.Id == "docs:client");
        if (clientIndex >= 0)
        {
            var client = browserAssets[clientIndex];
            browserAssets[clientIndex] = new(client.Id, client.RelativeOutputPath, client.Bytes, client.Inputs,
                browserAssets.Where(asset => asset.Id == "docs:service-worker").Select(asset => asset.Id));
        }
        var collections = AddDocumentationCollections(prepared, state, context);
        state.BrowserHead = browserHead;
        this.catalog = catalog;
        this.missingTranslations.Clear();
        this.missingTranslations.AddRange(state.MissingTranslations);
        TranslationReviewResults = state.TranslationReviews;
        return new()
        {
            DocumentSemantics = [.. prepared.DocumentSemantics, .. state.DocumentSemantics],
            ScopedSearch = [.. prepared.ScopedSearch, .. SearchProjections(state, prepared)],
            ContentCollections = collections,
            Assets = [.. prepared.Assets, .. browserAssets],
            Diagnostics = [.. loadDiagnostics, .. prepared.Diagnostics]
        };
    }

    private static IEnumerable<ScopedSearchProjection> SearchProjections(DocumentationPreparation state, SiteBuildContribution prepared)
    {
        foreach (var projection in state.ScopedSearch)
        {
            var registration = state.Registrations.Single(item => item.Options.Id == projection.Collection
                && item.Variant.Version == projection.Version && item.Variant.Locale == projection.Locale);
            IReadOnlyList<ContentEntry<DocumentFrontMatter, MdxDocument>> entries = registration.Options.UseMdx
                ? prepared.ContentCollections.OfType<SiteContentCollection<DocumentFrontMatter, MdxDocument>>()
                    .Single(item => item.Collection.Id == registration.Collection!.Id).Collection.Entries
                : [];
            yield return new(projection.Id, projection.RelativeOutputPath, projection.Collection, projection.Version, projection.Locale,
                entries.Where(static entry => entry.Body.PlainText is not null)
                    .Select(static entry => new KeyValuePair<string, string>(entry.Id.Value, entry.Body.PlainText!)));
        }
    }

    private IReadOnlyList<SiteContentCollection> AddDocumentationCollections(
        SiteBuildContribution prepared, DocumentationPreparation state, SiteBuildContext context)
    {
        var registrations = state.Registrations;
        var catalog = state.Catalog;
        var layout = state.Layout;
        var collections = prepared.ContentCollections.ToList();
        foreach (var registration in registrations.Where(registration => !registration.Options.UseMdx))
            collections.Add(new SiteContentCollection<DocumentFrontMatter, MdxDocument>(registration.Collection!,
                (entry, rendering) => Render(RenderState(entry.FrontMatter), entry, rendering))
            { RendererFingerprint = layout is DocsPageLayout ? "docs-v1" : null, IsThreadSafe = layout is DocsPageLayout });
        foreach (var registration in registrations)
        {
            var id = registration.Collection!.Id;
            var categories = catalog.Pages.Where(page => page.Key.Collection == registration.Options.Id && page.Key.Version == registration.Variant.Version && page.Key.Locale == registration.Variant.Locale && page.Key.Id.StartsWith("category:", StringComparison.Ordinal)).ToArray();
            if (categories.Length > 0)
            {
                var categoryCollection = new ContentCollection<DocumentFrontMatter, DocumentPage>(new(id.Value + ":categories"), registration.Variant.InputDirectory,
                    categories.Select(page => new ContentEntry<DocumentFrontMatter, DocumentPage>(new(page.Key.Id), page.SourcePath,
                        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(page.FrontMatter))), page.FrontMatter, page)),
                    entry => entry.Body.Route, entry => new PageMetadata(entry.FrontMatter.Title, entry.FrontMatter.Description) { Language = registration.Variant.Locale, Document = entry.Body.Key },
                    declaredDependencies: registration.Collection.DeclaredDependencies, transformationId: new("docs-categories-v1"), isCacheable: true);
                collections.Add(new SiteContentCollection<DocumentFrontMatter, DocumentPage>(categoryCollection, (entry, rendering) =>
                    rendering.RenderDocument("<h1>" + Html.Encode(entry.FrontMatter.Title) + "</h1><p>" + Html.Encode(entry.FrontMatter.Description ?? "") + "</p>" +
                        Cards(state, registration, registration.Collection.Entries.Where(page => !page.FrontMatter.Unlisted && page.SourcePath.StartsWith(entry.Id.Value["category:".Length..] + "/", StringComparison.Ordinal)
                            && PagePublicationPolicy.ShouldPublish(registration.Collection.PublicationMapper(page), context.BuildTimestamp, context.Options.EnvironmentName)).ToArray())))
                { RendererFingerprint = "docs-categories-v1" });
            }
            collections.Add(registration.Collection.GeneratePages(new(id.Value + ":tags"), entry => entry.FrontMatter.Unlisted ? [] : entry.FrontMatter.Tags,
                group => new SitePage<IReadOnlyList<ContentEntry<DocumentFrontMatter, MdxDocument>>>(new("tag:" + group.Key),
                    SiteRoute.ForDirectoryIndex(registration.Variant.RoutePrefix.Trim('/') + "/tags/" + Uri.EscapeDataString(group.Key), context.Site.BaseUrl),
                    group.Entries, new PageMetadata(group.Key) { Language = registration.Variant.Locale, RightToLeft = registration.Variant.RightToLeft }),
                (page, rendering) => rendering.RenderDocument("<h1>" + Html.Encode(page.Metadata.Title!) + "</h1>" + Cards(state, registration, page.Content)),
                transformationId: new("docs-tags-v1"), isCacheable: true));
        }
        return collections;
    }

    private string Render(DocumentRenderState renderState, ContentEntry<DocumentFrontMatter, MdxDocument> entry, ContentPageRenderingContext context)
    {
        var registration = renderState.Registration;
        var state = renderState.Preparation;
        var registrations = state.Registrations;
        var catalog = state.Catalog;
        var browserHead = state.BrowserHead;
        var browserOptions = state.Browser;
        var layout = state.Layout;
        var key = new DocumentKey(registration.Options.Id, registration.Variant.Version, registration.Variant.Locale, entry.Id.Value);
        string T(string id, string fallback) => renderState.Messages.TryGetValue(id, out var message) ? message : fallback;
        var selected = entry.FrontMatter.DisplayedSidebar ?? registration.Options.DefaultSidebar ?? registration.Navigation.Keys.First();
        if (!registration.Navigation.TryGetValue(selected, out var navigation))
            throw new ArgumentException($"Unknown sidebar '{selected}'.");
        var breadcrumbs = DocumentCatalog.Breadcrumbs(key, navigation);
        var adjacent = catalog.Adjacent(key, navigation);
        var article = registration.Options.UseMdx ? entry.Body.ToHtmlString() : context.RenderMarkdown(entry.Body.Body);
        context.SetDerivedContent(article);
        // Table-of-contents headings come from the common semantic model for MDX
        // (worker-extracted, line-mapped); Markdown posts keep the shared post
        // compilation path. Only h2/h3 with anchors participate, as before.
        var articleHeadings = registration.Options.UseMdx && entry.Body.Semantics is { } semantics
            ? semantics.Headings
                .Where(heading => heading.OutputLevel is 2 or 3
                    && !string.IsNullOrWhiteSpace(heading.Id)
                    && !string.IsNullOrWhiteSpace(heading.Text))
                .Select(heading => new SiteTemplateHeading(heading.OutputLevel, heading.Id!, heading.Text))
                .ToArray()
            : SiteGenerator.ExtractTemplateHeadings(article);
        var bannerHtml = registration.Variant.Banner is { } banner ? "<aside role=\"note\">" + Html.Encode(banner) + "</aside>" : "";
        var breadcrumbHtml = "<nav aria-label=\"" + Html.Encode(T("breadcrumb", "Breadcrumb")) + "\"><ol>" + string.Concat(breadcrumbs.Select(item => "<li>" + Link(item.Label, item.Url, item.Document == key) + "</li>")) + "</ol></nav>";
        var articleHtml = (!entry.FrontMatter.HideTitle && !HasLevelOneHeading(registration, entry, article) ? "<h1>" + Html.Encode(entry.FrontMatter.Title) + "</h1>" : "") + article;
        var adjacentHtml = "<nav aria-label=\"" + Html.Encode(T("adjacent", "Previous and next documents")) + "\">" + PageLink(adjacent.Previous, "prev") + PageLink(adjacent.Next, "next") + "</nav>";
        var metadataHtml = "";
        var edit = entry.FrontMatter.CustomEditUrl ?? (registration.Options.EditUrl is { } prefix ? prefix.TrimEnd('/') + "/" + string.Join('/', entry.SourcePath.Split('/').Select(Uri.EscapeDataString)) : null);
        if (edit is not null)
            metadataHtml += "<p>" + Link(T("edit", "Edit this page"), SiteUrl.FromAbsolute(edit)) + "</p>";
        if (entry.FrontMatter.LastUpdate is { } update)
            metadataHtml += "<p class=\"docs-last-update\">" + Html.Encode(T("lastUpdated", "Last updated")) + " "
                + (update.Date is { } date ? "<time datetime=\"" + date.ToString("O") + "\">" + Html.Encode(date.ToString("d", System.Globalization.CultureInfo.GetCultureInfo(registration.Variant.Locale))) + "</time> " : "")
                + Html.Encode(update.Author ?? "") + "</p>";
        var variantsHtml = "<nav data-ls-variants aria-label=\"" + Html.Encode(T("variants", "Version and language")) + "\">" + string.Concat(registration.Options.Variants.Select(variant =>
        {
            try
            {
                return Link((variant.Label ?? variant.Version) + " · " + variant.Locale, SiteUrl.FromRoute(catalog.Switch(key, variant.Version, variant.Locale, variant.FallbackDocumentId).Route));
            }
            catch (KeyNotFoundException)
            {
                return "<span aria-disabled=\"true\">" + Html.Encode((variant.Label ?? variant.Version) + " · " + variant.Locale) + "</span>";
            }
        })) + "</nav>";
        var messagesHtml = "<script type=\"application/json\" data-ls-messages>" + JsonSerializer.Serialize(registration.Messages) + "</script>";
        var siteSearch = browserOptions?.SearchScope == DocumentationSearchScope.Site;
        var searchLabel = siteSearch ? T("searchSite", "Search this site") : T("search", "Search this documentation");
        var searchScopeAttributes = siteSearch ? " data-search-scope=\"site\"" : " data-collection=\"" + Html.Encode(key.Collection) + "\" data-version=\"" + Html.Encode(key.Version) + "\"";
        var searchHtml = browserOptions is { Search: true }
            ? "<section data-ls-search data-index=\"" + Html.Encode(registration.SearchUrl ?? "") + "\"" + searchScopeAttributes
            + " data-locale=\"" + Html.Encode(key.Locale) + "\"><label>" + Html.Encode(searchLabel)
            + "<input type=\"search\" aria-label=\"" + Html.Encode(searchLabel) + "\"></label><p role=\"status\" aria-live=\"polite\"></p><div data-results></div></section>"
            : "";
        // Preserve the original composite body and its ordering for existing custom layouts.
        var body = searchHtml + messagesHtml + bannerHtml + breadcrumbHtml + articleHtml + adjacentHtml + metadataHtml + variantsHtml;
        var layoutContext = context.CreateLayoutContext();
        return layout.Render(new SitePage<PageLayoutContent>(new("docs:" + key), context.Route,
            new(Html.UnsafeRaw(body))
            {
                DocumentationChrome = new(Html.UnsafeRaw(messagesHtml + bannerHtml + articleHtml + metadataHtml))
                {
                    Breadcrumbs = Html.UnsafeRaw(breadcrumbHtml),
                    Search = searchHtml.Length == 0 ? null : Html.UnsafeRaw(searchHtml),
                    Variants = Html.UnsafeRaw(variantsHtml),
                    Adjacent = Html.UnsafeRaw(adjacentHtml),
                    Headings = entry.FrontMatter.HideTableOfContents ? [] : articleHeadings
                },
                Sidebar = Html.UnsafeRaw(RenderNavigation(navigation, key)),
                Head = Html.UnsafeRaw(browserHead),
                IncludeDefaultScript = browserOptions is null,
                TableOfContents = entry.FrontMatter.HideTableOfContents || articleHeadings.Count == 0 ? null : new TableOfContentsComponent().Render(articleHeadings, layoutContext)
            }, context.Metadata), layoutContext).ToHtmlString();
    }

    private static bool HasLevelOneHeading(
        Registration registration, ContentEntry<DocumentFrontMatter, MdxDocument> entry, string article) =>
        registration.Options.UseMdx && entry.Body.Semantics is { } semantics
            ? semantics.Headings.Any(heading => heading.RawLevel == 1)
            : HtmlFacts.Parse(article).Elements.Any(element => element.Name == "h1" && element.Namespace == HtmlNamespaces.Html);
    private static string Cards(DocumentationPreparation state, Registration registration, IReadOnlyList<ContentEntry<DocumentFrontMatter, MdxDocument>> entries) =>
        "<ul>" + string.Concat(entries.Select(entry => "<li>" + Link(entry.FrontMatter.Title, SiteUrl.FromRoute(state.Catalog.Resolve(
            new(registration.Options.Id, registration.Variant.Version, registration.Variant.Locale, entry.Id.Value)).Route)) + "</li>")) + "</ul>";
    private static string Link(string label, SiteUrl? url, bool current = false) => url is null ? Html.Encode(label) : "<a href=\"" + url.ToAttributeValue() + "\"" + (current ? " aria-current=\"page\"" : "") + ">" + Html.Encode(label) + "</a>";
    private static string PageLink(DocumentPage? page, string relation) => page is null ? "" : "<a rel=\"" + relation + "\" href=\"" + SiteUrl.FromRoute(page.Route).ToAttributeValue() + "\">" + Html.Encode(page.FrontMatter.Title) + "</a>";
    private static string RenderNavigation(IReadOnlyList<DocumentNavigationItem> items, DocumentKey current)
    {
        string List(IReadOnlyList<DocumentNavigationItem> nodes) => "<ul>" + string.Concat(nodes.Select(node => "<li>" +
            (node.Children.Count > 0 ? "<details" + (!node.Collapsed || DocumentCatalog.Breadcrumbs(current, [node]).Count > 0 ? " open" : "") + "><summary>" + Link(node.Label, node.Url) + "</summary>" + List(node.Children) + "</details>"
                : node.Document == current ? "<a aria-current=\"page\" href=\"" + node.Url!.ToAttributeValue() + "\">" + Html.Encode(node.Label) + "</a>" : Link(node.Label, node.Url)) + "</li>")) + "</ul>";
        return "<aside id=\"docs-sidebar\" class=\"docs-sidebar\" data-docs-sidebar><nav aria-label=\"" + SiteText.Label(current.Locale, "Documentation navigation") + "\">" + List(items) + "</nav></aside>";
    }
    private static MdxPublicData PublicData(DocumentRenderState state, ContentEntry<DocumentFrontMatter, MdxDocument> entry)
    {
        var messages = state.Messages;
        return new(JsonSerializer.SerializeToElement(new { frontMatter = new { title = entry.FrontMatter.Title }, messages }),
            JsonSerializer.SerializeToElement(new
            {
                type = "object",
                additionalProperties = false,
                properties = new
                {
                    frontMatter = new { type = "object", additionalProperties = false, properties = new { title = new { type = "string" } } },
                    messages = new { type = "object", additionalProperties = false, properties = messages.Keys.ToDictionary(key => key, _ => new { type = "string" }) }
                }
            }));
    }
    private string Message(Registration registration, string id, string fallback)
    {
        if (Translations is null)
            return fallback;
        try
        {
            return Translations.Get(registration.Variant.Locale, id, TranslationPolicy) ?? "";
        }
        catch (KeyNotFoundException) when (TranslationPolicy == MissingTranslationPolicy.Source)
        {
            return fallback;
        }
    }
    private Dictionary<string, string> UiMessages(Registration registration) => new Dictionary<string, string>
    {
        ["lastUpdated"] = "Last updated",
        ["theme"] = "Theme",
        ["system"] = "system",
        ["light"] = "light",
        ["dark"] = "dark",
        ["dismiss"] = "Dismiss",
        ["offlineUpdate"] = "Update offline content",
        ["searching"] = "Searching…",
        ["results"] = "{count} results",
        ["searchUnavailable"] = "Search unavailable. You can still browse this documentation.",
        ["copy"] = "Copy",
        ["copied"] = "Copied",
        ["copyUnavailable"] = "Copy unavailable"
        ,
        ["breadcrumb"] = "Breadcrumb",
        ["adjacent"] = "Previous and next documents",
        ["variants"] = "Version and language",
        ["edit"] = "Edit this page",
        ["searchSite"] = "Search this site",
        ["search"] = "Search this documentation"
    }.ToDictionary(pair => pair.Key, pair => Message(registration, pair.Key, pair.Value), StringComparer.Ordinal);
    private static async Task<IReadOnlyDictionary<string, DocumentCategory>> ReadCategoriesAsync(string root, Dictionary<string, DocumentationInput> inputs, CancellationToken cancellationToken)
    {
        var categories = new Dictionary<string, DocumentCategory>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "_category_.*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (Path.GetExtension(file) is not (".json" or ".yml" or ".yaml"))
                continue;
            var bytes = await ContentPath.ReadAllBytesAsync(root, file, cancellationToken).ConfigureAwait(false);
            CaptureInput(inputs, root, file, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            DocumentCategory category;
            if (Path.GetExtension(file) == ".json")
            {
                using var json = JsonDocument.Parse(bytes);
                void Check(JsonElement element)
                {
                    if (element.ValueKind != JsonValueKind.Object)
                        return;
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!names.Add(property.Name))
                            throw new ArgumentException("Duplicate category key: " + property.Name);
                        Check(property.Value);
                    }
                }
                Check(json.RootElement);
                category = json.RootElement.Deserialize<DocumentCategory>(new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                }) ?? throw new ArgumentException("Category metadata must be an object.");
            }
            else
            {
                var parsed = MarkdownContentCollectionLoader<DocumentCategory>.ParseYaml(System.Text.Encoding.UTF8.GetString(bytes), Path.GetRelativePath(root, file), 1, cancellationToken);
                if (!parsed.IsSuccess)
                    throw new SiteBuildExtensionException(parsed.Diagnostics);
                var bound = new ReflectionContentFrontMatterBinder<DocumentCategory>().Bind(parsed.Value!, new Diagnostics.SiteSourceLocation(Path.GetRelativePath(root, file)));
                if (!bound.IsSuccess)
                    throw new SiteBuildExtensionException(bound.Diagnostics);
                category = bound.Value!;
            }
            if (category.Link is { Type: not ("doc" or "generated-index") })
                throw new ArgumentException("Category link type must be doc or generated-index.");
            categories.Add(Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Replace('\\', '/').Trim('.'), category);
        }
        return categories;
    }
    private static async Task<DocumentUpdate?> ReadGitUpdateAsync(string root, string sourcePath, CancellationToken cancellationToken)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "log", "-1", "--format=%aI%n%an", "--", sourcePath })
            start.ArgumentList.Add(argument);
        ChildProcess.Configure(start);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Git did not start.");
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        using var outputDrain = ChildProcess.CreateOutputDrain(cancellationToken);
        var outputToken = outputDrain?.Token ?? cancellationToken;
        var output = stdout.ReadToEndAsync(outputToken);
        var error = stderr.ReadToEndAsync(outputToken);
        try
        {
            await ChildProcess.WaitForExitAsync(process, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
        finally
        {
            if (outputDrain is not null)
                await ChildProcess.FinishOutputAsync(outputDrain, Task.WhenAll(output, error)).ConfigureAwait(false);
        }
        if (outputDrain is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (output.IsCanceled || error.IsCanceled)
                throw new IOException("The Git metadata pipes did not close after the process exited.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Git metadata failed: " + await error.ConfigureAwait(false));
        var lines = (await output.ConfigureAwait(false)).Split('\n');
        return DateTimeOffset.TryParse(lines[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? new() { Date = date, Author = lines.ElementAtOrDefault(1)?.TrimEnd('\r') } : null;
    }
    private static StringComparer InputPathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private sealed record DocumentationInput(string Root, string Hash);
    private sealed record DocumentationInputManifest(string Root, bool UseMdx, string[] Files);
    private sealed record DocumentRenderState(Registration Registration, DocumentationPreparation Preparation, IReadOnlyDictionary<string, string> Messages);
    private sealed class DocumentationPreparation(
        Registration[] registrations, DocumentCatalog catalog, string browserHead, DocumentationBrowserOptions? browser,
        IPageLayout<PageLayoutContent> layout, IReadOnlyList<DocumentKey> missingTranslations,
        IReadOnlyList<DocumentTranslationReviewResult> translationReviews, DocumentSemanticSnapshot? semantics,
        IReadOnlyList<BuildInput> componentInputs)
    {
        internal Registration[] Registrations { get; } = registrations;
        internal DocumentCatalog Catalog { get; } = catalog;
        internal string BrowserHead { get; set; } = browserHead;
        internal DocumentationBrowserOptions? Browser { get; } = browser;
        internal IPageLayout<PageLayoutContent> Layout { get; } = layout;
        internal IReadOnlyList<DocumentKey> MissingTranslations { get; } = missingTranslations;
        internal IReadOnlyList<DocumentTranslationReviewResult> TranslationReviews { get; } = translationReviews;
        internal IReadOnlyList<DocumentSemanticSnapshot> DocumentSemantics { get; } = semantics is null ? [] : [semantics];
        internal IReadOnlyList<BuildInput> ComponentInputs { get; } = BuildInput.Snapshot(componentInputs);
        internal IReadOnlyList<ScopedSearchProjection> ScopedSearch { get; } = browser is { Search: true, Algolia: null }
            ? Array.AsReadOnly(registrations.Select(registration => new ScopedSearchProjection(
                "docs:search:" + registration.Collection!.Id.Value, registration.Variant.RoutePrefix.Trim('/') + "/_search.json",
                registration.Options.Id, registration.Variant.Version, registration.Variant.Locale)).ToArray()) : [];
    }
    private DocumentRenderState RenderState(DocumentFrontMatter frontMatter) =>
        renderStates.TryGetValue(frontMatter, out var state) ? state
            : throw new InvalidOperationException("The documentation entry has no captured catalog.");

    private static void CaptureInput(Dictionary<string, DocumentationInput> inputs, string root, string file, string hash)
    {
        file = Path.GetFullPath(file);
        if (inputs.TryGetValue(file, out var previous) && previous.Hash != hash)
            throw MdxWorker.Failure("LSMDX005", "A documentation input changed while loading; retry the build.");
        inputs[file] = new(Path.GetFullPath(root), hash);
    }
    private static string[] CaptureInputFiles(string root, bool useMdx, CancellationToken cancellationToken)
    {
        var discovery = ContentPath.Discover(root, useMdx ? [".md", ".mdx"] : [".md"], cancellationToken);
        if (discovery.Diagnostics.Any(diagnostic => diagnostic.Severity == LithoSharp.Diagnostics.SiteDiagnosticSeverity.Error))
            throw new SiteBuildExtensionException(discovery.Diagnostics);
        var files = discovery.Files.Select(file => Path.GetFullPath(file.FullPath)).ToList();
        foreach (var file in Directory.EnumerateFiles(root, "_category_.*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(file) is ".json" or ".yml" or ".yaml")
                files.Add(Path.GetFullPath(file));
        }
        return files.Distinct(InputPathComparer).Order(InputPathComparer).ToArray();
    }
    private static async Task ValidateDocumentationInputsAsync(
        IReadOnlyDictionary<string, DocumentationInput> inputs, IReadOnlyList<DocumentationInputManifest> manifests,
        CancellationToken cancellationToken)
    {
        foreach (var manifest in manifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!manifest.Files.SequenceEqual(CaptureInputFiles(manifest.Root, manifest.UseMdx, cancellationToken), InputPathComparer))
                throw MdxWorker.Failure("LSMDX005", "The documentation input manifest changed after inspection; retry the build.");
        }
        foreach (var (file, input) in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var bytes = await ContentPath.ReadAllBytesAsync(input.Root, file, cancellationToken).ConfigureAwait(false);
                if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != input.Hash)
                    throw MdxWorker.Failure("LSMDX005", "A documentation input changed after inspection; retry the build.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw MdxWorker.Failure("LSMDX005", "A documentation input is no longer available; retry the build.");
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => mdx.DisposeAsync();

    private sealed class Registration(DocumentationCollection options, DocumentVariant variant) : IContentCollectionLoader<DocumentFrontMatter, MdxDocument>
    {
        internal DocumentationCollection Options { get; } = options;
        internal DocumentVariant Variant { get; } = variant;
        internal ContentCollection<DocumentFrontMatter, MdxDocument>? Collection { get; set; }
        internal string? SearchUrl { get; set; }
        internal IReadOnlyDictionary<string, DocumentCategory> Categories { get; set; } = new Dictionary<string, DocumentCategory>();
        internal IReadOnlyDictionary<string, IReadOnlyList<DocumentNavigationItem>> Navigation { get; set; } = new Dictionary<string, IReadOnlyList<DocumentNavigationItem>>();
        internal IReadOnlyDictionary<string, string> Messages { get; set; } = new Dictionary<string, string>();
        public ValueTask<ContentLoadResult<DocumentFrontMatter, MdxDocument>> LoadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ContentLoadResult<DocumentFrontMatter, MdxDocument>.Success(Collection ?? throw new InvalidOperationException("Prepare documentation before its MDX extension.")));
    }
}
