using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal sealed class JsonContentCollectionLoader<TFrontMatter, TBody>
    : IContentCollectionLoader<TFrontMatter, TBody>
    where TFrontMatter : notnull
    where TBody : notnull
{
    private readonly string inputRoot;
    private readonly ContentCollectionId collectionId;
    private readonly IContentFrontMatterBinder<TFrontMatter> binder;
    private readonly Func<JsonElement, TBody> bodyFactory;
    private readonly ContentRouteConvention<TFrontMatter, TBody> routeConvention;
    private readonly ContentPublicationMapper<TFrontMatter, TBody> publicationMapper;
    private readonly ContentLayoutId? layoutId;

    public JsonContentCollectionLoader(
        string inputRoot,
        ContentCollectionId collectionId,
        IContentFrontMatterBinder<TFrontMatter> binder,
        Func<JsonElement, TBody> bodyFactory,
        ContentRouteConvention<TFrontMatter, TBody> routeConvention,
        ContentPublicationMapper<TFrontMatter, TBody> publicationMapper,
        ContentLayoutId? layoutId = null)
    {
        this.inputRoot = inputRoot ?? throw new ArgumentNullException(nameof(inputRoot));
        this.collectionId = collectionId ?? throw new ArgumentNullException(nameof(collectionId));
        this.binder = binder ?? throw new ArgumentNullException(nameof(binder));
        this.bodyFactory = bodyFactory ?? throw new ArgumentNullException(nameof(bodyFactory));
        this.routeConvention = routeConvention ?? throw new ArgumentNullException(nameof(routeConvention));
        this.publicationMapper = publicationMapper ?? throw new ArgumentNullException(nameof(publicationMapper));
        this.layoutId = layoutId;
    }

    public async ValueTask<ContentLoadResult<TFrontMatter, TBody>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(collectionId);
        ArgumentNullException.ThrowIfNull(binder);
        ArgumentNullException.ThrowIfNull(bodyFactory);
        ArgumentNullException.ThrowIfNull(routeConvention);
        ArgumentNullException.ThrowIfNull(publicationMapper);

        var diagnostics = new List<SiteDiagnostic>();
        var entries = new List<ContentEntry<TFrontMatter, TBody>>();
        var (files, discoveryDiagnostics) = ContentPath.Discover(
            inputRoot,
            [".json"],
            cancellationToken);
        diagnostics.AddRange(discoveryDiagnostics);

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = file.RelativePath;
            var fullPath = file.FullPath;
            byte[] bytes;
            try
            {
                bytes = await ContentPath.ReadAllBytesAsync(
                    inputRoot,
                    fullPath,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    ContentPath.UnsafePathDiagnosticId,
                    exception.Message,
                    relativePath,
                    1,
                    1));
                continue;
            }
            catch (IOException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error("LSCJSON002", exception.Message, relativePath));
                continue;
            }
            catch (UnauthorizedAccessException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error("LSCJSON002", exception.Message, relativePath));
                continue;
            }

            var fingerprint = ContentPath.Hash(bytes);
            try
            {
                using var document = JsonDocument.Parse(bytes);
                var roots = document.RootElement.ValueKind == JsonValueKind.Array
                    ? document.RootElement.EnumerateArray().ToArray()
                    : [document.RootElement];
                for (var index = 0; index < roots.Length; index++)
                {
                    var root = roots[index];
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        diagnostics.Add(ContentDiagnostic.Error(
                            "LSCJSON003", "JSON エントリはオブジェクトである必要があります。",
                            relativePath, 1, 1));
                        continue;
                    }

                    Dictionary<string, object?> values;
                    try
                    {
                        values = ContentValues.FromJson(root);
                    }
                    catch (ArgumentException exception)
                    {
                        diagnostics.Add(ContentDiagnostic.Error(
                            "LSCJSON006", exception.Message, relativePath, 1, 1));
                        continue;
                    }
                    var location = ContentDiagnostic.Location(relativePath);
                    ContentParseResult<TFrontMatter> result;
                    try
                    {
                        result = binder.Bind(values, location);
                    }
                    catch (FormatException exception)
                    {
                        diagnostics.Add(ContentDiagnostic.Error("LSCJSON007", exception.Message, relativePath, 1, 1));
                        continue;
                    }
                    catch (InvalidCastException exception)
                    {
                        diagnostics.Add(ContentDiagnostic.Error("LSCJSON007", exception.Message, relativePath, 1, 1));
                        continue;
                    }
                    catch (OverflowException exception)
                    {
                        diagnostics.Add(ContentDiagnostic.Error("LSCJSON007", exception.Message, relativePath, 1, 1));
                        continue;
                    }
                    diagnostics.AddRange(result.Diagnostics);
                    if (!result.IsSuccess)
                    {
                        continue;
                    }

                    var id = ContentValues.EntryId(values, relativePath, index, roots.Length);
                    try
                    {
                        entries.Add(new ContentEntry<TFrontMatter, TBody>(
                            new ContentEntryId(id), relativePath, fingerprint,
                            result.Value!, bodyFactory(root.Clone()), location));
                    }
                    catch (ArgumentException exception)
                    {
                        diagnostics.Add(ContentDiagnostic.Error("LSCJSON004", exception.Message, relativePath));
                    }
                }
            }
            catch (JsonException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSCJSON005", exception.Message, relativePath,
                    exception.LineNumber is null ? null : (int)exception.LineNumber.Value + 1,
                    exception.BytePositionInLine is null ? null : (int)exception.BytePositionInLine.Value + 1));
            }
        }

        AddDuplicateIdDiagnostics(entries, diagnostics);
        if (diagnostics.Any(static diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error))
        {
            return ContentLoadResult<TFrontMatter, TBody>.Failure(diagnostics);
        }

        return ContentLoadResult<TFrontMatter, TBody>.Success(
            new ContentCollection<TFrontMatter, TBody>(
                collectionId, inputRoot, entries, routeConvention, publicationMapper, layoutId),
            diagnostics);
    }

    private static void AddDuplicateIdDiagnostics(
        IEnumerable<ContentEntry<TFrontMatter, TBody>> entries,
        ICollection<SiteDiagnostic> diagnostics)
    {
        foreach (var group in entries.GroupBy(static entry => entry.Id.Value, StringComparer.Ordinal)
            .Where(static group => group.Count() > 1))
        {
            foreach (var entry in group)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSC0006", $"コンテンツ ID '{group.Key}' が重複しています。",
                    entry.SourcePath, entry.SourceLocation?.Line, entry.SourceLocation?.Column));
            }
        }
    }
}
