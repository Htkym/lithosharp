using System.Text.Json.Serialization;
using LithoSharp.Diagnostics;

namespace LithoSharp.LanguageServer;

internal readonly record struct DiagnosticPosition(int Line, int Character);

internal readonly record struct DiagnosticRange(DiagnosticPosition Start, DiagnosticPosition End)
{
    internal static DiagnosticRange From(SiteSourceLocation location) => new(
        new(location.Line!.Value - 1, (location.Column ?? 1) - 1),
        new((location.EndLine ?? location.Line)!.Value - 1, (location.EndColumn ?? location.Column ?? 1) - 1));
}

internal readonly record struct DiagnosticLocation(string Uri, DiagnosticRange Range);

internal readonly record struct RelatedDiagnostic(DiagnosticLocation Location, string Message);

internal readonly record struct DiagnosticData(string MappingPrecision);

internal readonly record struct ProtocolDiagnostic(
    DiagnosticRange Range, int Severity, string Code, string Source, string Message,
    RelatedDiagnostic[] RelatedInformation, DiagnosticData? Data)
{
    internal static ProtocolDiagnostic From(SiteDiagnostic item)
    {
        if (item.Location?.Line is null)
            throw new InvalidOperationException("A document diagnostic without a reliable line cannot be mapped to an LSP range.");
        var severity = item.Severity switch
        {
            SiteDiagnosticSeverity.Error => 1,
            SiteDiagnosticSeverity.Warning => 2,
            _ => 3,
        };
        RelatedDiagnostic[] related = item.RelatedLocations.Count == 0 ? []
            : item.RelatedLocations.Where(location => location.Line is not null)
                .Select(location => new RelatedDiagnostic(
                    new(SourceUri(location.FilePath), DiagnosticRange.From(location)), "Related source location.")).ToArray();
        return new(DiagnosticRange.From(item.Location), severity, item.Id, "lithosharp", item.Message, related,
            item.MappingPrecision is { } precision ? new DiagnosticData(precision) : null);
    }

    private static string SourceUri(string path) => Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile
        ? uri.AbsoluteUri : Path.IsPathRooted(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : path;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(ProtocolDiagnostic))]
internal sealed partial class DiagnosticJson : JsonSerializerContext;
