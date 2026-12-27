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
        var url = MirrorUrl(site, MirrorPath(site, article));
        return link.With(("rel", "alternate"), ("type", "text/markdown"), ("href", url)).ToHtml() + index;
    }

    private static string MirrorPath(DocsSite site, string article)
    {
        var path = Path.ChangeExtension(article, ".md");
        return site.Okf && (path.StartsWith("knowledge/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("mirrors/", StringComparison.OrdinalIgnoreCase)) ? "mirrors/" + path : path;
    }

    private static string MirrorUrl(DocsSite config, string mirror) =>
        new Uri(config.BaseUri, string.Join('/', mirror.Split('/').Select(Uri.EscapeDataString))).AbsoluteUri;

    internal static void Write(DocsSite config, RouteGraph routes, Article[] articles, Dictionary<string, byte[]> files)
    {
        if (config.Okf)
            WriteBundle(config, routes, articles, files);
        if (!config.AgentReady)
            return;
        var index = new StringBuilder("# ").Append(AgentReadyLlmsFormatting.Heading(config.Site.Title)).Append("\n\n");
        var metadata = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(metadata, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartArray();
        foreach (var article in articles)
        {
            var page = article.Source;
            var facts = article.Facts;
            var mirror = MirrorPath(config, routes[page].RelativeOutputPath);
            var bytes = facts.MarkdownUtf8;
            var url = MirrorUrl(config, mirror);
            files.Add(mirror, bytes);
            index.Append(AgentReadyLlmsFormatting.Entry(new(url, url, page.Title, page.Description)));
            writer.WriteStartObject();
            writer.WriteString("url", url);
            writer.WriteString("title", page.Title);
            writer.WriteString("sourcePath", page.Path);
            writer.WriteString("mirror", mirror);
            writer.WriteString("publicUrl", new Uri(config.BaseUri, routes[page].PublicPath).AbsoluteUri);
            if (page.ApiSymbols is not null)
            {
                writer.WriteStartObject("apiSymbols");
                foreach (var (id, anchor) in page.ApiSymbols.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    writer.WriteString(id, anchor);
                writer.WriteEndObject();
            }
            if (page.ApiParameters is not null)
            {
                writer.WriteStartObject("apiParameters");
                foreach (var (anchor, parameters) in page.ApiParameters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WriteStartArray(anchor);
                    foreach (var parameter in parameters)
                        writer.WriteStringValue(parameter);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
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

    private static void WriteBundle(DocsSite site, RouteGraph routes, Article[] articles, Dictionary<string, byte[]> files)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index.md", "log.md" };
        foreach (var file in files.Keys)
            if (file.StartsWith("knowledge/", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                reserved.Add(Path.ChangeExtension(file["knowledge/".Length..], ".md"));
        var pages = new Dictionary<string, (Article Article, string Path, Uri Url)>(StringComparer.Ordinal);
        foreach (var article in articles)
        {
            var page = article.Source;
            if (page.ApiSymbols is not null)
                continue;
            var path = Path.ChangeExtension(page.Path, ".md");
            if (path != "index.md")
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var prefix = path[..^(name.Length + 3)];
                var stem = name.ToLowerInvariant() switch
                {
                    "index" => "overview",
                    "log" => "log-article",
                    _ => name
                };
                path = prefix + stem + ".md";
                for (var i = 2; !reserved.Add(path); i++)
                    path = $"{prefix}{stem}-{i}.md";
            }
            pages.Add(new Uri(site.BaseUri, routes[page].PublicPath).AbsoluteUri, (article, path, new Uri(MirrorUrl(site, path))));
        }

        var home = "---\nokf_version: \"0.3\"\n---\n# " + site.Site.Title + "\n";
        var concepts = new StringBuilder();
        foreach (var (article, path, source) in pages.Values)
        {
            var page = article.Source;
            var body = Encoding.UTF8.GetString(article.Facts.MarkdownUtf8);
            var output = new StringBuilder();
            var root = path == "index.md";
            output.Append(root ? "---\nokf_version: \"0.3\"\n" : "---\ntype: Reference\n");
            output.Append("title: \"").Append(JsonEncodedText.Encode(page.Title)).Append("\"\n");
            if (page.Description.Length != 0)
                output.Append("description: \"").Append(JsonEncodedText.Encode(page.Description)).Append("\"\n");
            if (page.Symbols.Length != 0)
            {
                output.Append("sharpdeps:\n  symbols:\n");
                foreach (var symbol in page.Symbols)
                    output.Append("    - \"").Append(JsonEncodedText.Encode(symbol)).Append("\"\n");
            }
            output.Append("---\n");
            var offset = 0;
            foreach (var link in article.Facts.Destinations ?? [])
            {
                var href = body.Substring(link.Start, link.Length);
                if (!Uri.TryCreate(href, UriKind.Absolute, out var url) ||
                    !pages.TryGetValue(url.GetLeftPart(UriPartial.Path), out var target))
                    continue;
                var fragment = url.Fragment;
                if (fragment.Length > 1)
                {
                    var id = Uri.UnescapeDataString(fragment[1..]);
                    if (target.Article.Facts.MarkdownAnchors?.GetValueOrDefault(id) is not { } slug)
                        continue;
                    fragment = "#" + Uri.EscapeDataString(slug);
                }
                var relative = source.MakeRelativeUri(target.Url).OriginalString;
                if (relative.Length == 0 && fragment.Length == 0)
                    relative = source.Segments[^1];
                output.Append(body, offset, link.Start - offset);
                output.Append(relative).Append(url.Query).Append(fragment);
                offset = link.Start + link.Length;
            }
            output.Append(body, offset, body.Length - offset);
            if (root)
            {
                home = output.ToString();
                continue;
            }
            files.Add("knowledge/" + path, Encoding.UTF8.GetBytes(output.ToString()));
            var targetPath = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
            concepts.Append("- [").Append(AgentReadyLlmsFormatting.Heading(page.Title)).Append("](").Append(targetPath).Append(")\n");
        }
        files.Add("knowledge/index.md", Encoding.UTF8.GetBytes(home + "\n" + concepts));
    }
}
