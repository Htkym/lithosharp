using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LithoSharp.Tool;

internal sealed partial class McpProtocol
{
    private static class Skill
    {
        private const string Name = "lithosharp-query";
        private const string Root = "skill://" + Name;
        private const string Entry = Root + "/SKILL.md";
        private const string References = Root + "/references";
        private sealed record File(string Uri, string Text, int Size, string Digest);

        private static readonly File[] Files = typeof(McpProtocol).Assembly.GetManifestResourceNames()
            .Where(uri => uri.StartsWith(Root + "/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Select(uri =>
            {
                using var resource = typeof(McpProtocol).Assembly.GetManifestResourceStream(uri)!;
                var bytes = new byte[resource.Length];
                resource.ReadExactly(bytes);
                return new File(uri, new UTF8Encoding(false, true).GetString(bytes), bytes.Length, "sha256:" + AtomicPublisher.Hash(bytes));
            }).ToArray();

        private static readonly string Description = Files.Single(file => file.Uri == Entry).Text
            .Split('\n').Single(line => line.StartsWith("description: ", StringComparison.Ordinal))["description: ".Length..].TrimEnd('\r');

        internal static JsonObject Read(string method, JsonElement parameters)
        {
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("cursor", out _))
                throw new Fault(-32602, "This listing has no further pages.");
            var uri = Text(parameters, "uri");
            return method switch
            {
                "skills/list" => new() { ["skills"] = new JsonArray(Manifest()) },
                "skills/get" when uri == Entry => new() { ["skill"] = Manifest() },
                "resources/list" => Resources(null),
                "resources/templates/list" => new() { ["resourceTemplates"] = new JsonArray() },
                "resources/directory/read" when uri is Root or References => Resources(uri),
                "resources/read" when Files.FirstOrDefault(file => file.Uri == uri) is { } file => new()
                {
                    ["contents"] = new JsonArray(new JsonObject
                    {
                        ["uri"] = file.Uri,
                        ["mimeType"] = "text/markdown",
                        ["text"] = file.Text
                    })
                },
                _ => throw new Fault(-32602, "Expected a published LithoSharp skill URI for this method.")
            };
        }

        private static JsonObject Manifest() => new()
        {
            ["uri"] = Entry,
            ["frontmatter"] = new JsonObject { ["name"] = Name, ["description"] = Description },
            ["resources"] = new JsonArray(Files.Select(file => (JsonNode)new JsonObject
            {
                ["uri"] = file.Uri,
                ["size"] = file.Size,
                ["digest"] = file.Digest
            }).ToArray())
        };

        private static JsonObject Resources(string? directory)
        {
            var resources = new JsonArray();
            foreach (var file in Files)
            {
                var slash = file.Uri.LastIndexOf('/');
                if (directory is not null && file.Uri[..slash] != directory)
                    continue;
                resources.Add((JsonNode)new JsonObject
                {
                    ["uri"] = file.Uri,
                    ["name"] = file.Uri[(slash + 1)..],
                    ["size"] = file.Size,
                    ["mimeType"] = "text/markdown"
                });
            }
            if (directory == Root)
                resources.Add((JsonNode)new JsonObject
                {
                    ["uri"] = References,
                    ["name"] = "references",
                    ["mimeType"] = "inode/directory"
                });
            return new() { ["resources"] = resources };
        }
    }
}
