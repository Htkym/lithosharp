using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal sealed partial class DocumentSemanticRuleSet
{
    public static DocumentSemanticRuleSet Documentation { get; } = new([DocumentSemanticRule.RequiredWhenPublished("supported_version"), DocumentSemanticRule.Reference("prerequisites")]);

    public DocumentSemanticRuleSet(IEnumerable<DocumentSemanticRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        Rules = Array.AsReadOnly(rules.Select(rule => rule ?? throw new ArgumentException("Rules must not contain null.", nameof(rules))).ToArray());
        if (Rules.GroupBy(rule => (rule.Kind, rule.Field, rule.ConditionField, rule.ExpectedValue)).Any(group => group.Skip(1).Any()))
            throw new ArgumentException("Duplicate semantic rules are not allowed.", nameof(rules));
    }

    public IReadOnlyList<DocumentSemanticRule> Rules { get; }

    public IReadOnlyList<DocumentSemanticAssessment> Evaluate(DocumentSemanticDocument document, DocumentSemanticSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Array.AsReadOnly(Rules.Select(rule => EvaluateRule(document, snapshot, rule)).ToArray());
    }

    private static DocumentSemanticAssessment EvaluateRule(DocumentSemanticDocument document, DocumentSemanticSnapshot? snapshot, DocumentSemanticRule rule)
    {
        DocumentSemanticAssessment Result(DocumentSemanticState state, params SiteDiagnostic[] diagnostics) => new(document.Key, rule, state, diagnostics);
        SiteDiagnostic Diagnostic(string id, string message, SiteDiagnosticSeverity severity = SiteDiagnosticSeverity.Error, SiteSourceLocation? related = null) => new(id, severity, message, document.Location(rule.Field), "document-semantics", related is null ? [] : [related]);
        DocumentSemanticAssessment Deferred(string message) => Result(DocumentSemanticState.Deferred, Diagnostic("LSDOC214", message, SiteDiagnosticSeverity.Info));
        if (!document.IsComplete)
            return Deferred("Document metadata is incomplete; this semantic constraint was not validated.");
        if (rule.PublishedSourceOnly)
        {
            if (document.Publication == DocumentSemanticPublication.Unknown)
                return Deferred("Publication depends on the build policy; this semantic constraint requires a captured publication decision.");
            if (document.Publication == DocumentSemanticPublication.Unpublished)
                return Result(DocumentSemanticState.NotApplicable);
        }

        if (rule.Kind == DocumentSemanticRuleKind.RequiredWhen)
        {
            if (!document.TryValue(rule.ConditionField!, out var condition) || !GeneratedContentBindingContext.ConditionalMatches(condition, rule.ExpectedValue!))
                return Result(DocumentSemanticState.NotApplicable);
        }

        document.TryValue(rule.Field, out var value);
        if (rule.Kind != DocumentSemanticRuleKind.Reference)
            return Missing(value) ? Result(DocumentSemanticState.Failed, Diagnostic("LSDOC210", $"Field '{rule.Field}' is required by the declared document constraint.")) : Result(DocumentSemanticState.Passed);
        if (Missing(value))
            return Result(DocumentSemanticState.NotApplicable);
        if (snapshot is null)
            return Deferred("The document catalog is unavailable; referenced documents were not validated.");
        var targets = value is IReadOnlyList<object?> list ? list : [value];
        var diagnostics = new List<SiteDiagnostic>();
        var deferred = false;
        for (var index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            var location = document.Location(value is IReadOnlyList<object?> ? rule.Field + "[" + index.ToString(CultureInfo.InvariantCulture) + "]" : rule.Field);
            SiteDiagnostic ReferenceDiagnostic(string id, string message, SiteDiagnosticSeverity severity = SiteDiagnosticSeverity.Error, SiteSourceLocation? related = null) => new(id, severity, message, location, "document-semantics", related is null ? [] : [related]);
            if (!TryTarget(document.Key, target, out var key))
            {
                diagnostics.Add(ReferenceDiagnostic("LSDOC211", $"Field '{rule.Field}' requires document IDs or explicit collection/version/locale/id references."));
                continue;
            }

            var reference = snapshot.Resolve(key!);
            if (rule.SameVersion && key!.Version != document.Key.Version)
                diagnostics.Add(ReferenceDiagnostic("LSDOC213", $"Document reference '{key}' must use version '{document.Key.Version}'.", related: reference.Location));
            if (rule.SameLocale && key!.Locale != document.Key.Locale)
                diagnostics.Add(ReferenceDiagnostic("LSDOC213", $"Document reference '{key}' must use locale '{document.Key.Locale}'.", related: reference.Location));
            switch (reference.State)
            {
                case DocumentSemanticReferenceState.Missing:
                    diagnostics.Add(ReferenceDiagnostic("LSDOC211", $"Referenced document '{key}' is absent from the complete input catalog."));
                    break;
                case DocumentSemanticReferenceState.Unpublished when rule.PublishedTarget && document.Publication == DocumentSemanticPublication.Published:
                    diagnostics.Add(ReferenceDiagnostic("LSDOC212", $"Published document '{document.Key}' must not reference unpublished document '{key}'.", related: reference.Location));
                    break;
                case DocumentSemanticReferenceState.Unpublished when rule.PublishedTarget && document.Publication == DocumentSemanticPublication.Unknown:
                    deferred = true;
                    diagnostics.Add(ReferenceDiagnostic("LSDOC214", $"Reference '{key}' exists, but checking its publication requires the source document's build publication decision.", SiteDiagnosticSeverity.Info, reference.Location));
                    break;
                case DocumentSemanticReferenceState.Unknown:
                    deferred = true;
                    diagnostics.Add(ReferenceDiagnostic("LSDOC214", $"Referenced document '{key}' cannot be confirmed from the captured catalog.", SiteDiagnosticSeverity.Info, reference.Location));
                    break;
            }
        }

        return new(document.Key, rule, diagnostics.Any(diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error) ? DocumentSemanticState.Failed : deferred ? DocumentSemanticState.Deferred : DocumentSemanticState.Passed, diagnostics);
    }

    private static bool Missing(object? value) => GeneratedContentBindingContext.ConditionalMissing(value);
    private static bool TryTarget(DocumentKey source, object? value, out DocumentKey? key)
    {
        key = value as DocumentKey;
        if (key is null && value is string id && !string.IsNullOrWhiteSpace(id))
            key = source with
            {
                Id = id
            };
        if (key is null && value is IReadOnlyDictionary<string, object?> map && map.Count == 4 && map.TryGetValue("collection", out var collection) && collection is string c && map.TryGetValue("version", out var version) && version is string v && map.TryGetValue("locale", out var locale) && locale is string l && map.TryGetValue("id", out var documentId) && documentId is string i)
            key = new(c, v, l, i);
        if (key is null)
            return false;
        try
        {
            DocumentSemanticDocument.ValidateKey(key);
            return true;
        }
        catch (ArgumentException)
        {
            key = null;
            return false;
        }
    }
}
