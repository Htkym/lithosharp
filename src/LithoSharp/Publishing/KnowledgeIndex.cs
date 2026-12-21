using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LithoSharp;

internal static class KnowledgeIndex
{
    internal static void Write(DocsSite config, RouteGraph routes, Article[] articles, Dictionary<string, byte[]> files)
    {
        var index = new StringBuilder("# ").Append(config.Site.Title).Append("\n\n");
        var full = new StringBuilder();
        var metadata = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(metadata, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartArray();
        foreach (var article in articles)
        {
            var page = article.Source;
            var facts = article.Facts;
            var mirror = Path.ChangeExtension(routes[page].RelativeOutputPath, ".md");
            var url = new Uri(config.BaseUri, mirror).AbsoluteUri;
            var text = facts.Markdown;
            var bytes = Encoding.UTF8.GetBytes(text);
            if (config.Okf)
            {
                var okf = "---\ntype: Reference\ntitle: \"" + JsonEncodedText.Encode(page.Title) + "\"\n---\n" + text;
                files.Add("knowledge/" + mirror, Encoding.UTF8.GetBytes(okf));
            }
            if (!config.AgentReady)
                continue;
            files.Add(mirror, bytes);
            index.Append("- [").Append(page.Title).Append("](").Append(url).Append(")\n");
            full.Append(text).Append('\n');
            writer.WriteStartObject();
            writer.WriteString("url", url);
            writer.WriteNumber("bytes", bytes.Length);
            writer.WriteNumber("estimatedTokens", (bytes.Length + 2) / 3);
            writer.WriteStartArray("headings");
            foreach (var heading in facts.Toc)
            {
                writer.WriteStartObject();
                writer.WriteNumber("level", heading.Level);
                writer.WriteString("id", heading.Id);
                writer.WriteString("text", heading.Text);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("symbols");
            foreach (var symbol in page.Symbols.Concat(facts.Related.Keys).Concat(page.ApiSymbols?.Keys.AsEnumerable() ?? [])
                         .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                writer.WriteStringValue(symbol);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
        if (config.Okf)
            files.Add("knowledge/index.md", Encoding.UTF8.GetBytes("---\nokf_version: \"0.2\"\n---\n# " + config.Site.Title + "\n"));
        if (config.AgentReady)
        {
            files.Add("llms.txt", Encoding.UTF8.GetBytes(index.ToString()));
            files.Add("llms-full.txt", Encoding.UTF8.GetBytes(full.ToString()));
            files.Add("llms-index.json", metadata.WrittenSpan.ToArray());
        }
    }
}
