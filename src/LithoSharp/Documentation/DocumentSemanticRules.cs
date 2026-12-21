using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal enum DocumentSemanticPublication
{
    Unknown,
    Published,
    Unpublished
}

internal enum DocumentSemanticState
{
    Passed,
    Failed,
    Deferred,
    NotApplicable
}

internal enum DocumentSemanticStage
{
    Static,
    Catalog,
    Runtime
}

internal enum DocumentSemanticRuleKind
{
    RequiredWhen,
    RequiredWhenPublished,
    Reference
}

internal enum DocumentSemanticReferenceState
{
    Resolved,
    Unpublished,
    Missing,
    Unknown
}

internal sealed record DocumentSemanticScope(string Collection, string Version, string Locale);
internal sealed class DocumentSemanticRule
{
    private DocumentSemanticRule(DocumentSemanticRuleKind kind, string field, string? conditionField, string? expectedValue, bool sameVersion, bool sameLocale, bool publishedTarget, bool publishedSourceOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        if (field.Split('.').Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("A field path must contain nonempty member names.", nameof(field));
        if (conditionField is not null && conditionField.Split('.').Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("A condition field path must contain nonempty member names.", nameof(conditionField));
        Kind = kind;
        Field = field.Normalize();
        ConditionField = conditionField?.Normalize();
        ExpectedValue = expectedValue;
        SameVersion = sameVersion;
        SameLocale = sameLocale;
        PublishedTarget = publishedTarget;
        PublishedSourceOnly = publishedSourceOnly;
    }

    public DocumentSemanticRuleKind Kind { get; }
    public string Field { get; }
    public string? ConditionField { get; }
    public string? ExpectedValue { get; }
    public bool SameVersion { get; }
    public bool SameLocale { get; }
    public bool PublishedTarget { get; }
    public bool PublishedSourceOnly { get; }
    public DocumentSemanticStage Stage => Kind == DocumentSemanticRuleKind.RequiredWhen ? DocumentSemanticStage.Static : Kind == DocumentSemanticRuleKind.Reference ? DocumentSemanticStage.Catalog : DocumentSemanticStage.Runtime;

    public static DocumentSemanticRule RequiredWhen(string field, string conditionField, string expectedValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conditionField);
        ArgumentNullException.ThrowIfNull(expectedValue);
        return new(DocumentSemanticRuleKind.RequiredWhen, field, conditionField, expectedValue, false, false, false, false);
    }

    public static DocumentSemanticRule RequiredWhenPublished(string field) => new(DocumentSemanticRuleKind.RequiredWhenPublished, field, null, null, false, false, false, true);
    public static DocumentSemanticRule Reference(string field, bool sameVersion = true, bool sameLocale = true, bool publishedTarget = true, bool publishedSourceOnly = false) => new(DocumentSemanticRuleKind.Reference, field, null, null, sameVersion, sameLocale, publishedTarget, publishedSourceOnly);
}

internal sealed class DocumentSemanticDocument
{
    public DocumentSemanticDocument(DocumentKey key, string sourcePath, IReadOnlyDictionary<string, object?> values, DocumentSemanticPublication publication, bool isComplete, IReadOnlyDictionary<string, SiteSourceLocation>? locations = null)
    {
        ValidateKey(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(values);
        if (!Enum.IsDefined(publication))
            throw new ArgumentOutOfRangeException(nameof(publication));
        Key = key;
        SourcePath = sourcePath;
        Values = FreezeMap(values);
        Publication = publication;
        IsComplete = isComplete;
        Locations = new ReadOnlyDictionary<string, SiteSourceLocation>((locations ?? new Dictionary<string, SiteSourceLocation>()).ToDictionary(pair => pair.Key.Normalize(), pair => pair.Value ?? throw new ArgumentException("Field locations must not contain null.", nameof(locations)), StringComparer.Ordinal));
    }

    public DocumentKey Key { get; }
    public string SourcePath { get; }
    public IReadOnlyDictionary<string, object?> Values { get; }
    public DocumentSemanticPublication Publication { get; }
    public bool IsComplete { get; }
    public IReadOnlyDictionary<string, SiteSourceLocation> Locations { get; }

    internal SiteSourceLocation Location(string field) => Locations.GetValueOrDefault(field) ?? Locations.GetValueOrDefault(field.Split('[')[0]) ?? new SiteSourceLocation(SourcePath);
    internal bool TryValue(string field, out object? value)
    {
        value = Values;
        foreach (var name in field.Split('.'))
        {
            if (value is not IReadOnlyDictionary<string, object?> mapping || !mapping.TryGetValue(name, out value))
                return false;
        }

        return true;
    }

    internal static DocumentSemanticDocument FromLocated(DocumentKey key, string sourcePath, LocatedYamlMapping? values, DocumentSemanticPublication publication, bool isComplete)
    {
        var locations = new Dictionary<string, SiteSourceLocation>(StringComparer.Ordinal);
        SiteSourceLocation Remap(SiteSourceLocation original) => new(sourcePath, original.Line, original.Column, original.EndLine, original.EndColumn);
        void VisitValue(object? value, string field)
        {
            value = LocatedYamlValue.Unwrap(value);
            if (value is LocatedYamlMapping nested)
                Visit(nested, field);
            else if (value is LocatedYamlSequence sequence)
                for (var index = 0; index < sequence.Count; index++)
                {
                    var item = field + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                    locations[item] = Remap(sequence.GetItemLocation(index));
                    VisitValue(sequence[index], item);
                }
        }

        void Visit(LocatedYamlMapping mapping, string prefix)
        {
            foreach (var pair in mapping)
            {
                var field = prefix.Length == 0 ? pair.Key : prefix + "." + pair.Key;
                locations[field] = Remap(mapping.GetValueLocation(pair.Key));
                VisitValue(pair.Value, field);
            }
        }

        if (values is not null)
            Visit(values, string.Empty);
        return new(key, sourcePath, (IReadOnlyDictionary<string, object?>?)values ?? new Dictionary<string, object?>(), publication, isComplete && values is not null, locations);
    }

    internal static void ValidateKey(DocumentKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _ = new ContentCollectionId(key.Collection);
        _ = new ContentEntryId(key.Version);
        _ = CultureInfo.GetCultureInfo(key.Locale);
        _ = new ContentEntryId(key.Id);
    }

    private static IReadOnlyDictionary<string, object?> FreezeMap(IReadOnlyDictionary<string, object?> values, int depth = 0) => new ReadOnlyDictionary<string, object?>(values.ToDictionary(pair => pair.Key.Normalize(), pair => Freeze(pair.Value, depth + 1), StringComparer.Ordinal));
    private static object? Freeze(object? value, int depth)
    {
        if (depth > 64)
            throw new ArgumentException("Semantic metadata exceeds the nesting limit.", nameof(value));
        value = LocatedYamlValue.Unwrap(value);
        if (value is double number && !double.IsFinite(number) || value is float single && !float.IsFinite(single))
            throw new ArgumentException("Semantic numeric metadata must be finite; native scalar text can preserve other YAML values.", nameof(value));
        return value switch
        {
            null or string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or DocumentKey => value,
            IReadOnlyDictionary<string, object?> mapping => FreezeMap(mapping, depth),
            IReadOnlyList<object?> list => Array.AsReadOnly(list.Select(item => Freeze(item, depth + 1)).ToArray()),
            JsonElement element => FreezeJson(element, depth),
            _ => throw new ArgumentException("Semantic metadata accepts only scalar, mapping, sequence, or document-key values.", nameof(value)),
        };
    }

    private static object? FreezeJson(JsonElement element, int depth) => element.ValueKind switch
    {
        JsonValueKind.Object => FreezeMap(element.EnumerateObject().ToDictionary(pair => pair.Name, pair => (object?)pair.Value, StringComparer.Ordinal), depth),
        JsonValueKind.Array => Array.AsReadOnly(element.EnumerateArray().Select(item => Freeze(item, depth + 1)).ToArray()),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => throw new ArgumentException("Undefined JSON is not semantic metadata."),
    };
}

internal sealed class DocumentSemanticReference
{
    internal DocumentSemanticReference(DocumentKey key, DocumentSemanticReferenceState state, SiteRoute? route, SiteSourceLocation? location)
    {
        Key = key;
        State = state;
        Route = route;
        Location = location;
    }

    public DocumentKey Key { get; }
    public DocumentSemanticReferenceState State { get; }
    public SiteRoute? Route { get; }
    public SiteSourceLocation? Location { get; }
}

internal sealed partial class DocumentSemanticSnapshot
{
    private readonly IReadOnlyDictionary<DocumentKey, DocumentSemanticDocument> documents;
    public DocumentSemanticSnapshot(DocumentCatalog catalog, IEnumerable<DocumentSemanticDocument> documents, bool isComplete, IEnumerable<DocumentSemanticScope>? completeScopes = null)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentNullException.ThrowIfNull(documents);
        this.documents = new ReadOnlyDictionary<DocumentKey, DocumentSemanticDocument>(documents.ToDictionary(document => (document ?? throw new ArgumentException("Documents must not contain null.", nameof(documents))).Key));
        foreach (var document in this.documents.Values)
        {
            var published = FindPage(document.Key) is not null;
            if (document.Publication == DocumentSemanticPublication.Published && !published || document.Publication == DocumentSemanticPublication.Unpublished && published)
                throw new ArgumentException("Publication evidence must agree with the published catalog.", nameof(documents));
        }

        IsComplete = isComplete;
        CompleteScopes = completeScopes is null ? null : Array.AsReadOnly(completeScopes.Select(scope =>
        {
            ArgumentNullException.ThrowIfNull(scope);
            DocumentSemanticDocument.ValidateKey(new(scope.Collection, scope.Version, scope.Locale, "scope"));
            return scope;
        }).Distinct().ToArray());
    }

    public DocumentCatalog Catalog { get; }
    public IReadOnlyList<DocumentSemanticDocument> Documents => Array.AsReadOnly(documents.Values.OrderBy(document => document.Key.ToString(), StringComparer.Ordinal).ToArray());
    public bool IsComplete { get; }
    public IReadOnlyList<DocumentSemanticScope>? CompleteScopes { get; }

    public DocumentSemanticReference Resolve(DocumentKey key)
    {
        DocumentSemanticDocument.ValidateKey(key);
        if (FindPage(key) is { } page)
            return new(key, DocumentSemanticReferenceState.Resolved, page.Route, new SiteSourceLocation(documents.TryGetValue(key, out var evidence) ? evidence.SourcePath : page.SourcePath));
        if (documents.TryGetValue(key, out var document))
            return new(key, document.Publication == DocumentSemanticPublication.Unpublished ? DocumentSemanticReferenceState.Unpublished : DocumentSemanticReferenceState.Unknown, null, new SiteSourceLocation(document.SourcePath));
        var complete = IsComplete && (CompleteScopes is null || CompleteScopes.Contains(new(key.Collection, key.Version, key.Locale)));
        return new(key, complete ? DocumentSemanticReferenceState.Missing : DocumentSemanticReferenceState.Unknown, null, null);
    }

    private DocumentPage? FindPage(DocumentKey key)
    {
        try
        {
            return Catalog.Resolve(key);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }
}

internal sealed class DocumentSemanticAssessment
{
    internal DocumentSemanticAssessment(DocumentKey document, DocumentSemanticRule rule, DocumentSemanticState state, IEnumerable<SiteDiagnostic>? diagnostics = null)
    {
        Document = document;
        Rule = rule;
        State = state;
        Diagnostics = Array.AsReadOnly((diagnostics ?? []).ToArray());
    }

    public DocumentKey Document { get; }
    public DocumentSemanticRule Rule { get; }
    public DocumentSemanticState State { get; }
    public IReadOnlyList<SiteDiagnostic> Diagnostics { get; }
}
