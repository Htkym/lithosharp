using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LithoSharp.Tool;

internal sealed class McpProtocol(McpHost host)
{
    private const string Version = "2025-06-18";
    private const string Legacy = "2024-11-05";
    private string protocol = Version;

    private sealed record Tool(string Name, string Description, string Required, params string[] Optional)
    {
        internal JsonObject Definition()
        {
            var properties = new JsonObject { [Required] = new JsonObject { ["type"] = "string", ["minLength"] = 1 } };
            foreach (var name in Optional)
                properties[name] = name switch
                {
                    "limit" => new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 20, ["default"] = 8 },
                    "maxTokens" => new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    _ => new JsonObject { ["type"] = "string" }
                };
            return new JsonObject
            {
                ["name"] = Name,
                ["description"] = Description,
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object", ["required"] = new JsonArray(Required),
                    ["properties"] = properties, ["additionalProperties"] = false
                }
            };
        }
    }

    private readonly Tool[] tools =
    [
        new("search_docs", "Find documentation sections by Japanese or English terms or API names.", "query", "limit", "maxTokens"),
        new("get_section", "Read one section or the introduction and table of contents.", "pathOrUrl", "anchor", "maxTokens"),
        new("get_api_symbol", "Look up a .NET or OpenAPI declaration and the guides that reference it.", "symbol"),
        .. host.CanCompile ? new Tool[] { new("verify_csharp_snippet", "Check C# code with Roslyn without running it.", "code") } : []
    ];

    internal async Task RunAsync(CancellationToken token)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        while (await input.ReadLineAsync(token) is { } line)
        {
            JsonElement? id = null;
            McpReply response;
            try
            {
                if (line.Length > 4 * 1024 * 1024)
                    throw new Fault(-32600, "Message too large.");
                using var message = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var request = message.RootElement;
                if (request.ValueKind != JsonValueKind.Object || Text(request, "jsonrpc") != "2.0" ||
                    Text(request, "method") is not { } method)
                    throw new Fault(-32600, "Expected a JSON-RPC 2.0 request.");
                if (!request.TryGetProperty("id", out var identifier))
                    continue;
                if (identifier.ValueKind != JsonValueKind.String &&
                    !(identifier.ValueKind == JsonValueKind.Number && identifier.TryGetInt64(out _)))
                    throw new Fault(-32600, "Expected a string or integer request ID.");
                id = identifier.Clone();
                if (request.TryGetProperty("params", out var parameters) && parameters.ValueKind != JsonValueKind.Object)
                    throw new Fault(-32602, "Expected a parameter object.");
                response = new(id, method switch
                {
                    "initialize" => Initialize(parameters),
                    "ping" => new JsonObject(),
                    "tools/list" => new JsonObject { ["tools"] = new JsonArray(tools.Select(t => (JsonNode)t.Definition()).ToArray()) },
                    "tools/call" => await CallAsync(parameters, token),
                    _ => throw new Fault(-32601, "Unknown method.")
                });
            }
            catch (JsonException)
            {
                response = new(id, Error: new(-32700, "Parse error."));
            }
            catch (Fault error)
            {
                response = new(id, Error: new(error.Code, error.Message));
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(response, McpJsonContext.Default.McpReply).AsMemory(), token);
        }
    }

    private JsonObject Initialize(JsonElement parameters)
    {
        protocol = Text(parameters, "protocolVersion") == Legacy ? Legacy : Version;
        return new JsonObject
        {
            ["protocolVersion"] = protocol,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = new JsonObject { ["name"] = "lithosharp", ["version"] = typeof(Program).Assembly.GetName().Version?.ToString(3) }
        };
    }

    private async Task<JsonObject> CallAsync(JsonElement parameters, CancellationToken token)
    {
        var name = Text(parameters, "name") ?? throw new Fault(-32602, "Expected a tool name.");
        var tool = tools.FirstOrDefault(t => t.Name == name) ?? throw new Fault(-32601, "Unknown or disabled tool.");
        if (!parameters.TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.Object ||
            string.IsNullOrWhiteSpace(Text(args, tool.Required)) ||
            args.EnumerateObject().Any(a => a.Name != tool.Required && !tool.Optional.Contains(a.Name)))
            throw new Fault(-32602, $"Invalid arguments for {name}. Expected {tool.Required}.");
        if (args.TryGetProperty("anchor", out var anchor) && anchor.ValueKind != JsonValueKind.String)
            throw new Fault(-32602, "Expected a string anchor.");
        var limit = Number("limit", 8, 20);
        var budget = Math.Min(host.MaxTokens, Number("maxTokens", host.MaxTokens, int.MaxValue));
        try
        {
            var value = await host.CallAsync(name, Text(args, tool.Required)!, Text(args, "anchor"), limit, budget, token);
            var reply = Content(JsonSerializer.Serialize(value, McpJsonContext.Default.JsonNode));
            if (protocol == Version)
                reply["structuredContent"] = value is JsonArray ? new JsonObject { ["results"] = value } : value;
            return reply;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var reply = Content(SiteCommands.Message(error));
            reply["isError"] = true;
            return reply;
        }

        int Number(string key, int fallback, int maximum)
        {
            if (!args.TryGetProperty(key, out var value))
                return fallback;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < 1 || number > maximum)
                throw new Fault(-32602, $"Expected {key} in the range 1..{maximum}.");
            return number;
        }
    }

    private static JsonObject Content(string text) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text })
    };

    private static string? Text(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed class Fault(int code, string message) : Exception(message)
    {
        internal int Code => code;
    }
}

internal sealed record McpReply([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
    JsonNode? Result = null, McpError? Error = null)
{
    [JsonPropertyName("jsonrpc")] public string Protocol => "2.0";
}

internal sealed record McpError(int Code, string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(McpReply))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(McpPage[]))]
[JsonSerializable(typeof(CompilerError[]))]
internal partial class McpJsonContext : JsonSerializerContext;
