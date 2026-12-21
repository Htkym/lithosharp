using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal enum MigrationVerdict
{
    Automatic = 0,
    Convertible = 1,
    ManualActionRequired = 2,
    Unsupported = 3,
}

internal enum MigrationActionKind
{
    ReplaceLines = 0,
    InsertAfter = 1,
}

internal enum MigrationComponentChangeKind
{
    AppearanceChanged,
    InteractionChanged,
    Staticized,
    Deleted,
    Unverified,
}

internal enum MigrationFunctionalEquivalence
{
    Equivalent,
    NotEquivalent,
    Unverified,
}

internal enum MigrationRouteCategory
{
    Unclassified,
    Document,
    CategoryIndex,
    BlogIndex,
    BlogAuthor,
    BlogTag,
    BlogArchive,
    BlogPagination,
    Other,
}

internal sealed class MigrationRouteOracleEntry
{
    public MigrationRouteOracleEntry(
        string path,
        MigrationRouteCategory category,
        string? locale = null,
        string? exclusionReason = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Enum.IsDefined(category))
            throw new ArgumentOutOfRangeException(nameof(category));
        if (exclusionReason is not null && string.IsNullOrWhiteSpace(exclusionReason))
            throw new ArgumentException("An explicit exclusion reason cannot be empty.", nameof(exclusionReason));
        Path = path;
        Category = category;
        Locale = locale;
        ExclusionReason = exclusionReason;
    }

    public string Path { get; }

    public MigrationRouteCategory Category { get; }

    public string? Locale { get; }

    public string? ExclusionReason { get; }
}

internal sealed class MigrationRouteOracle
{
    public MigrationRouteOracle(
        IReadOnlyList<MigrationRouteOracleEntry> routes,
        string? sourceVersion = null,
        string? basePath = null)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var snapshot = routes.ToArray();
        if (snapshot.Any(route => route is null))
            throw new ArgumentException("A route oracle cannot contain null entries.", nameof(routes));
        foreach (var group in snapshot.GroupBy(route => route.Path, StringComparer.Ordinal))
        {
            var classifications = group.Select(route => (route.Category, route.Locale, route.ExclusionReason)).Distinct().Take(2).Count();
            if (classifications > 1)
                throw new ArgumentException($"Route '{group.Key}' has conflicting oracle classifications.", nameof(routes));
        }

        Routes = Array.AsReadOnly(snapshot);
        SourceVersion = sourceVersion;
        BasePath = basePath;
    }

    public IReadOnlyList<MigrationRouteOracleEntry> Routes { get; }

    public string? SourceVersion { get; }

    public string? BasePath { get; }

    public static MigrationRouteOracle FromPaths(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new(paths.Select(path => new MigrationRouteOracleEntry(path, MigrationRouteCategory.Unclassified)).ToArray());
    }
}
