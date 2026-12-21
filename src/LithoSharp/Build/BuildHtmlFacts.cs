using ParsedHtmlText = global::LithoSharp.HtmlParsing.HtmlText;
using System.Text;
using LithoSharp.HtmlParsing;
using LithoSharp.Quality;
using LithoSharp.Search;
using LithoSharp.Internal;

namespace LithoSharp.Build;

[Flags]
internal enum HtmlRawFactsDemand { None = 0, Search = 1, Quality = 2 }

internal sealed partial class BuildHtmlFacts : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<Key, Task<HtmlConsumerFacts>> entries = new();
    private readonly SemaphoreSlim parser = new(1, 1);
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken lifetimeToken;
    private readonly bool qualityRequired;
    private HtmlRawFactsDemand rawDemand;
    private long retainedBytes;
    private int parseCount;
    private int reuseCount;
    private bool qualityPhase;
    private bool closed;
    private bool disposed;

    internal BuildHtmlFacts(CancellationToken buildCancellation, bool qualityRequired = true,
        HtmlRawFactsDemand rawDemand = HtmlRawFactsDemand.None)
    {
        if ((rawDemand & ~(HtmlRawFactsDemand.Search | HtmlRawFactsDemand.Quality)) != 0)
            throw new ArgumentOutOfRangeException(nameof(rawDemand));
        if (!qualityRequired && (rawDemand & HtmlRawFactsDemand.Quality) != 0)
            throw new ArgumentException("Quality raw demand requires a Quality phase.", nameof(rawDemand));
        this.qualityRequired = qualityRequired;
        this.rawDemand = rawDemand;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(buildCancellation);
        lifetimeToken = lifetime.Token;
    }

    internal (int ParseCount, int ReuseCount, long RetainedBytes, int EntryCount) Counters
    {
        get
        {
            lock (gate)
                return (parseCount, reuseCount, retainedBytes, entries.Count);
        }
    }

    internal HtmlConsumerFacts Get(string source, CancellationToken consumerCancellation) =>
        GetAsync(source, consumerCancellation).GetAwaiter().GetResult().Facts;

    internal bool RequiresQualityRaw => (rawDemand & HtmlRawFactsDemand.Quality) != 0;

    internal void RequireQualityOrigins()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (RequiresQualityRaw)
                return;
            if (!qualityRequired || closed || qualityPhase || entries.Count != 0 || parseCount != 0)
                throw new InvalidOperationException("Source origin demand must be declared before the first shared HTML parse.");
            rawDemand |= HtmlRawFactsDemand.Quality;
        }
    }

    internal async Task<HtmlRawAttributeFacts> GetRawAsync(string source, CancellationToken consumerCancellation,
        HtmlTreeOptions? options = null)
    {
        if ((rawDemand & HtmlRawFactsDemand.Search) == 0)
            throw new InvalidOperationException("Search raw demand was not declared before the first flight.");
        var result = await GetProjectionAsync(source, consumerCancellation, options, search: true).ConfigureAwait(false);
        return result.Facts.RawAttributes;
    }

    internal async Task<HtmlRawAttributeFacts> GetQualityRawAsync(string source, CancellationToken consumerCancellation,
        HtmlTreeOptions? options = null)
    {
        if (!RequiresQualityRaw)
            throw new InvalidOperationException("Quality raw demand was not declared before the first flight.");
        var result = await GetProjectionAsync(source, consumerCancellation, options, search: false).ConfigureAwait(false);
        return result.Facts.RawAttributes;
    }

    internal Task<(HtmlConsumerFacts Facts, bool NewParse)> GetAsync(string source,
        CancellationToken consumerCancellation, HtmlTreeOptions? options = null) =>
        GetProjectionAsync(source, consumerCancellation, options, search: true);

    internal async Task<(QualityHtmlFacts Facts, bool NewParse)> GetQualityAsync(string source,
        CancellationToken consumerCancellation)
    {
        var result = await GetProjectionAsync(source, consumerCancellation, null, search: false).ConfigureAwait(false);
        return (result.Facts.ToQuality(), result.NewParse);
    }

    internal async Task<(QualityHtmlFacts Facts, HtmlReferenceSnapshot Snapshot, bool NewParse)> GetQualityReferencesAsync(
        string source, HtmlPageIdentity identity, Uri pageUrl, CancellationToken consumerCancellation)
    {
        if (!RequiresQualityRaw)
            throw new InvalidOperationException("Reference snapshots require declared Quality raw demand.");
        return await GetQualitySnapshotAsync(source, identity, pageUrl, consumerCancellation).ConfigureAwait(false);
    }

    internal async Task<(QualityHtmlFacts Facts, HtmlReferenceSnapshot Snapshot, bool NewParse)> GetQualitySnapshotAsync(
        string source, HtmlPageIdentity identity, Uri pageUrl, CancellationToken consumerCancellation)
    {
        var result = await GetProjectionAsync(source, consumerCancellation, null, search: false).ConfigureAwait(false);
        var facts = result.Facts.ToQuality();
        var raw = RequiresQualityRaw ? result.Facts.RawAttributes : null;
        using var bindingCancellation = CancellationTokenSource.CreateLinkedTokenSource(consumerCancellation, lifetimeToken);
        var snapshot = BindQualityCore(facts, raw, identity, pageUrl, bindingCancellation.Token);
        return (facts, snapshot, result.NewParse);
    }

    internal static HtmlReferenceSnapshot BindDecodedQuality(QualityHtmlFacts facts, HtmlPageIdentity identity,
        Uri pageUrl, CancellationToken token) => BindQualityCore(facts, null, identity, pageUrl, token);

    private static HtmlReferenceSnapshot BindQualityCore(QualityHtmlFacts facts, HtmlRawAttributeFacts? raw,
        HtmlPageIdentity identity, Uri pageUrl, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(pageUrl);
        if (!pageUrl.IsAbsoluteUri || !string.Equals(pageUrl.AbsolutePath, identity.PublicPath, StringComparison.Ordinal))
            throw new ArgumentException("The page URL must identify the bound public route.", nameof(pageUrl));
        raw?.RequireComplete();
        var resolutionBase = pageUrl;
        if (facts.BaseHref is not null && Uri.TryCreate(pageUrl, facts.BaseHref, out var declaredBase))
            resolutionBase = declaredBase;
        var references = new List<HtmlReference>();
        var cssReferences = new List<HtmlReference>();
        var cssReasons = new List<HtmlFactsCoverageReason>();
        var positions = new List<HtmlSnapshotPosition>();
        var anchors = new List<HtmlAnchorSnapshot>();
        var metadata = new List<HtmlMetadataSnapshot>();
        var canonicals = new List<HtmlCanonicalSnapshot>();
        if (raw is not null && raw.Elements.Count != facts.Elements.Length)
            throw new InvalidOperationException("Shared raw/Quality element order differs.");
        for (var i = 0; i < facts.Elements.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var element = facts.Elements[i];
            var material = raw?.Elements[i];
            if (material is not null && (material.Ordinal != i || material.Name != element.Name || material.Attributes.Count != element.Attributes.Length
                || !material.Attributes.Zip(element.Attributes).All(pair => pair.First.Name == pair.Second.Name
                    && pair.First.Namespace == pair.Second.Namespace && pair.First.Value.Decoded == pair.Second.Value)))
                throw new InvalidOperationException("Shared raw/Quality attributes differ.");
            positions.Add(new(element.Line, element.Column, material?.Source));
            Anchor("id");
            if (element.Name == "a")
                Anchor("name");
            if (element.Name == "meta")
                metadata.Add(new(i, Value("name"), Value("property"), Value("content"),
                Attribute("content")?.Value, Attribute("name")?.Value, Attribute("property")?.Value));
            var canonical = SiteQualityValidator.HasRel(element, "canonical");
            if (element.Name == "link" && canonical)
            {
                var href = Value("href");
                Uri? address = null;
                if (href is not null && Uri.TryCreate(resolutionBase, href, out var resolved))
                    address = resolved;
                canonicals.Add(new(i, href, address, Attribute("href")?.Value));
            }
            var style = Value("style");
            if (element.Name == "style" || style is not null)
            {
                var css = element.Name == "style" ? element.StyleText! : style!;
                var collected = CssUrlScanner.CollectCandidates(css, token, includeImports: element.Name == "style");
                cssReasons.AddRange(collected.Coverage.Reasons);
                HtmlSourceMap? input = element.Name == "style"
                    ? raw?.Materials?.Styles.GetValueOrDefault(i)
                    : Attribute("style") is { } styleAttribute ? HtmlSourceMap.FromRaw(styleAttribute.Value, HtmlFactsProjection.InlineCss) : null;
                if (input is not null && input.Value != css)
                    throw new InvalidOperationException("Paired CSS input differs.");
                var ordinal = 0;
                foreach (var candidate in collected.Candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var issue = SiteQualityUrlRules.Resolve(candidate.Value, true, resolutionBase, out var address);
                    cssReferences.Add(new(i, element.Name == "style" ? "#style" : "style", ordinal++,
                        element.Name == "style" ? null : Attribute("style")?.Value, candidate.Value, address, issue,
                        HtmlReferenceRole.Css, false, true, element.Name == "style" ? candidate.Value : style,
                        input?.Compose(candidate.Value, candidate.Source, candidate.Mapping, HtmlFactsProjection.InlineCss)));
                }
            }
            if (element.Name == "base")
            {
                Add("href", HtmlReferenceRole.Base, false, false);
                continue;
            }
            if (canonical)
            {
                Add("href", HtmlReferenceRole.Canonical, false, false);
                continue;
            }
            if (!element.Attributes.Any(attribute => attribute.Name is "href" or "src" or "srcset" or "poster")
                && !(element.Name == "object" && QualityHtmlFacts.Attribute(element, "data") is not null)
                && !(element.Name == "form" && QualityHtmlFacts.Attribute(element, "action") is not null)
                && !(element.Name == "meta" && QualityHtmlFacts.Attribute(element, "property") is not null))
                continue;
            Add("href", element.Name is "a" or "area" ? HtmlReferenceRole.Navigation : HtmlReferenceRole.Resource,
                element.Name is "a" or "area", element.Name is not ("a" or "area"));
            Add("src", HtmlReferenceRole.Resource, false, true);
            Add("poster", HtmlReferenceRole.Resource, false, true);
            if (element.Name == "object")
                Add("data", HtmlReferenceRole.Resource, false, true);
            if (element.Name == "form")
                Add("action", HtmlReferenceRole.FormAction, true, false);
            var srcset = Value("srcset");
            if (srcset is not null)
            {
                var candidate = 0;
                foreach (var value in SrcsetUrlScanner.ReadCandidates(srcset, token))
                    Capture("srcset", Attribute("srcset")?.Value, srcset, value.Value, HtmlReferenceRole.SrcsetCandidate,
                        false, true, candidate++, value.Source);
            }
            if (string.Equals(QualityHtmlFacts.Attribute(element, "property"), "og:image", StringComparison.OrdinalIgnoreCase))
            {
                var content = Attribute("content");
                var decoded = Value("content");
                Capture("content", content?.Value, decoded, decoded ?? string.Empty, HtmlReferenceRole.MetaImage, false, true, 0);
            }

            string? Value(string name) => QualityHtmlFacts.Attribute(element, name);
            HtmlRawAttributeSnapshot? Attribute(string name) => material?.Attributes.FirstOrDefault(a => a.Namespace is null && a.Name == name);
            void Anchor(string name)
            {
                if (Value(name) is { Length: > 0 } value)
                    anchors.Add(new(i, name, value, Attribute(name)?.Value));
            }
            void Add(string name, HtmlReferenceRole role, bool navigation, bool resource)
            {
                if (Value(name) is { } value)
                    Capture(name, Attribute(name)?.Value, value, value, role, navigation, resource, 0);
            }
            void Capture(string name, HtmlRawValueSnapshot? value, string? decoded, string unresolved, HtmlReferenceRole role,
                bool navigation, bool resource, int candidate, HtmlSpan? candidateRange = null)
            {
                token.ThrowIfCancellationRequested();
                var issue = SiteQualityUrlRules.Resolve(unresolved, resource,
                    role == HtmlReferenceRole.Base ? pageUrl : resolutionBase, out var resolved);
                var origin = value is null ? null : HtmlSourceMap.FromRaw(value, HtmlFactsProjection.References);
                references.Add(new(i, name, candidate, value, unresolved, resolved, issue, role, navigation, resource, decoded,
                    candidateRange is { } range ? origin?.Slice(range) : origin));
            }
        }
        token.ThrowIfCancellationRequested();
        var coverage = Enum.GetValues<HtmlFactsProjection>().Select(projection => projection switch
        {
            HtmlFactsProjection.RawAttributes => new HtmlFactsProjectionCoverage(projection,
                raw is null ? HtmlFactsCoverageStatus.NotRequested : HtmlFactsCoverageStatus.Complete, []),
            HtmlFactsProjection.InlineCss => new HtmlFactsProjectionCoverage(projection,
                cssReasons.Count == 0 ? HtmlFactsCoverageStatus.Complete : HtmlFactsCoverageStatus.Partial, cssReasons),
            HtmlFactsProjection.Search => new HtmlFactsProjectionCoverage(projection, HtmlFactsCoverageStatus.NotRequested, []),
            HtmlFactsProjection.Headings => new HtmlFactsProjectionCoverage(projection,
                raw?.Materials is null ? HtmlFactsCoverageStatus.NotRequested : HtmlFactsCoverageStatus.Complete, []),
            _ => new HtmlFactsProjectionCoverage(projection, HtmlFactsCoverageStatus.Complete, []),
        });
        var sourceCoverage = Enum.GetValues<HtmlFactsProjection>().Select(projection =>
        {
            if (raw is null)
                return new HtmlFactsProjectionCoverage(projection, HtmlFactsCoverageStatus.NotRequested, []);
            IEnumerable<HtmlFactsCoverageReason> reasons = projection switch
            {
                HtmlFactsProjection.References => references.Where(reference => reference.Value is not null)
                    .SelectMany(reference => reference.Candidate?.Coverage.Reasons ?? [new("reference_candidate_source_unavailable", null)]),
                HtmlFactsProjection.InlineCss => cssReferences.SelectMany(reference =>
                    reference.Candidate?.Coverage.Reasons ?? [new("css_candidate_source_unavailable", null)]),
                HtmlFactsProjection.Metadata => raw.Materials?.Title.Coverage.Reasons ?? [],
                HtmlFactsProjection.Headings => raw.Materials?.Headings.SelectMany(h => h.Text.Coverage.Reasons.Concat(h.SearchTitle.Coverage.Reasons)) ?? [],
                _ => [],
            };
            if (projection == HtmlFactsProjection.Search)
                return new HtmlFactsProjectionCoverage(projection, HtmlFactsCoverageStatus.NotRequested, []);
            var errors = reasons.ToArray();
            return new HtmlFactsProjectionCoverage(projection, errors.Length == 0 ? HtmlFactsCoverageStatus.Complete : HtmlFactsCoverageStatus.Partial, errors);
        });
        return new(identity, pageUrl, resolutionBase, facts.Title, positions, anchors, metadata, canonicals,
            references, cssReferences, coverage, raw?.Materials?.Title, raw?.Materials?.Headings, sourceCoverage);
    }
}
