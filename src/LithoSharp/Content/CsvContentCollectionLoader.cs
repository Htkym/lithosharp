using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal sealed class CsvContentCollectionLoader<TFrontMatter, TBody>
    : IContentCollectionLoader<TFrontMatter, TBody>
    where TFrontMatter : notnull
    where TBody : notnull
{
    private readonly string inputRoot;
    private readonly ContentCollectionId collectionId;
    private readonly IContentFrontMatterBinder<TFrontMatter> binder;
    private readonly Func<IReadOnlyDictionary<string, object?>, TBody> bodyFactory;
    private readonly ContentRouteConvention<TFrontMatter, TBody> routeConvention;
    private readonly ContentPublicationMapper<TFrontMatter, TBody> publicationMapper;
    private readonly ContentLayoutId? layoutId;

    public CsvContentCollectionLoader(
        string inputRoot,
        ContentCollectionId collectionId,
        IContentFrontMatterBinder<TFrontMatter> binder,
        Func<IReadOnlyDictionary<string, object?>, TBody> bodyFactory,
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
        var diagnostics = new List<SiteDiagnostic>();
        var entries = new List<ContentEntry<TFrontMatter, TBody>>();
        var (files, discoveryDiagnostics) = ContentPath.Discover(
            inputRoot,
            [".csv"],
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
                diagnostics.Add(ContentDiagnostic.Error("LSCCSV002", exception.Message, relativePath));
                continue;
            }
            catch (UnauthorizedAccessException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error("LSCCSV002", exception.Message, relativePath));
                continue;
            }

            var fingerprint = ContentPath.Hash(bytes);
            string text;
            try
            {
                text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetString(bytes);
            }
            catch (DecoderFallbackException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSCCSV007", exception.Message, relativePath, 1, exception.Index + 1));
                continue;
            }

            var parsed = CsvParser.Parse(text, relativePath);
            diagnostics.AddRange(parsed.Diagnostics);
            if (parsed.Rows.Count == 0)
            {
                continue;
            }

            var headers = parsed.Rows[0].Fields;
            var duplicates = headers.GroupBy(static h => h, StringComparer.Ordinal)
                .Where(static group => group.Count() > 1).Select(static group => group.Key);
            foreach (var duplicate in duplicates)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSCCSV003", $"CSV ヘッダー '{duplicate}' が重複しています。", relativePath,
                    parsed.Rows[0].Line, parsed.Rows[0].Column));
            }
            if (parsed.Diagnostics.Any(static d => d.Id == "LSCCSV003" && d.Severity == SiteDiagnosticSeverity.Error)
                || duplicates.Any())
            {
                continue;
            }

            for (var rowIndex = 1; rowIndex < parsed.Rows.Count; rowIndex++)
            {
                var row = parsed.Rows[rowIndex];
                if (row.Fields.Count != headers.Count)
                {
                    diagnostics.Add(ContentDiagnostic.Error(
                        "LSCCSV004", "CSV の列数がヘッダーと一致しません。", relativePath, row.Line, row.Column));
                    continue;
                }

                var values = headers
                    .Select((header, index) => (header, value: (object?)row.Fields[index]))
                    .ToDictionary(static pair => pair.header, static pair => pair.value, StringComparer.Ordinal);
                var location = new SiteSourceLocation(relativePath, row.Line, row.Column);
                ContentParseResult<TFrontMatter> result;
                try
                {
                    result = binder.Bind(values, location);
                }
                catch (FormatException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error("LSCCSV006", exception.Message, relativePath, row.Line, row.Column));
                    continue;
                }
                catch (InvalidCastException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error("LSCCSV006", exception.Message, relativePath, row.Line, row.Column));
                    continue;
                }
                catch (OverflowException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error("LSCCSV006", exception.Message, relativePath, row.Line, row.Column));
                    continue;
                }
                diagnostics.AddRange(result.Diagnostics);
                if (!result.IsSuccess)
                {
                    continue;
                }

                var id = ContentValues.EntryId(values, relativePath, rowIndex - 1, parsed.Rows.Count - 1);
                try
                {
                    entries.Add(new ContentEntry<TFrontMatter, TBody>(
                        new ContentEntryId(id), relativePath, fingerprint,
                        result.Value!, bodyFactory(values), location));
                }
                catch (ArgumentException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error("LSCCSV005", exception.Message, relativePath, row.Line, row.Column));
                }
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
