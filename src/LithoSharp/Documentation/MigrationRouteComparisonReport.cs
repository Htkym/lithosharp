using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal enum MigrationRouteComparisonStatus
{
    NotCompared,
    Match,
    Differences,
}

internal enum MigrationPageSetComparisonStatus
{
    NotRequested,
    NotCompared,
    Match,
    Differences,
}

internal sealed class MigrationRouteExclusionReport
{
    internal MigrationRouteExclusionReport(MigrationRouteCategory category, int count, string reason)
    {
        Category = category;
        Count = count;
        Reason = reason;
    }

    public MigrationRouteCategory Category { get; }

    public int Count { get; }

    public string Reason { get; }
}

internal sealed class MigrationLocaleCountReport
{
    internal MigrationLocaleCountReport(string locale, int routeCount)
    {
        Locale = locale;
        RouteCount = routeCount;
    }

    public string Locale { get; }

    public int RouteCount { get; }
}

internal sealed class MigrationPageSetComparisonReport
{
    internal MigrationPageSetComparisonReport(
        MigrationPageSetComparisonStatus status,
        int? sourcePageCount,
        int? normalizedSourcePageCount,
        int? targetPageCount,
        int? normalizedTargetPageCount,
        IReadOnlyList<string> missingRoutes,
        IReadOnlyList<string> extraRoutes,
        IReadOnlyList<string> rules,
        string? reason)
    {
        Status = status;
        SourcePageCount = sourcePageCount;
        NormalizedSourcePageCount = normalizedSourcePageCount;
        TargetPageCount = targetPageCount;
        NormalizedTargetPageCount = normalizedTargetPageCount;
        MissingRoutes = missingRoutes;
        ExtraRoutes = extraRoutes;
        Rules = rules;
        Reason = reason;
    }

    public MigrationPageSetComparisonStatus Status { get; }

    public int? SourcePageCount { get; }

    public int? NormalizedSourcePageCount { get; }

    public int? TargetPageCount { get; }

    public int? NormalizedTargetPageCount { get; }

    public IReadOnlyList<string> MissingRoutes { get; }

    public IReadOnlyList<string> ExtraRoutes { get; }

    public IReadOnlyList<string> Rules { get; }

    public string? Reason { get; }
}

internal sealed class MigrationRouteComparisonReport
{
    internal MigrationRouteComparisonReport(
        MigrationRouteComparisonStatus rawStatus,
        int? sourceRouteCount,
        int targetRouteCount,
        int? excludedRouteCount,
        int? duplicateSourceRouteCount,
        string? sourceVersion,
        string sourceHash,
        string? routeOracleHash,
        IReadOnlyList<MigrationRouteExclusionReport> exclusionRules,
        IReadOnlyList<MigrationLocaleCountReport> locales,
        MigrationPageSetComparisonReport normalizedPageSet)
    {
        RawStatus = rawStatus;
        SourceRouteCount = sourceRouteCount;
        TargetRouteCount = targetRouteCount;
        ExcludedRouteCount = excludedRouteCount;
        DuplicateSourceRouteCount = duplicateSourceRouteCount;
        SourceVersion = sourceVersion;
        SourceHash = sourceHash;
        RouteOracleHash = routeOracleHash;
        ExclusionRules = exclusionRules;
        Locales = locales;
        NormalizedPageSet = normalizedPageSet;
    }

    public MigrationRouteComparisonStatus RawStatus { get; }

    public int? SourceRouteCount { get; }

    public int TargetRouteCount { get; }

    public int? ExcludedRouteCount { get; }

    public int? DuplicateSourceRouteCount { get; }

    public string? SourceVersion { get; }

    public string SourceHash { get; }

    public string? RouteOracleHash { get; }

    public IReadOnlyList<MigrationRouteExclusionReport> ExclusionRules { get; }

    public IReadOnlyList<MigrationLocaleCountReport> Locales { get; }

    public MigrationPageSetComparisonReport NormalizedPageSet { get; }
}

internal sealed class MigrationSummary
{
    internal MigrationSummary(int totalFiles, int automatic, int convertible, int manualActionRequired, int unsupported)
    {
        TotalFiles = totalFiles;
        Automatic = automatic;
        Convertible = convertible;
        ManualActionRequired = manualActionRequired;
        Unsupported = unsupported;
    }

    public int TotalFiles { get; }

    public int Automatic { get; }

    public int Convertible { get; }

    public int ManualActionRequired { get; }

    public int Unsupported { get; }
}
