using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal sealed record ContentFile(string FullPath, string RelativePath)
{
    internal ContentInputKind Kind { get; init; } = ContentInputKind.Markdown;
}

internal static class ContentValues
{
    public static IReadOnlyDictionary<string, object?> FromYaml(IReadOnlyDictionary<string, object?> values)
    {
        var materialized = values.ToDictionary(
            static pair => pair.Key.Normalize(NormalizationForm.FormC),
            static pair => FromYamlValue(pair.Value),
            StringComparer.Ordinal);
        return values is LocatedYamlMapping mapping
            ? new LocatedYamlMapping(materialized,
                values.Keys.ToDictionary(static key => key, mapping.GetKeyLocation, StringComparer.Ordinal),
                values.Keys.ToDictionary(static key => key, mapping.GetValueLocation, StringComparer.Ordinal), mapping.Location)
            : materialized;
    }

    private static object? FromYamlValue(object? value) => value switch
    {
        LocatedYamlScalar scalar => scalar.Value,
        IReadOnlyDictionary<string, object?> mapping => FromYaml(mapping),
        LocatedYamlSequence sequence => new LocatedYamlSequence(sequence.Select(FromYamlValue).ToArray(),
            sequence.Location, Enumerable.Range(0, sequence.Count).Select(index => sequence.GetItemLocation(index)).ToArray()),
        IReadOnlyList<object?> sequence => sequence.Select(FromYamlValue).ToList(),
        _ => value
    };

    public static Dictionary<string, object?> FromJson(JsonElement element) =>
        element.EnumerateObject().ToDictionary(
            static property => property.Name.Normalize(NormalizationForm.FormC),
            static property => ToValue(property.Value),
            StringComparer.Ordinal);

    public static string EntryId(IReadOnlyDictionary<string, object?> values, string path, int index, int count)
    {
        if (values.TryGetValue("id", out var value)
            && LocatedYamlValue.Unwrap(value) is string id
            && !string.IsNullOrWhiteSpace(id))
        {
            return id.Normalize(NormalizationForm.FormC);
        }

        return count == 1 ? path : $"{path}#{index + 1}";
    }

    private static object? ToValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDecimal(out var decimalValue) => decimalValue,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(
            static property => property.Name.Normalize(NormalizationForm.FormC),
            static property => ToValue(property.Value),
            StringComparer.Ordinal),
        JsonValueKind.Array => value.EnumerateArray().Select(ToValue).ToList(),
        _ => value.Clone(),
    };
}

internal static class ContentDiagnostic
{
    public static SiteDiagnostic Error(string id, string message, string path, int? line = null, int? column = null) =>
        new(id, SiteDiagnosticSeverity.Error, message, new SiteSourceLocation(path, line, column));

    public static SiteSourceLocation Location(string path) => new(path, 1, 1);
}
