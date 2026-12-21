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

internal enum DocusaurusMigrationVerdict
{
    Automatic,
    Convertible,
    ManualActionRequired,
    Unsupported,
}

internal sealed record DocusaurusMigrationIssue(string Id, SiteDiagnosticSeverity Severity, string Message, int? Line, string? Replacement, string? ManualStep);

internal sealed record DocusaurusMigrationFile(
    string SourcePath,
    DocusaurusMigrationVerdict Verdict,
    string? ConvertedPath,
    IReadOnlyList<DocusaurusMigrationIssue> Issues,
    string SourceFingerprint,
    IReadOnlyList<DocusaurusMigrationEdit> Edits,
    IReadOnlyList<DocusaurusMigrationComponentChange>? ComponentChanges = null);

internal sealed record DocusaurusMigrationComponentChange(
    string Component,
    MigrationComponentChangeKind Kind,
    MigrationFunctionalEquivalence FunctionalEquivalence,
    string Note);

internal sealed record DocusaurusMigrationEdit(MigrationActionKind Kind, int StartLine, int EndLine, string Text);

internal sealed record DocusaurusMigrationVariant(string Version, string Locale, string InputDirectory, string SuggestedRoutePrefix);

internal sealed record DocusaurusMigrationAuthor(string Id, string Name);

internal sealed record DocusaurusMigrationManifest(
    IReadOnlyList<DocusaurusMigrationVariant> Variants,
    IReadOnlyDictionary<string, string> VersionedSidebars,
    IReadOnlyList<DocusaurusMigrationAuthor> BlogAuthors,
    IReadOnlyList<string> ManualSteps,
    IReadOnlyList<string> UnsupportedNotes);

internal sealed record DocusaurusMigrationRoute(string Route, string SourceFile, string Kind);

internal sealed record DocusaurusMigrationOptions(
    string BaseUrl = "https://example.test/",
    string DefaultLocale = "en",
    string DocsRoutePrefix = "docs",
    string BlogRoutePrefix = "blog")
{
    public bool CompareNormalizedPageSet { get; init; }
}

internal sealed record DocusaurusMigrationResult(
    IReadOnlyList<DocusaurusMigrationFile> Files,
    DocusaurusMigrationManifest Manifest,
    IReadOnlyList<DocusaurusMigrationRoute> ConvertedRoutes,
    IReadOnlyList<string> MissingRoutes,
    IReadOnlyList<string> ExtraRoutes,
    int ExitCode,
    bool WroteOutput,
    string? SourceVersion,
    string SourceHash);
