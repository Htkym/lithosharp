using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LithoSharp.AgentReady;

namespace LithoSharp;

internal static class KnowledgeIndex
{
    internal static string Discovery(DocsSite site, string? article)
    {
        if (!site.AgentReady)
            return "";
        var link = new HtmlNode("link");
        var index = link.With(("rel", "describedby"), ("href", new Uri(site.BaseUri, "llms.txt").AbsoluteUri)).ToHtml();
        if (article is null)
            return index;
        var url = MirrorUrl(site, Path.ChangeExtension(article, ".md"));
        return link.With(("rel", "alternate"), ("type", "text/markdown"), ("href", url)).ToHtml() + index;
    }

    private static string MirrorUrl(DocsSite config, string mirror) =>
        new Uri(config.BaseUri, string.Join('/', mirror.Split('/').Select(Uri.EscapeDataString))).AbsoluteUri;

    internal static void Write(DocsSite config, RouteGraph routes, Article[] articles, Dictionary<string, byte[]> files)
    {
        var index = new StringBuilder("# ").Append(AgentReadyLlmsFormatting.Heading(config.Site.Title)).Append("\n\n");
        byte[]? home = null;
        var metadata = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(metadata, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartArray();
        foreach (var article in articles)
        {
            var page = article.Source;
            var facts = article.Facts;
            var mirror = Path.ChangeExtension(routes[page].RelativeOutputPath, ".md");
            var bytes = facts.MarkdownUtf8;
            if (config.Okf && mirror == "index.md")
                home = bytes;
            else if (config.Okf)
            {
                var header = Encoding.UTF8.GetBytes("---\ntype: Reference\ntitle: \"" + JsonEncodedText.Encode(page.Title) + "\"\n---\n");
                files.Add("knowledge/" + mirror, [.. header, .. bytes]);
            }
            if (!config.AgentReady)
                continue;
            var url = MirrorUrl(config, mirror);
            files.Add(mirror, bytes);
            index.Append(AgentReadyLlmsFormatting.Entry(new(url, url, page.Title, page.Description)));
            writer.WriteStartObject();
            writer.WriteString("url", url);
            writer.WriteString("title", page.Title);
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
        {
            home ??= Encoding.UTF8.GetBytes("# " + config.Site.Title + "\n");
            files.Add("knowledge/index.md", [.. "---\nokf_version: \"0.2\"\n---\n"u8, .. home]);
        }
        if (config.AgentReady)
        {
            files.Add("llms.txt", Encoding.UTF8.GetBytes(index.ToString()));
            var combined = new byte[articles.Sum(article => article.Facts.MarkdownUtf8.Length + 1)];
            var offset = 0;
            foreach (var article in articles)
            {
                var bytes = article.Facts.MarkdownUtf8;
                bytes.CopyTo(combined, offset);
                offset += bytes.Length;
                combined[offset++] = (byte)'\n';
            }
            files.Add("llms-full.txt", combined);
            files.Add("llms-index.json", metadata.WrittenSpan.ToArray());
        }
    }
}
