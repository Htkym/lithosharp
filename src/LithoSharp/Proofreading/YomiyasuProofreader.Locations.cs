using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Quality;
using Syntamark;

namespace LithoSharp.Proofreading;

internal static partial class YomiyasuProofreader
{
    private static (ProseMapping Mapping, string? Replacement) Locate(BatchSegment? entry, int line, string rule,
        string message, JsonElement finding, CancellationToken token)
    {
        if (entry is null)
            return (new ProseMapping([], MarkdownMappingPrecision.Unknown), null);

        var rawLine = entry.Coordinates.ToRawLine(line - entry.FirstLine + 1);
        var text = entry.Segment.Text.AsSpan(rawLine.Start, rawLine.Length);
        if (finding.TryGetProperty("snippet", out var snippetValue) && snippetValue.ValueKind == JsonValueKind.String
            && snippetValue.GetString() is { Length: > 0 } snippet)
        {
            var (literal, suggestion) = Literal(rule, message, snippet);
            if (literal is { Length: > 0 })
            {
                var position = text.IndexOf(literal, StringComparison.Ordinal);
                if (position >= 0 && position == text.LastIndexOf(literal, StringComparison.Ordinal))
                {
                    var length = literal.Length;
                    if (rule == "meta_filler" && text[(position + length)..].StartsWith("、"))
                        length++;
                    var exact = entry.Segment.Map(new SourceSpan(rawLine.Start + position, length), token);
                    return (exact, suggestion);
                }
            }
        }

        var mapping = entry.Segment.Map(rawLine, token);
        return (mapping.Precision == MarkdownMappingPrecision.Exact
            ? mapping with { Precision = MarkdownMappingPrecision.CoveringTokens } : mapping, null);
    }

    private static (string? Literal, string? Suggestion) Literal(string rule, string message, string snippet)
    {
        if (rule == "bold_not_rendered" && snippet.Split(" → ", StringSplitOptions.None) is [var original, var suggestion]
            && suggestion.Length > 0 && !suggestion.Any(char.IsControl))
            return (original, suggestion);
        if (rule == "emoji_prohibited" && message.StartsWith("絵文字（", StringComparison.Ordinal))
        {
            var end = message.IndexOf("）が検出", StringComparison.Ordinal);
            if (end > 4 && message[4..end] is { } glyph && new StringInfo(glyph).LengthInTextElements == 1
                && snippet.Contains(glyph, StringComparison.Ordinal))
                return (glyph, "");
        }
        if (rule == "meta_filler" && message.StartsWith("前置フィラー「", StringComparison.Ordinal))
        {
            var end = message.IndexOf("」が検出", StringComparison.Ordinal);
            if (end > 7 && message[7..end] is { } filler && snippet.Contains(filler, StringComparison.Ordinal))
                return (filler, "");
        }
        return (null, null);
    }

    internal static string ToSarif(IReadOnlyList<ProofreadingFinding> findings)
    {
        var report = new SiteQualityReport(findings.Select(item => item.Diagnostic));
        var sarif = JsonNode.Parse(report.Format(SiteDiagnosticFormat.Sarif))!;
        var run = sarif["runs"]![0]!;
        run["columnKind"] = "utf16CodeUnits";
        var results = run["results"]!;
        var fixes = findings.Where(item => item.SuggestedEdit is not null)
            .ToDictionary(item => item.Diagnostic, item => item.SuggestedEdit!);
        for (var i = 0; i < report.Diagnostics.Count; i++)
        {
            if (!fixes.TryGetValue(report.Diagnostics[i], out var edit))
                continue;
            var item = results[i]!;
            var location = item["locations"]![0]!["physicalLocation"]!;
            item["fixes"] = new JsonArray(new JsonObject
            {
                ["description"] = new JsonObject { ["text"] = edit.OriginalText + " → " + edit.Replacement },
                ["artifactChanges"] = new JsonArray(new JsonObject
                {
                    ["artifactLocation"] = location["artifactLocation"]!.DeepClone(),
                    ["replacements"] = new JsonArray(new JsonObject
                    {
                        ["deletedRegion"] = location["region"]!.DeepClone(),
                        ["insertedContent"] = new JsonObject { ["text"] = edit.Replacement },
                    }),
                }),
            });
        }
        return sarif.ToJsonString();
    }
}
