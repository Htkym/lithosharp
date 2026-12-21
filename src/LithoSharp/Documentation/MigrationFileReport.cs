using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal sealed class MigrationIssueReport
{
    internal MigrationIssueReport(
        string id, SiteDiagnosticSeverity severity, string message,
        SiteSourceLocation location, string? replacement, string? manualStep)
    {
        Id = id;
        Severity = severity;
        Message = message;
        Location = location;
        Replacement = replacement;
        ManualStep = manualStep;
    }

    public string Id { get; }

    public SiteDiagnosticSeverity Severity { get; }

    public string Message { get; }

    public SiteSourceLocation Location { get; }

    public string? Replacement { get; }

    public string? ManualStep { get; }
}

internal sealed class MigrationSuggestedAction
{
    internal MigrationSuggestedAction(
        string sourcePath, MigrationActionKind kind, int startLine, int endLine,
        string replacementText, string sourceFingerprint, bool canApplyAutomatically, string applyCondition)
    {
        SourcePath = sourcePath;
        Kind = kind;
        StartLine = startLine;
        EndLine = endLine;
        ReplacementText = replacementText;
        SourceFingerprint = sourceFingerprint;
        CanApplyAutomatically = canApplyAutomatically;
        ApplyCondition = applyCondition;
    }

    public string SourcePath { get; }

    public MigrationActionKind Kind { get; }

    public int StartLine { get; }

    public int EndLine { get; }

    public string ReplacementText { get; }

    public string SourceFingerprint { get; }

    public bool CanApplyAutomatically { get; }

    public string ApplyCondition { get; }

    public bool MatchesSource(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(content)), SourceFingerprint, StringComparison.Ordinal);
    }

    public bool MatchesSourceText(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return MatchesSource(Encoding.UTF8.GetBytes(content));
    }
}

internal sealed class MigrationComponentChangeReport
{
    internal MigrationComponentChangeReport(
        string sourcePath,
        string component,
        MigrationComponentChangeKind kind,
        MigrationFunctionalEquivalence functionalEquivalence,
        string note)
    {
        SourcePath = sourcePath;
        Component = component;
        Kind = kind;
        FunctionalEquivalence = functionalEquivalence;
        Note = note;
    }

    public string SourcePath { get; }

    public string Component { get; }

    public MigrationComponentChangeKind Kind { get; }

    public MigrationFunctionalEquivalence FunctionalEquivalence { get; }

    public string Note { get; }

    public bool CanApplyAutomatically => false;
}

internal sealed class MigrationFileReport
{
    internal MigrationFileReport(
        string sourcePath, MigrationVerdict verdict, string? convertedPath,
        IReadOnlyList<MigrationIssueReport> issues, IReadOnlyList<MigrationSuggestedAction> suggestedActions,
        string sourceFingerprint, IReadOnlyList<MigrationComponentChangeReport> componentChanges)
    {
        SourcePath = sourcePath;
        Verdict = verdict;
        ConvertedPath = convertedPath;
        Issues = issues;
        SuggestedActions = suggestedActions;
        SourceFingerprint = sourceFingerprint;
        ComponentChanges = componentChanges;
    }

    public string SourcePath { get; }

    public MigrationVerdict Verdict { get; }

    public string? ConvertedPath { get; }

    public IReadOnlyList<MigrationIssueReport> Issues { get; }

    public IReadOnlyList<MigrationSuggestedAction> SuggestedActions { get; }

    public string SourceFingerprint { get; }

    public IReadOnlyList<MigrationComponentChangeReport> ComponentChanges { get; }
}

internal sealed class MigrationVariantReport
{
    internal MigrationVariantReport(string version, string locale, string inputDirectory, string suggestedRoutePrefix)
    {
        Version = version;
        Locale = locale;
        InputDirectory = inputDirectory;
        SuggestedRoutePrefix = suggestedRoutePrefix;
    }

    public string Version { get; }

    public string Locale { get; }

    public string InputDirectory { get; }

    public string SuggestedRoutePrefix { get; }
}

internal sealed class MigrationAuthorReport
{
    internal MigrationAuthorReport(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }

    public string Name { get; }
}

internal sealed class MigrationManifestReport
{
    internal MigrationManifestReport(
        IReadOnlyList<MigrationVariantReport> variants,
        IReadOnlyDictionary<string, string> versionedSidebars,
        IReadOnlyList<MigrationAuthorReport> blogAuthors,
        IReadOnlyList<string> manualSteps,
        IReadOnlyList<string> unsupportedNotes)
    {
        Variants = variants;
        VersionedSidebars = versionedSidebars;
        BlogAuthors = blogAuthors;
        ManualSteps = manualSteps;
        UnsupportedNotes = unsupportedNotes;
    }

    public IReadOnlyList<MigrationVariantReport> Variants { get; }

    public IReadOnlyDictionary<string, string> VersionedSidebars { get; }

    public IReadOnlyList<MigrationAuthorReport> BlogAuthors { get; }

    public IReadOnlyList<string> ManualSteps { get; }

    public IReadOnlyList<string> UnsupportedNotes { get; }
}

internal sealed class MigrationRouteReport
{
    internal MigrationRouteReport(string route, string sourceFile, string kind)
    {
        Route = route;
        SourceFile = sourceFile;
        Kind = kind;
    }

    public string Route { get; }

    public string SourceFile { get; }

    public string Kind { get; }
}
