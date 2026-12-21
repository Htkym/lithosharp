using System.Text.Json.Nodes;
using System.Text;

namespace LithoSharp;

internal static class Cards
{
    internal static string Path(string url) => "cards/" + AtomicPublisher.Hash(Encoding.UTF8.GetBytes(url))[..24] + ".svg";

    internal static byte[] Create(string site, string title)
    {
        var text = new StringBuilder();
        var (size, rows) = CardLayout.Lines(title);
        for (var row = 0; row < rows.Length; row++)
            text.Append($"<tspan x=\"78\" y=\"{242 + row * 92}\">{Html.Encode(rows[row])}</tspan>");
        return Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630" viewBox="0 0 1200 630">
            <title>{Html.Encode(title)}</title><rect width="1200" height="630" fill="#141e30"/>
            <path stroke="#53d3bb" stroke-width="14" d="M78 80H1122"/>
            <g font-family="system-ui,sans-serif" fill="white">
            <text font-size="{size}" font-weight="700">{text}</text>
            <text x="78" y="552" fill="#91e4d6" font-size="34">{Html.Encode(site)}</text></g></svg>
            """.ReplaceLineEndings("\n"));
    }

    internal static async Task RasterizeAsync(string font, string format, string site, Dictionary<string, string> titles,
        Dictionary<string, byte[]> artifacts, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("lithosharp-cards-");
        try
        {
            var cards = new JsonArray();
            var paths = titles.ToDictionary(kv => System.IO.Path.ChangeExtension(kv.Key, format), kv => kv.Value);
            foreach (var (path, title) in paths)
                cards.Add((JsonNode)new JsonObject
                {
                    ["site"] = site,
                    ["title"] = title,
                    ["path"] = System.IO.Path.Combine(folder.FullName, path)
                });
            var request = new JsonObject { ["font"] = font, ["format"] = format, ["cards"] = cards };
            var (_, exit, error) = await CompilerBridge.RunAsync(folder.FullName, "cards", "Cards", request.ToJsonString(), token);
            if (exit != 0)
                throw new InvalidDataException(error);
            foreach (var path in paths.Keys)
                artifacts.Add(path, await File.ReadAllBytesAsync(System.IO.Path.Combine(folder.FullName, path), token));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
