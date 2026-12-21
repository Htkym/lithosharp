using System.Collections.ObjectModel;
using System.Text;
using LithoSharp.Pages;
using LithoSharp.Routing;

namespace LithoSharp.Content;

public delegate SiteRoute ContentRouteConvention<TFrontMatter, TBody>(
    ContentEntry<TFrontMatter, TBody> entry)
    where TFrontMatter : notnull
    where TBody : notnull;

public delegate PageMetadata ContentPublicationMapper<TFrontMatter, TBody>(
    ContentEntry<TFrontMatter, TBody> entry)
    where TFrontMatter : notnull
    where TBody : notnull;

public sealed class ContentCollection<TFrontMatter, TBody>
    where TFrontMatter : notnull
    where TBody : notnull
{
    public ContentCollection(ContentCollectionId id, string inputRoot, IEnumerable<ContentEntry<TFrontMatter, TBody>> entries,
        ContentRouteConvention<TFrontMatter, TBody> routeConvention, ContentPublicationMapper<TFrontMatter, TBody> publicationMapper)
        : this(id, inputRoot, entries, routeConvention, publicationMapper, layoutId: null) { }

    /// <summary>For caching, declare every external delegate/comparer dependency and a stable transformationId that changes whenever the rules change.</summary>
    /// <remarks>The default ordering is ordinal entry ID.</remarks>
    internal ContentCollection(
        ContentCollectionId id,
        string inputRoot,
        IEnumerable<ContentEntry<TFrontMatter, TBody>> entries,
        ContentRouteConvention<TFrontMatter, TBody> routeConvention,
        ContentPublicationMapper<TFrontMatter, TBody> publicationMapper,
        ContentLayoutId? layoutId = null,
        IComparer<ContentEntry<TFrontMatter, TBody>>? orderingComparer = null,
        IEnumerable<ContentDependency>? declaredDependencies = null,
        ContentTransformationId? transformationId = null,
        bool isCacheable = false)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(inputRoot);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(routeConvention);
        ArgumentNullException.ThrowIfNull(publicationMapper);
        if (string.IsNullOrWhiteSpace(inputRoot))
        {
            throw new ArgumentException("A content input root must not be empty.", nameof(inputRoot));
        }

        if (isCacheable && transformationId is null)
        {
            throw new ArgumentException(
                "A cacheable content collection requires a stable transformation identifier.",
                nameof(transformationId));
        }

        Id = id;
        // Validate Unicode without changing the filesystem path.
        _ = inputRoot.Normalize(NormalizationForm.FormC);
        InputRoot = inputRoot;
        RouteConvention = routeConvention;
        PublicationMapper = publicationMapper;
        LayoutId = layoutId;
        OrderingComparer = orderingComparer ?? ContentEntryIdComparer.Instance;
        Entries = SnapshotEntries(entries, OrderingComparer);
        DeclaredDependencies = ContentDependency.Snapshot(declaredDependencies);
        TransformationId = transformationId;
        IsCacheable = isCacheable;
    }

    public ContentCollectionId Id { get; }

    internal string InputRoot { get; }

    public IReadOnlyList<ContentEntry<TFrontMatter, TBody>> Entries { get; }

    internal ContentRouteConvention<TFrontMatter, TBody> RouteConvention { get; }

    internal ContentPublicationMapper<TFrontMatter, TBody> PublicationMapper { get; }

    internal ContentLayoutId? LayoutId { get; }

    internal IComparer<ContentEntry<TFrontMatter, TBody>> OrderingComparer { get; }

    internal IReadOnlyList<ContentDependency> DeclaredDependencies { get; }

    internal ContentTransformationId? TransformationId { get; }

    internal bool IsCacheable { get; }

    internal string? StaticSchemaJson { get; init; }

    public IEnumerable<GuideSource> ToPages(Func<ContentEntry<TFrontMatter, TBody>, string> markdown,
        DateTimeOffset asOf, string environment = "Production")
    {
        ArgumentNullException.ThrowIfNull(markdown);
        foreach (var entry in Entries)
        {
            var metadata = PublicationMapper(entry);
            if (!Publishing.PagePublicationPolicy.ShouldPublish(metadata, asOf, environment))
                continue;
            yield return new GuideSource(entry.SourcePath, markdown(entry))
            {
                Title = metadata.Title,
                Route = RouteConvention(entry).PublicPath,
                Language = metadata.Language
            };
        }
    }

    private static ReadOnlyCollection<ContentEntry<TFrontMatter, TBody>> SnapshotEntries(
        IEnumerable<ContentEntry<TFrontMatter, TBody>> entries,
        IComparer<ContentEntry<TFrontMatter, TBody>> comparer)
    {
        var values = entries.ToArray();
        if (values.Any(static entry => entry is null))
        {
            throw new ArgumentException("Content entries must not contain null.", nameof(entries));
        }

        if (values
            .GroupBy(static entry => entry.Id)
            .Any(static group => group.Skip(1).Any()))
        {
            throw new ArgumentException("Content entry identifiers must be unique.", nameof(entries));
        }

        Array.Sort(values, new DeterministicComparer(comparer));
        return Array.AsReadOnly(values);
    }

    private sealed class ContentEntryIdComparer : IComparer<ContentEntry<TFrontMatter, TBody>>
    {
        public static ContentEntryIdComparer Instance { get; } = new();

        public int Compare(
            ContentEntry<TFrontMatter, TBody>? x,
            ContentEntry<TFrontMatter, TBody>? y) =>
            StringComparer.Ordinal.Compare(x?.Id.Value, y?.Id.Value);
    }

    private sealed class DeterministicComparer(
        IComparer<ContentEntry<TFrontMatter, TBody>> comparer)
        : IComparer<ContentEntry<TFrontMatter, TBody>>
    {
        public int Compare(
            ContentEntry<TFrontMatter, TBody>? x,
            ContentEntry<TFrontMatter, TBody>? y)
        {
            var result = comparer.Compare(x, y);
            return result != 0
                ? result
                : StringComparer.Ordinal.Compare(x?.Id.Value, y?.Id.Value);
        }
    }
}
