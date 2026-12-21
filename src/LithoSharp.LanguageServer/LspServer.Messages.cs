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

    private static JsonObject LspRange(SiteSourceLocation location)
    {
        var range = DiagnosticRange.From(location);
        return new JsonObject
        {
            ["start"] = Position(range.Start.Line, range.Start.Character),
            ["end"] = Position(range.End.Line, range.End.Character),
        };
    }

    private void Publish(string uri, long version, IReadOnlyList<SiteDiagnostic> diagnostics, long? openGeneration = null, long? contextGeneration = null) =>
        Notify("textDocument/publishDiagnostics", writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("uri", uri);
            writer.WriteStartArray("diagnostics");
            for (var i = 0; i < diagnostics.Count; i++)
                JsonSerializer.Serialize(writer, ProtocolDiagnostic.From(diagnostics[i]), DiagnosticJson.Default.ProtocolDiagnostic);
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
