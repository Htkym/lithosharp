using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.OpenKnowledge;

namespace LithoSharp.Inspection;

internal sealed partial class ProjectInspectionSnapshot
{
    private readonly Dictionary<string, ProjectInputMetadata?> inputsByPath;
    private readonly ILookup<string, ProjectRouteCandidate> routesBySource;

    internal ProjectInspectionSnapshot(
        string projectId,
        long projectGeneration,
        string coreVersion,
        string collection,
        string language,
        string schemaName,
        string version,
        string locale,
        IReadOnlyList<ProjectRouteCandidate> routes,
        DateTimeOffset acquiredAt,
        string? projectHash = null,
        IReadOnlyList<FrontMatterSchemaSnapshot>? schemas = null,
        string markdownProfileId = MarkdownOptions.DocumentationProfile,
        IReadOnlyList<MarkdownComponentSchema>? markdownComponents = null,
        DocumentSemanticSnapshot? semantics = null,
        IReadOnlyDictionary<string, DocumentSemanticRuleSet>? semanticRules = null,
        IReadOnlyList<ProjectInputMetadata>? inputMetadata = null)
    {
        ProjectId = projectId;
        ProjectGeneration = projectGeneration;
        CoreVersion = coreVersion;
        Collection = collection;
        Language = language;
        SchemaName = schemaName;
        Version = version;
        Locale = locale;
        var routeSnapshot = routes.ToArray();
        if (routeSnapshot.Any(route => !string.Equals(route.ProjectId, projectId, StringComparison.Ordinal)))
            throw new ArgumentException("Every route candidate must belong to the snapshot project.", nameof(routes));
        Routes = Array.AsReadOnly(routeSnapshot);
        var classifications = inputMetadata?.ToArray() ?? routeSnapshot.Select(route => new ProjectInputMetadata(
            route.SourcePath, route.InputProfile, route.InputKind, route.InputRoot, route.InputPath)).ToArray();
        if (classifications.Any(static input => input is null))
            throw new ArgumentException("Input metadata must not contain null.", nameof(inputMetadata));
        var identities = classifications.Select(input =>
            (input.SourcePath, input.InputProfile, input.InputKind, input.InputRoot, input.InputPath)).ToHashSet();
        foreach (var route in routeSnapshot)
            if (!identities.Contains((route.SourcePath, route.InputProfile, route.InputKind, route.InputRoot, route.InputPath)))
                throw new ArgumentException("Route and static input metadata must come from the same acquired classification.", nameof(inputMetadata));
        inputsByPath = classifications.GroupBy(input => input.SourcePath.Replace('\\', '/').Normalize(),
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                var matches = group.DistinctBy(input => (input.InputProfile, input.InputKind, input.InputRoot, input.InputPath)).Take(2).ToArray();
                return matches.Length == 1 ? matches[0] : null;
            }, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        routesBySource = routeSnapshot.ToLookup(route => route.SourcePath, StringComparer.Ordinal);
        InputMetadata = Array.AsReadOnly(classifications);
        AcquiredAt = acquiredAt;
        ProjectHash = projectHash;
        if (projectHash is not null && !FrontMatterSchemaSnapshot.IsHash(projectHash))
            throw new ArgumentException("Invalid project acquisition hash.", nameof(projectHash));
        new MarkdownOptions { ProfileId = markdownProfileId }.Validate();
        MarkdownProfileId = markdownProfileId;
        var schemaSnapshot = schemas?.ToArray() ?? [];
        if (schemaSnapshot.Any(schema => schema is null || schema.ProjectId != projectId
            || schema.ProjectGeneration != projectGeneration || schema.ProjectHash != projectHash))
            throw new ArgumentException("Every schema must match the acquired project identity, generation and hash.", nameof(schemas));
        Schemas = Array.AsReadOnly(schemaSnapshot);
        var componentSnapshot = markdownComponents?.ToArray() ?? [];
        if (componentSnapshot.Any(component => component is null)
            || componentSnapshot.Select(component => component.Name).Distinct(StringComparer.Ordinal).Count() != componentSnapshot.Length
            || componentSnapshot.Length != 0 && (markdownProfileId != MarkdownOptions.DocumentationProfile || projectHash is null))
            throw new ArgumentException("Component schemas require a unique, acquired documentation-profile registration set.", nameof(markdownComponents));
        MarkdownComponents = Array.AsReadOnly(componentSnapshot);
        Semantics = semantics;
        SemanticRules = new System.Collections.ObjectModel.ReadOnlyDictionary<string, DocumentSemanticRuleSet>(
            (semanticRules ?? new Dictionary<string, DocumentSemanticRuleSet>()).ToDictionary(pair =>
                string.IsNullOrWhiteSpace(pair.Key) ? throw new ArgumentException("Semantic rule collections must be named.", nameof(semanticRules)) : pair.Key.Normalize(),
                pair => pair.Value ?? throw new ArgumentException("Semantic rule sets must not be null.", nameof(semanticRules)), StringComparer.Ordinal));
        if ((Semantics is not null || SemanticRules.Count != 0) && projectHash is null)
            throw new ArgumentException("Semantic context requires the project acquisition hash.", nameof(projectHash));
    }

    public string ProjectId { get; }

    public long ProjectGeneration { get; }

    public string CoreVersion { get; }

    public string Collection { get; }

    public string Language { get; }

    public string SchemaName { get; }

    public string Version { get; }

    public string Locale { get; }

    public IReadOnlyList<ProjectRouteCandidate> Routes { get; }

    public IReadOnlyList<ProjectInputMetadata> InputMetadata { get; }

    public DateTimeOffset AcquiredAt { get; }

    public string? ProjectHash { get; }

    public IReadOnlyList<FrontMatterSchemaSnapshot> Schemas { get; }

    public string MarkdownProfileId { get; }

    public IReadOnlyList<MarkdownComponentSchema> MarkdownComponents { get; }

    public DocumentSemanticSnapshot? Semantics { get; }

    public IReadOnlyDictionary<string, DocumentSemanticRuleSet> SemanticRules { get; }

    public ProjectInspectionSnapshot WithMarkdownProfile(string profileId) =>
        new(ProjectId, ProjectGeneration, CoreVersion, Collection, Language, SchemaName, Version, Locale,
            Routes, AcquiredAt, ProjectHash, Schemas, profileId, MarkdownComponents, Semantics, SemanticRules, InputMetadata);

    public ProjectInspectionSnapshot WithMarkdownComponents(string projectHash, IEnumerable<MarkdownComponentSchema> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return new ProjectInspectionSnapshot(ProjectId, ProjectGeneration, CoreVersion, Collection, Language, SchemaName,
            Version, Locale, Routes, AcquiredAt, projectHash, Schemas, MarkdownProfileId, components.ToArray(), Semantics, SemanticRules, InputMetadata);
    }

    public ProjectInspectionSnapshot WithSemantics(string projectHash, DocumentSemanticSnapshot? semantics,
        IReadOnlyDictionary<string, DocumentSemanticRuleSet> rules) =>
        new(ProjectId, ProjectGeneration, CoreVersion, Collection, Language, SchemaName, Version, Locale,
            Routes, AcquiredAt, projectHash, Schemas, MarkdownProfileId, MarkdownComponents, semantics, rules, InputMetadata);

    public ProjectInspectionSnapshot WithSchemas(string projectHash, IEnumerable<FrontMatterSchemaSnapshot> schemas)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        if (!FrontMatterSchemaSnapshot.IsHash(projectHash))
            throw new ArgumentException("A sha256 project acquisition hash is required.", nameof(projectHash));
        return new ProjectInspectionSnapshot(ProjectId, ProjectGeneration, CoreVersion, Collection, Language,
            SchemaName, Version, Locale, Routes, AcquiredAt, projectHash, schemas.ToArray(), MarkdownProfileId,
            MarkdownComponents, Semantics, SemanticRules, InputMetadata);
    }

    internal FrontMatterSchemaSnapshot? SchemaFor(string sourcePath)
    {
        if (!Path.IsPathRooted(sourcePath))
            return null;
        var matches = Schemas.Where(schema => schema.Contains(sourcePath)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal ProjectInputMetadata? InputFor(string sourcePath) =>
        inputsByPath.GetValueOrDefault(sourcePath.Replace('\\', '/').Normalize());

    internal IEnumerable<ProjectRouteCandidate> RoutesForSource(string sourcePath)
    {
        var normalized = sourcePath.Replace('\\', '/');
        for (var start = 0; ;)
        {
            foreach (var candidate in routesBySource[normalized[start..]])
                yield return candidate;
            var slash = normalized.IndexOf('/', start);
            if (slash < 0)
                break;
            start = slash + 1;
        }
    }

    internal ProjectInspectionSnapshot ForScope(string collection, string version, string locale) =>
        new(ProjectId, ProjectGeneration, CoreVersion, collection, Language, SchemaName, version, locale,
            Routes, AcquiredAt, ProjectHash, Schemas, MarkdownProfileId, MarkdownComponents, Semantics, SemanticRules, InputMetadata);

    internal ProjectInspectionSnapshot WithoutStaticMetadata() =>
        new(ProjectId, ProjectGeneration, CoreVersion, Collection, Language, SchemaName, Version, Locale,
            Routes, AcquiredAt, markdownProfileId: MarkdownProfileId, inputMetadata: InputMetadata);

    public static ProjectInspectionSnapshot Create(
        string projectId,
        long projectGeneration,
        string collection,
        string language,
        string schemaName,
        string version,
        string locale,
        IEnumerable<ProjectRouteCandidate>? routes = null,
        DateTimeOffset? acquiredAt = null,
        string? coreVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(collection);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        var routeSnapshot = routes?.ToArray() ?? [];
        if (routeSnapshot.Any(static route => route is null))
            throw new ArgumentException("Project route candidates must not contain null.", nameof(routes));
        return new ProjectInspectionSnapshot(
            projectId,
            projectGeneration,
            coreVersion ?? typeof(ProjectInspectionSnapshot).Assembly.GetName().Version?.ToString(3) ?? "unknown",
            collection,
            language,
            schemaName,
            version,
            locale,
            routeSnapshot,
            acquiredAt ?? DateTimeOffset.UtcNow);
    }
}
