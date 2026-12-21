using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Diagnostics;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private void CancelRequest(JsonElement @params)
    {
        if (@params.ValueKind == JsonValueKind.Object
            && @params.TryGetProperty("id", out var value))
        {
            var id = value.ValueKind switch
            {
                JsonValueKind.String => value.GetRawText(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
            if (id is not null && requests.TryGetValue(id, out var source))
            {
                try
                {
                    source.Cancel();
                }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private static JsonObject Position(int line, int character) => new() { ["line"] = line, ["character"] = character };

    private static JsonObject LspRange(SiteSourceLocation location) => new()
    {
        ["start"] = Position(location.Line!.Value - 1, (location.Column ?? 1) - 1),
        ["end"] = Position((location.EndLine ?? location.Line)!.Value - 1, (location.EndColumn ?? location.Column ?? 1) - 1),
    };

    private static JsonObject ToLspDiagnostic(SiteDiagnostic diagnostic)
    {
        if (diagnostic.Location?.Line is null)
            throw new InvalidOperationException("A document diagnostic without a reliable line cannot be mapped to an LSP range.");

        return new JsonObject
        {
            ["range"] = LspRange(diagnostic.Location),
            ["severity"] = diagnostic.Severity switch
            {
                SiteDiagnosticSeverity.Error => 1,
                SiteDiagnosticSeverity.Warning => 2,
                _ => 3,
            },
            ["code"] = diagnostic.Id,
            ["source"] = "lithosharp",
            ["message"] = diagnostic.Message,
            ["relatedInformation"] = new JsonArray(diagnostic.RelatedLocations.Where(related => related.Line is not null)
                .Select(related => new JsonObject
                {
                    ["location"] = new JsonObject { ["uri"] = SourceUri(related.FilePath), ["range"] = LspRange(related) },
                    ["message"] = "Related source location.",
                }).ToArray()),
            ["data"] = diagnostic.MappingPrecision is { } precision ? new JsonObject { ["mappingPrecision"] = precision } : null,
        };
    }

    private static string SourceUri(string path) => Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile
        ? uri.AbsoluteUri : Path.IsPathRooted(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : path;

    private void Publish(string uri, long version, JsonObject[] diagnostics, long? openGeneration = null, long? contextGeneration = null) =>
        Notify("textDocument/publishDiagnostics", writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("uri", uri);
            writer.WriteStartArray("diagnostics");
            foreach (var diagnostic in diagnostics)
                diagnostic.WriteTo(writer);
            writer.WriteEndArray();
            if (version >= 0)
            {
                writer.WriteNumber("version", version);
                WriteNumber(writer, "lithosharpOpenGeneration", openGeneration);
                WriteNumber(writer, "lithosharpContextGeneration", contextGeneration);
            }
            writer.WriteEndObject();
        });

    private static void WriteNumber(Utf8JsonWriter writer, string name, long? value)
    {
        if (value.HasValue)
            writer.WriteNumber(name, value.Value);
        else
            writer.WriteNull(name);
    }

    private void Notify(string method, JsonObject parameters) => Notify(method, writer => parameters.WriteTo(writer));

    private void Notify(string method, Action<Utf8JsonWriter> parameters) => transport.WriteMessage(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString("jsonrpc", "2.0");
        writer.WriteString("method", method);
        writer.WritePropertyName("params");
        parameters(writer);
        writer.WriteEndObject();
    });

    private void Reply(string rawId, JsonNode? result) =>
        transport.WriteMessage(writer => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(rawId), ["result"] = result }.WriteTo(writer));

    private void ReplyNull(string rawId) => Reply(rawId, null);

    private void ReplyError(string rawId, int code, string message) =>
        transport.WriteMessage(writer => new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = JsonNode.Parse(rawId),
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        }.WriteTo(writer));
}
