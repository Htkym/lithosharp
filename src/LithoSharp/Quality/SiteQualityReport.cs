using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using LithoSharp.Diagnostics;

namespace LithoSharp.Quality;

internal enum SiteDiagnosticFormat
{
    Text,
    Json,
    Sarif,
}

internal sealed class SiteQualityReport
{
    public SiteQualityReport(IEnumerable<SiteDiagnostic>? diagnostics = null)
    {
        var values = (diagnostics ?? []).ToArray();
        if (values.Any(static value => value is null))
            throw new ArgumentException("Diagnostics must not contain null entries.", nameof(diagnostics));
        Diagnostics = new ReadOnlyCollection<SiteDiagnostic>(values
            .OrderBy(static value => value.Id, StringComparer.Ordinal)
            .ThenBy(static value => value.Location?.FilePath, StringComparer.Ordinal)
            .ThenBy(static value => value.Location?.Line)
            .ThenBy(static value => value.Location?.Column)
            .ThenBy(static value => value.Severity)
            .ThenBy(static value => value.Message, StringComparer.Ordinal)
            .ThenBy(static value => value.Location?.EndLine)
            .ThenBy(static value => value.Location?.EndColumn)
            .ThenBy(static value => value.Category, StringComparer.Ordinal)
            .ThenBy(static value => value.MappingPrecision, StringComparer.Ordinal)
            .ThenBy(static value => RelatedKey(value), StringComparer.Ordinal)
            .ThenBy(static value => value.SnapshotIdentity, StringComparer.Ordinal)
            .DistinctBy(static value => (value.Id, value.Severity, value.Message, value.Location?.FilePath, value.Location?.Line, value.Location?.Column, value.Location?.EndLine, value.Location?.EndColumn, value.Category, value.MappingPrecision, RelatedKey(value), value.SnapshotIdentity))
            .ToArray());
    }

    public IReadOnlyList<SiteDiagnostic> Diagnostics { get; }

    /// <summary>Files parsed for this generation; zero when quality checks were disabled.</summary>
    public int HtmlParseCount { get; internal init; }

    /// <summary>Reused local facts still require target and quality-rule checks.</summary>
    public int HtmlFactsCacheHitCount { get; internal init; }

    /// <summary>A candidate inventory captured only by explicit publication inspection; never a promoted baseline.</summary>
    public SitePublicationManifest? PublicationManifest { get; internal init; }

    public SitePublicationCompatibilityState? PublicationCompatibility { get; internal init; }
    public bool PublicationCompatibilityRequired { get; internal init; }

    internal IReadOnlyList<HtmlReferenceSnapshot> HtmlReferences { get; init; } = [];
    internal IReadOnlyList<CssReferenceSnapshot> CssReferences { get; init; } = [];
    internal IReadOnlyList<HtmlAnchorReference> AnchorReferences { get; init; } = [];

    public string Format(SiteDiagnosticFormat format) => format switch
    {
        SiteDiagnosticFormat.Text => FormatText(),
        SiteDiagnosticFormat.Json => FormatJson(),
        SiteDiagnosticFormat.Sarif => FormatSarif(),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private string FormatText() => (PublicationCompatibility is { } state ? $"Publication compatibility: {state} (required: {PublicationCompatibilityRequired}).\n" : "")
        + string.Join("\n", Diagnostics.Select(static diagnostic =>
        $"{diagnostic.Severity.ToString().ToUpperInvariant()} {diagnostic.Id}"
        + (string.IsNullOrEmpty(diagnostic.Category) ? "" : $" [{diagnostic.Category}]")
        + $": {diagnostic.Message}"
        + (diagnostic.Location is null ? "" : FormatTextLocation(diagnostic.Location))));

    private static string FormatTextLocation(SiteSourceLocation location) =>
        $" ({location.FilePath}:{location.Line?.ToString() ?? "?"}:{location.Column?.ToString() ?? "?"}" +
        (location.EndLine is null ? "" : $"-{location.EndLine}:{location.EndColumn?.ToString() ?? "?"}") + ")";

    private string FormatJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            WritePublicationState(writer);
            writer.WriteStartArray("diagnostics");
            foreach (var diagnostic in Diagnostics)
                WriteDiagnostic(writer, diagnostic);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private string FormatSarif()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("version", "2.1.0");
            writer.WriteString("$schema", "https://json.schemastore.org/sarif-2.1.0.json");
            writer.WriteStartArray("runs");
            writer.WriteStartObject();
            if (PublicationCompatibility is not null)
            {
                writer.WriteStartObject("properties");
                WritePublicationState(writer);
                writer.WriteEndObject();
            }
            writer.WriteStartObject("tool");
            writer.WriteStartObject("driver");
            writer.WriteString("name", "LithoSharp");
            writer.WriteStartArray("rules");
            foreach (var id in Diagnostics.Select(static d => d.Id).Distinct(StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("id", id);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartArray("results");
            foreach (var diagnostic in Diagnostics)
            {
                writer.WriteStartObject();
                writer.WriteString("ruleId", diagnostic.Id);
                writer.WriteString("level", diagnostic.Severity switch { SiteDiagnosticSeverity.Error => "error", SiteDiagnosticSeverity.Warning => "warning", _ => "note" });
                writer.WriteStartObject("message");
                writer.WriteString("text", diagnostic.Message);
                writer.WriteEndObject();
                if (diagnostic.Location is { } location)
                {
                    writer.WriteStartArray("locations");
                    writer.WriteStartObject();
                    writer.WriteStartObject("physicalLocation");
                    writer.WriteStartObject("artifactLocation");
                    writer.WriteString("uri", ArtifactUri(location.FilePath));
                    writer.WriteEndObject();
                    if (location.Line is { } line)
                    {
                        writer.WriteStartObject("region");
                        writer.WriteNumber("startLine", line);
                        if (location.Column is { } column)
                            writer.WriteNumber("startColumn", column);
                        if (location.EndLine is { } endLine)
                            writer.WriteNumber("endLine", endLine);
                        if (location.EndColumn is { } endColumn)
                            writer.WriteNumber("endColumn", endColumn);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                }
                if (diagnostic.Category is not null || diagnostic.MappingPrecision is not null)
                {
                    writer.WriteStartObject("properties");
                    if (diagnostic.Category is { } category)
                        writer.WriteString("category", category);
                    if (diagnostic.MappingPrecision is { } precision)
                        writer.WriteString("mappingPrecision", precision);
                    writer.WriteEndObject();
                }
                if (diagnostic.RelatedLocations.Count > 0)
                {
                    writer.WriteStartArray("relatedLocations");
                    foreach (var related in diagnostic.RelatedLocations)
                    {
                        writer.WriteStartObject();
                        writer.WriteStartObject("physicalLocation");
                        writer.WriteStartObject("artifactLocation");
                        writer.WriteString("uri", ArtifactUri(related.FilePath));
                        writer.WriteEndObject();
                        if (related.Line is { } relatedLine)
                        {
                            writer.WriteStartObject("region");
                            writer.WriteNumber("startLine", relatedLine);
                            if (related.Column is { } relatedColumn)
                                writer.WriteNumber("startColumn", relatedColumn);
                            if (related.EndLine is { } relatedEndLine)
                                writer.WriteNumber("endLine", relatedEndLine);
                            if (related.EndColumn is { } relatedEndColumn)
                                writer.WriteNumber("endColumn", relatedEndColumn);
                            writer.WriteEndObject();
                        }
                        writer.WriteEndObject();
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string ArtifactUri(string path)
    {
        path = path.Replace('\\', '/');
        if (Path.IsPathRooted(path))
            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        return string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
    }

    private void WritePublicationState(Utf8JsonWriter writer)
    {
        if (PublicationCompatibility is not { } state)
            return;
        writer.WriteStartObject("publicationCompatibility");
        writer.WriteString("state", state.ToString());
        writer.WriteBoolean("required", PublicationCompatibilityRequired);
        writer.WriteEndObject();
    }

    private static string RelatedKey(SiteDiagnostic diagnostic) =>
        string.Join(";", diagnostic.RelatedLocations.Select(static related => string.Concat(related.FilePath, ":", related.Line?.ToString(), ":", related.Column?.ToString(), "-", related.EndLine?.ToString(), ":", related.EndColumn?.ToString())));

    private static void WriteLocationBody(Utf8JsonWriter writer, SiteSourceLocation location)
    {
        writer.WriteString("filePath", location.FilePath);
        if (location.Line is { } line)
            writer.WriteNumber("line", line);
        if (location.Column is { } column)
            writer.WriteNumber("column", column);
        if (location.EndLine is { } endLine)
            writer.WriteNumber("endLine", endLine);
        if (location.EndColumn is { } endColumn)
            writer.WriteNumber("endColumn", endColumn);
    }

    private static void WriteDiagnostic(Utf8JsonWriter writer, SiteDiagnostic diagnostic)
    {
        writer.WriteStartObject();
        writer.WriteString("id", diagnostic.Id);
        writer.WriteString("severity", diagnostic.Severity.ToString());
        writer.WriteString("message", diagnostic.Message);
        if (diagnostic.Category is { } category)
            writer.WriteString("category", category);
        if (diagnostic.MappingPrecision is { } precision)
            writer.WriteString("mappingPrecision", precision);
        if (diagnostic.Location is { } location)
        {
            writer.WriteStartObject("location");
            WriteLocationBody(writer, location);
            writer.WriteEndObject();
        }
        if (diagnostic.RelatedLocations.Count > 0)
        {
            writer.WriteStartArray("relatedLocations");
            foreach (var related in diagnostic.RelatedLocations)
            {
                writer.WriteStartObject();
                WriteLocationBody(writer, related);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }
}

internal sealed class SiteQualityValidationException : InvalidOperationException
{
    public SiteQualityValidationException(SiteQualityReport report) : base("Site quality validation failed.")
    {
        ArgumentNullException.ThrowIfNull(report);
        Report = report;
    }
    public SiteQualityReport Report { get; }
    public IReadOnlyList<SiteDiagnostic> Diagnostics => Report.Diagnostics;
}

// Captured at the existing LSQ002 decision, including non-navigation and CSS references.
internal sealed record HtmlAnchorReference(string SourcePath, string TargetPath, string Fragment);
