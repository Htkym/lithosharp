using Syntamark.Compilation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal static partial class DocusaurusMigration
{
    public const int ExitClean = 0;
    public const int ExitFailure = 1;
    public const int ExitUnconvertible = 3;

    internal const string ConfigNotExecuted = "LSMIG001";
    internal const string UnsupportedImport = "LSMIG002";
    internal const string UnsupportedPlugin = "LSMIG003";
    internal const string NeedsManualAction = "LSMIG004";
    internal const string Unconvertible = "LSMIG005";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex("(?:from\\s*|import\\s*)[\"'](?<name>@(?:docusaurus|theme)/[^\"']+)[\"']", RegexOptions.Compiled)]
    private static partial Regex ImportRegex();

    [GeneratedRegex("^ {0,3}import\\s[^;\\n]*?\\bfrom\\s*[\"'](?<name>[^\"']+)[\"']|^ {0,3}import\\s*[\"'](?<name>[^\"']+)[\"']", RegexOptions.Compiled | RegexOptions.Multiline)]
    private static partial Regex BareImportRegex();

    [GeneratedRegex("import\\s+(?<spec>[^;]+?)\\s+from\\s*[\"'](?<module>@(?:docusaurus|theme)/[^\"']+)[\"']", RegexOptions.Compiled)]
    private static partial Regex ImportStatementRegex();

    [GeneratedRegex("\\b(useBaseUrl|useDocusaurusContext)\\b", RegexOptions.Compiled)]
    private static partial Regex HookUseRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\((?<url>[^)\s]+)", RegexOptions.Compiled)]
    private static partial Regex InlineImageRegex();

    [GeneratedRegex(@"^\s{0,3}\[[^\]]+\]:\s*(?<url>\S+)", RegexOptions.Compiled | RegexOptions.Multiline)]
    private static partial Regex ReferenceImageRegex();

    [GeneratedRegex("^(?<year>\\d{4})-(?<month>\\d{2})-(?<day>\\d{2})-(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex BlogDateRegex();

    [GeneratedRegex("^(?<month>\\d{2})-(?<day>\\d{2})-(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex NestedBlogDateRegex();

    [GeneratedRegex(@"^(\s*)-\s*key:\s*(\S.*)$")]
    private static partial Regex AuthorKeyRegex();

    [GeneratedRegex(@"^-\s")]
    private static partial Regex AuthorListItemRegex();

    internal static readonly IReadOnlySet<string> BlogFrontMatterKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "title", "slug", "date", "summary", "authors", "tags", "draft", "unlisted", "publish_until", "feed_text", "image", "description",
    };

    public static DocusaurusMigrationResult Analyze(
        string sourceDirectory,
        IReadOnlyList<string>? expectedRoutes = null,
        DocusaurusMigrationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        AnalyzeWithOracle(sourceDirectory,
            expectedRoutes is null ? null : MigrationRouteOracle.FromPaths(expectedRoutes),
            options, cancellationToken);

    internal static DocusaurusMigrationResult AnalyzeWithOracle(
        string sourceDirectory,
        MigrationRouteOracle? routeOracle,
        DocusaurusMigrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Migration source not found: {sourceDirectory}.");
        var effectiveOptions = options ?? new();
        return Finish(AnalyzeFiles(source, effectiveOptions, cancellationToken), routeOracle, wroteOutput: false);
    }

    public static async Task<DocusaurusMigrationResult> ConvertAsync(
        string sourceDirectory,
        string destinationDirectory,
        IReadOnlyList<string>? expectedRoutes = null,
        DocusaurusMigrationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        await ConvertWithOracleAsync(sourceDirectory, destinationDirectory,
            expectedRoutes is null ? null : MigrationRouteOracle.FromPaths(expectedRoutes),
            options, cancellationToken).ConfigureAwait(false);

    internal static async Task<DocusaurusMigrationResult> ConvertWithOracleAsync(
        string sourceDirectory,
        string destinationDirectory,
        MigrationRouteOracle? routeOracle,
        DocusaurusMigrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(sourceDirectory);
        var destination = Path.GetFullPath(destinationDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Migration source not found: {sourceDirectory}.");
        if (Within(source, destination) || Within(destination, source))
            throw new ArgumentException("Migration source and destination must not overlap.");
        if (Path.Exists(destination))
            throw new IOException("The migration destination already exists; conversion never overwrites it.");
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(source)!, source);
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(destination)!, destination);
        var effectiveOptions = options ?? new();
        var plan = AnalyzeFiles(source, effectiveOptions, cancellationToken);
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var (relative, bytes) in plan.Outputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.Combine(staging, relative);
                SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(staging)!, path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
            }

            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
            await File.WriteAllBytesAsync(Path.Combine(staging, "migration-manifest.json"),
                JsonSerializer.SerializeToUtf8Bytes(plan.Manifest, json), cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(staging, "migration-routes.json"),
                JsonSerializer.SerializeToUtf8Bytes(plan.Routes.Select(route => route.Route).ToArray(), json), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.Exists(destination))
                throw new IOException("The migration destination already exists; conversion never overwrites it.");
            SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(destination)!, destination);
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(staging)!, staging);
                if (Directory.EnumerateFileSystemEntries(staging, "*", SearchOption.AllDirectories)
                    .Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                    throw new IOException("Migration staging contains a symbolic path and was preserved.");
                Directory.Delete(staging, recursive: true);
            }
        }

        return Finish(plan, routeOracle, wroteOutput: true);
    }

    private sealed record MigrationPlan(
        IReadOnlyList<DocusaurusMigrationFile> Files,
        DocusaurusMigrationManifest Manifest,
        IReadOnlyList<DocusaurusMigrationRoute> Routes,
        IReadOnlyList<KeyValuePair<string, byte[]>> Outputs,
        string? SourceVersion,
        string SourceHash);

    private static DocusaurusMigrationResult Finish(MigrationPlan plan, MigrationRouteOracle? routeOracle, bool wroteOutput)
    {
        var actual = plan.Routes.Select(route => route.Route).ToArray();
        var expectedRoutes = routeOracle?.Routes.Select(route => route.Path).ToArray();
        IReadOnlyList<string> missing = expectedRoutes is null
            ? []
            : expectedRoutes.Except(actual, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        IReadOnlyList<string> extra = expectedRoutes is null
            ? []
            : actual.Except(expectedRoutes, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var exit = plan.Files.Any(file => file.Verdict == DocusaurusMigrationVerdict.Unsupported) ? ExitUnconvertible : ExitClean;
        return new(plan.Files, plan.Manifest, plan.Routes, missing, extra, exit, wroteOutput,
            plan.SourceVersion, plan.SourceHash);
    }
}
