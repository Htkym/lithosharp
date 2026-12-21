using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.OpenKnowledge;

namespace LithoSharp.Inspection;

internal sealed partial class ProjectInspectionSnapshot
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public string ToJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = ToolingContracts.CurrentSchemaVersion,
        projectId = ProjectId,
        projectGeneration = ProjectGeneration,
        coreVersion = CoreVersion,
        collection = Collection,
        language = Language,
        schema = SchemaName,
        version = Version,
        locale = Locale,
        acquiredAt = AcquiredAt,
        projectHash = ProjectHash,
        schemas = Schemas.Select(schema => schema.JsonValue()).ToArray(),
        markdownProfileId = MarkdownProfileId,
        markdownComponents = MarkdownComponents.Select(component => new
        {
            name = component.Name,
            propsTypeName = component.PropsTypeName,
            schemaJson = component.SchemaJson,
            fingerprint = component.Fingerprint,
            semanticRulesJson = component.SemanticRulesJson,
        }).ToArray(),
        semanticSnapshot = Semantics is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(Semantics.ToJson()),
        semanticRules = SemanticRules.ToDictionary(pair => pair.Key, pair => JsonSerializer.Deserialize<JsonElement>(pair.Value.ToJson()), StringComparer.Ordinal),
        inputMetadata = InputMetadata.Select(input => new
        {
            sourcePath = input.SourcePath,
            inputProfile = input.InputProfile.ToString(),
            inputKind = input.InputKind.ToString(),
            inputRoot = input.InputRoot,
            inputPath = input.InputPath,
        }).ToArray(),
        routes = Routes.Select(route => new
        {
            sourcePath = route.SourcePath,
            publicPath = route.PublicPath,
            projectId = route.ProjectId,
            collection = route.Collection,
            version = route.Version,
            locale = route.Locale,
            publication = route.Publication.ToString(),
            inputProfile = route.InputProfile.ToString(),
            inputKind = route.InputKind.ToString(),
            inputRoot = route.InputRoot,
            inputPath = route.InputPath,
            relations = route.Relations.Select(relation => new
            {
                target = relation.Target,
                targetSourcePath = relation.TargetSourcePath,
                kind = relation.Kind.ToString(),
                isImage = relation.IsImage,
            }).ToArray(),
        }).ToArray(),
    }, JsonOptions);

    public static ProjectInspectionSnapshot ParseJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The project snapshot is not valid JSON: " + exception.Message, nameof(json));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("The project snapshot must be an object.", nameof(json));
            string Required(string name)
            {
                if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(value.GetString()))
                {
                    throw new ArgumentException($"The project snapshot omits '{name}'.", nameof(json));
                }

                return value.GetString()!;
            }

            string schemaVersion =
                root.TryGetProperty("schemaVersion", out var schema) && schema.ValueKind == JsonValueKind.String
                    ? schema.GetString() ?? ""
                    : throw new ArgumentException("The project snapshot omits 'schemaVersion'.", nameof(json));
            if (!ToolingCompatibility.IsCompatible(schemaVersion))
            {
                throw new ArgumentException(
                    $"Unsupported project snapshot schema version '{schemaVersion}'; this client supports schema version '{ToolingContracts.CurrentSchemaVersion}'.",
                    nameof(json));
            }

            var routes = new List<ProjectRouteCandidate>();
            if (!root.TryGetProperty("routes", out var routesValue) || routesValue.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("The project snapshot omits the 'routes' array.", nameof(json));
            }

            foreach (var item in routesValue.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("Each project snapshot route must be an object.", nameof(json));

                string Field(string name) =>
                    item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString() ?? ""
                        : throw new ArgumentException($"The project snapshot route omits '{name}'.", nameof(json));
                var publication = DocumentPublicationState.Published;
                if (item.TryGetProperty("publication", out var publicationValue)
                    && (publicationValue.ValueKind != JsonValueKind.String
                        || !Enum.TryParse(publicationValue.GetString(), ignoreCase: false, out publication)
                        || !Enum.IsDefined(publication)))
                {
                    throw new ArgumentException("The project snapshot route has an unknown 'publication'.", nameof(json));
                }

                var inputProfile = ContentInputProfile.Markdown;
                if (item.TryGetProperty("inputProfile", out var inputProfileValue)
                    && (inputProfileValue.ValueKind != JsonValueKind.String
                        || !Enum.TryParse(inputProfileValue.GetString(), false, out inputProfile) || !Enum.IsDefined(inputProfile)))
                    throw new ArgumentException("The project snapshot route has an unknown input profile.", nameof(json));
                var inputKind = ContentInputKind.Markdown;
                if (item.TryGetProperty("inputKind", out var inputKindValue)
                    && (inputKindValue.ValueKind != JsonValueKind.String
                        || !Enum.TryParse(inputKindValue.GetString(), false, out inputKind) || !Enum.IsDefined(inputKind)))
                    throw new ArgumentException("The project snapshot route has an unknown input kind.", nameof(json));
                var relations = new List<ProjectReferenceRelation>();
                if (item.TryGetProperty("relations", out var relationValues))
                {
                    if (relationValues.ValueKind != JsonValueKind.Array)
                        throw new ArgumentException("Captured route relations must be an array.", nameof(json));
                    foreach (var relation in relationValues.EnumerateArray())
                    {
                        if (relation.ValueKind != JsonValueKind.Object
                            || !relation.TryGetProperty("kind", out var kindValue) || kindValue.ValueKind != JsonValueKind.String
                            || !Enum.TryParse<OkfLinkKind>(kindValue.GetString(), false, out var kind) || !Enum.IsDefined(kind)
                            || !relation.TryGetProperty("isImage", out var image) || image.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            throw new ArgumentException("The project snapshot has an invalid captured relation.", nameof(json));
                        string? OptionalText(string name) => !relation.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? null
                            : value.ValueKind == JsonValueKind.String ? value.GetString()
                            : throw new ArgumentException("A captured relation path must be a string or null.", nameof(json));
                        relations.Add(new ProjectReferenceRelation(OptionalText("target"), OptionalText("targetSourcePath"), kind, image.GetBoolean()));
                    }
                }
                routes.Add(new ProjectRouteCandidate(
                    Field("sourcePath"), Field("publicPath"), Field("projectId"),
                    Field("collection"), Field("version"), Field("locale"), publication)
                {
                    InputProfile = inputProfile,
                    InputKind = inputKind,
                    Relations = relations,
                    InputRoot = item.TryGetProperty("inputRoot", out var inputRoot) && inputRoot.ValueKind == JsonValueKind.String ? inputRoot.GetString() : null,
                    InputPath = item.TryGetProperty("inputPath", out var inputPath) && inputPath.ValueKind == JsonValueKind.String ? inputPath.GetString() : null,
                });
            }

            var generation = root.TryGetProperty("projectGeneration", out var generationValue)
                && generationValue.ValueKind == JsonValueKind.Number
                && generationValue.TryGetInt64(out var parsed)
                ? parsed
                : throw new ArgumentException("The project snapshot omits 'projectGeneration'.", nameof(json));
            var acquiredAt = root.TryGetProperty("acquiredAt", out var acquiredValue)
                && acquiredValue.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(acquiredValue.GetString(), out var timestamp)
                ? timestamp
                : DateTimeOffset.UtcNow;

            return new ProjectInspectionSnapshot(
                Required("projectId"),
                generation,
                root.TryGetProperty("coreVersion", out var core) && core.ValueKind == JsonValueKind.String
                    ? core.GetString() ?? "unknown" : "unknown",
                Required("collection"),
                root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String
                    ? language.GetString() ?? "markdown" : "markdown",
                root.TryGetProperty("schema", out var schemaName) && schemaName.ValueKind == JsonValueKind.String
                    ? schemaName.GetString() ?? "document" : "document",
                Required("version"),
                Required("locale"),
                routes,
                acquiredAt,
                root.TryGetProperty("projectHash", out var projectHash) && projectHash.ValueKind == JsonValueKind.String
                    ? projectHash.GetString() : null,
                root.TryGetProperty("schemas", out var schemaSnapshots)
                    ? schemaSnapshots.ValueKind == JsonValueKind.Array
                        ? schemaSnapshots.EnumerateArray().Select(FrontMatterSchemaSnapshot.Parse).ToArray()
                        : throw new ArgumentException("The project schema snapshots must be an array.", nameof(json))
                    : [],
                root.TryGetProperty("markdownProfileId", out var profile) && profile.ValueKind == JsonValueKind.String
                    ? profile.GetString()! : MarkdownOptions.DocumentationProfile,
                root.TryGetProperty("markdownComponents", out var components)
                    ? components.ValueKind == JsonValueKind.Array ? components.EnumerateArray().Select(component => new MarkdownComponentSchema(
                        GeneratedFrontMatterSchema.Text(component, "name") ?? "",
                        GeneratedFrontMatterSchema.Text(component, "propsTypeName") ?? "",
                        GeneratedFrontMatterSchema.Text(component, "schemaJson"),
                        GeneratedFrontMatterSchema.Text(component, "fingerprint") ?? "",
                        GeneratedFrontMatterSchema.Text(component, "semanticRulesJson"))).ToArray()
                        : throw new ArgumentException("Component schema snapshots must be an array.", nameof(json)) : [],
                root.TryGetProperty("semanticSnapshot", out var semantics) && semantics.ValueKind != JsonValueKind.Null
                    ? DocumentSemanticSnapshot.ParseJson(semantics.GetRawText()) : null,
                root.TryGetProperty("semanticRules", out var rules)
                    ? rules.ValueKind == JsonValueKind.Object ? rules.EnumerateObject().ToDictionary(pair => pair.Name,
                        pair => DocumentSemanticRuleSet.ParseJson(pair.Value.GetRawText()), StringComparer.Ordinal)
                        : throw new ArgumentException("Semantic rules must be an object.", nameof(json)) : null,
                ParseInputMetadata(root));
        }
    }

    private static IReadOnlyList<ProjectInputMetadata>? ParseInputMetadata(JsonElement root)
    {
        if (!root.TryGetProperty("inputMetadata", out var values))
            return null;
        if (values.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Input metadata must be an array.");
        return values.EnumerateArray().Select(input =>
        {
            if (input.ValueKind != JsonValueKind.Object
                || !input.TryGetProperty("sourcePath", out var source) || source.ValueKind != JsonValueKind.String
                || !input.TryGetProperty("inputProfile", out var profile) || profile.ValueKind != JsonValueKind.String
                || !Enum.TryParse<ContentInputProfile>(profile.GetString(), false, out var inputProfile) || !Enum.IsDefined(inputProfile)
                || !input.TryGetProperty("inputKind", out var kind) || kind.ValueKind != JsonValueKind.String
                || !Enum.TryParse<ContentInputKind>(kind.GetString(), false, out var inputKind) || !Enum.IsDefined(inputKind))
                throw new ArgumentException("Invalid acquired input metadata.");
            return new ProjectInputMetadata(source.GetString()!, inputProfile, inputKind,
                input.TryGetProperty("inputRoot", out var inputRoot) && inputRoot.ValueKind == JsonValueKind.String ? inputRoot.GetString() : null,
                input.TryGetProperty("inputPath", out var inputPath) && inputPath.ValueKind == JsonValueKind.String ? inputPath.GetString() : null);
        }).ToArray();
    }
}
