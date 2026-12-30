using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Build;
using LithoSharp.Searching;

namespace LithoSharp.Tool;

internal sealed class McpHost(string root, string? project, IProjectSite? factory, SiteBuild? build,
    CompilerSession? compiler, bool canCompile, int maxTokens)
{
    private McpCatalog? catalog;
    internal bool CanCompile => canCompile;
    internal int MaxTokens => maxTokens;

    internal static async Task<int> RunAsync(CommandOptions options, CancellationToken token, IProjectSite? factory = null)
    {
        if (!int.TryParse(options.Value("max-tokens") ?? "4000", out var budget) || budget < 1)
            throw new CliUsageException("--max-tokens requires a positive integer.");
        var target = Path.GetFullPath(options.Project ?? ".");
        var root = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
        var project = Directory.Exists(target) ? Path.Combine(root, "lithosharp.json") : target;
        if (Directory.Exists(target) && File.Exists(Path.Combine(root, "llms-index.json")) &&
            (File.Exists(Path.Combine(root, "search-index.json")) || !File.Exists(project)))
            project = null;
        else if (!File.Exists(project) || factory is null && !string.Equals(Path.GetFileName(project), "lithosharp.json", StringComparison.OrdinalIgnoreCase))
            throw new CliUsageException("Specify a LithoSharp project or a built directory containing llms-index.json.");
        var compile = project is not null && options.Has("allow-compile") &&
            File.Exists(Path.Combine(CompilerBridge.CompanionRoot, "compiler", "LithoSharp.Compiler.dll"));
        await using var compiler = project is null ? null : new CompilerSession();
        await using var renderer = project is null ? null : new Mdx.MdxRenderer();
        var build = project is null ? null : new SiteBuild(preview: true, mdx: renderer) { Compiler = compiler };
        var host = new McpHost(root, project, factory, build, compiler, compile, budget);
        await new McpProtocol(host).RunAsync(token);
        return 0;
    }

    internal async Task<JsonNode> CallAsync(string name, string value, string? anchor, int limit, int budget, CancellationToken token)
    {
        if (name == "verify_csharp_snippet" && CanCompile)
        {
            string[] projects;
            if (factory is null)
            {
                await using var config = File.OpenRead(project!);
                var site = await JsonSerializer.DeserializeAsync(config, SiteJson.Default.DocsSite, token)
                    ?? throw new InvalidDataException("Invalid site configuration.");
                site.Validate();
                projects = site.Api.Projects;
            }
            else
                projects = [project!];
            var result = await compiler!.CompileAsync(new(root, projects, [new("snippet.cs", 1, 1, value, null, null)]), token);
            return new JsonObject
            {
                ["compiles"] = result.Errors.Length == 0,
                ["diagnostics"] = JsonSerializer.SerializeToNode(result.Errors, McpJsonContext.Default.CompilerErrorArray)
            };
        }
        if (project is null)
            catalog ??= new McpCatalog(root, null);
        else
        {
            using var redirect = factory is not null ? new FactoryOutput() : null;
            var site = factory is null ? null : await factory.CreateAsync(false, token);
            var output = await build!.RunAsync(new(project, Definition: site), token);
            if (!output.Cached || catalog is null)
                catalog = new McpCatalog(root, output.Preview);
        }
        return name switch
        {
            "search_docs" => catalog.Search(value, limit, budget),
            "get_section" => catalog.Section(value, anchor, budget),
            "get_api_symbol" => catalog.Symbol(value),
            _ => throw new InvalidDataException("Unknown or disabled tool.")
        };
    }
}

internal sealed record McpPage(string Url, string Title, string[] Symbols, McpHeading[] Headings,
    string? SourcePath, string? PublicUrl, string? Mirror, Dictionary<string, string>? ApiSymbols,
    Dictionary<string, string[]>? ApiParameters);
internal sealed record McpHeading(string Id, string Text, int Level);

internal sealed class McpCatalog
{
    private readonly string root;
    private readonly IReadOnlyDictionary<string, byte[]>? preview;
    private readonly McpPage[] pages;
    private readonly Dictionary<string, McpPage> paths = new(StringComparer.Ordinal);
    private readonly JsonElement search;
    private readonly Dictionary<int, JsonElement> postingsByBucket = [];
    private readonly Dictionary<int, JsonElement> entriesByGroup = [];
    private readonly Dictionary<string, string> mirrors = new(StringComparer.Ordinal);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal McpCatalog(string root, IReadOnlyDictionary<string, byte[]>? preview)
    {
        this.root = root;
        this.preview = preview;
        var metadata = JsonSerializer.Deserialize(Read("llms-index.json"), McpJsonContext.Default.McpPageArray)
            ?? throw new InvalidDataException("Expected an Agent Ready page index.");
        using var index = JsonDocument.Parse(Read("search-index.json"));
        search = index.RootElement.Clone();
        pages = new McpPage[metadata.Length];
        for (var i = 0; i < metadata.Length; i++)
        {
            var entry = metadata[i];
            var uri = new Uri(entry.Url);
            var mirror = entry.Mirror ?? Mirror(uri);
            var url = entry.PublicUrl ?? new UriBuilder(uri) { Path = Path.ChangeExtension(uri.AbsolutePath, ".html") }.Uri.AbsoluteUri;
            var page = entry with
            {
                SourcePath = entry.SourcePath ?? mirror,
                PublicUrl = url,
                Mirror = mirror,
                ApiSymbols = entry.SourcePath is null ? LegacySymbols(entry, mirror) : entry.ApiSymbols
            };
            pages[i] = page;
            paths.TryAdd(url, page);
            paths.TryAdd(entry.Url, page);
            paths.TryAdd(new Uri(url).AbsolutePath, page);
            paths.TryAdd(uri.AbsolutePath, page);
            paths.TryAdd(page.SourcePath, page);
            paths.TryAdd(mirror, page);
            if (url.EndsWith("/index.html", StringComparison.Ordinal))
                paths.TryAdd(new Uri(url).AbsolutePath[..^"index.html".Length], page);
        }
    }

    private static Dictionary<string, string>? LegacySymbols(McpPage entry, string mirror)
    {
        if (!mirror.StartsWith("api/", StringComparison.Ordinal) && !entry.Headings.Any(h => h.Id.StartsWith("signature-", StringComparison.Ordinal)))
            return null;
        return entry.Symbols.ToDictionary(s => s, s =>
        {
            var anchor = "signature-" + AtomicPublisher.Hash(Encoding.UTF8.GetBytes(s))[..16];
            return entry.Headings.Any(h => h.Id == anchor) ? anchor : "";
        }, StringComparer.Ordinal);
    }

    private string Mirror(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        while (path.Length > 0)
        {
            RouteGraph.ValidatePath(path);
            if (preview?.ContainsKey(path) ?? File.Exists(Path.Combine(root, path)))
                return path;
            var separator = path.IndexOf('/');
            if (separator < 0)
                break;
            path = path[(separator + 1)..];
        }
        throw new InvalidDataException($"Missing Markdown mirror for '{uri}'.");
    }

    private byte[] Read(string path)
    {
        if (preview is not null)
            return preview.TryGetValue(path, out var bytes) ? bytes : throw new InvalidDataException($"Missing '{path}'. Enable agentReady.");
        RouteGraph.ValidatePath(path);
        using var file = BuildInputFingerprint.OpenVerifiedContainedRead(root, Path.GetFullPath(path, root));
        var data = GC.AllocateUninitializedArray<byte>(checked((int)file.Length));
        file.ReadExactly(data);
        return data;
    }

    private JsonElement Chunk(string path)
    {
        using var bytes = new MemoryStream(Read(path));
        using var gzip = new GZipStream(bytes, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gzip);
        return doc.RootElement.Clone();
    }

    private static IEnumerable<int> Entries(JsonElement posting)
    {
        if (posting.ValueKind == JsonValueKind.Array)
        {
            var match = 0;
            foreach (var delta in posting.EnumerateArray())
                yield return match = checked(match + delta.GetInt32());
        }
        else
        {
            var bytes = posting.GetBytesFromBase64();
            for (var i = 0; i < bytes.Length; i++)
                for (var shift = 0; shift < 8; shift += 2)
                {
                    var weight = bytes[i] >> shift & 3;
                    if (weight != 0)
                        yield return i * 16 + shift * 2 + weight;
                }
        }
    }

    private IEnumerable<JsonElement> Matches(string query)
    {
        var terms = SearchSession.QueryTerms(query);
        if (terms.Length is 0 or > 64)
            yield break;
        var buckets = search.TryGetProperty("buckets", out var encoded) ? encoded.GetBytesFromBase64() : null;
        Dictionary<int, int>? scores = null;
        foreach (var term in terms)
        {
            JsonElement postings;
            if (buckets is null)
                postings = search.GetProperty("terms");
            else
            {
                var index = SearchSession.Bucket(term, buckets.Length * 8);
                if ((buckets[index >> 3] & (1 << (index & 7))) == 0)
                    yield break;
                if (!postingsByBucket.TryGetValue(index, out postings))
                    postingsByBucket[index] = postings = Chunk($"search/i{index}.bin");
            }
            if (!postings.TryGetProperty(term, out var posting))
                yield break;
            var next = new Dictionary<int, int>();
            foreach (var match in Entries(posting))
            {
                var id = match >> 2;
                if (scores is null || scores.ContainsKey(id))
                    next[id] = (scores?.GetValueOrDefault(id) ?? 0) + (match & 3);
            }
            if (next.Count == 0)
                yield break;
            scores = next;
        }
        var group = buckets is null ? 0 : search.GetProperty("group").GetInt32();
        foreach (var (id, _) in scores!.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key))
        {
            if (buckets is null)
                yield return search.GetProperty("entries")[id];
            else
            {
                var index = id / group;
                if (!entriesByGroup.TryGetValue(index, out var entries))
                    entriesByGroup[index] = entries = Chunk($"search/s{index}.bin");
                yield return entries[id % group];
            }
        }
    }

    internal JsonArray Search(string query, int limit, int budget)
    {
        var results = new JsonArray();
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in pages.Where(p => p.Symbols.Any(symbol => symbol.Equals(query, StringComparison.OrdinalIgnoreCase)))
                     .OrderByDescending(p => p.ApiSymbols is not null))
        {
            var anchor = page.ApiSymbols?.GetValueOrDefault(query) ?? "";
            if (!Add(page, page.Headings.FirstOrDefault(h => h.Id == anchor)?.Text ?? page.Title, anchor, page.Title))
                return results;
        }
        foreach (var hit in Matches(query))
        {
            var address = hit[0].GetString()!.Split('#', 2);
            if (paths.TryGetValue(address[0], out var page) &&
                !Add(page, hit[2].GetString()!, address.Length == 2 ? address[1] : "", hit[3].GetString()!))
                break;
        }
        return results;

        bool Add(McpPage page, string heading, string anchor, string excerpt)
        {
            var url = page.PublicUrl + (anchor.Length == 0 ? "" : "#" + anchor);
            if (!urls.Add(url))
                return true;
            var item = new JsonObject
            {
                ["url"] = url,
                ["sourcePath"] = page.SourcePath,
                ["title"] = page.Title,
                ["heading"] = heading,
                ["anchor"] = anchor,
                ["excerpt"] = excerpt,
                ["symbols"] = Strings(page.Symbols)
            };
            var cost = (JsonSerializer.SerializeToUtf8Bytes(item, McpJsonContext.Default.JsonNode).Length + 32) / 3;
            if (cost > budget)
                return false;
            budget -= cost;
            item["estimatedTokens"] = cost;
            results.Add((JsonNode)item);
            return results.Count < limit;
        }
    }

    internal JsonObject Section(string path, string? anchor, int budget)
    {
        var parts = path.Split('#', 2);
        if (!paths.TryGetValue(parts[0], out var page) && !paths.TryGetValue("/" + parts[0].TrimStart('/'), out page))
            throw new InvalidDataException("The requested document is not in the site index.");
        anchor = Uri.UnescapeDataString((anchor ?? parts.ElementAtOrDefault(1) ?? "").TrimStart('#'));
        var article = Load(page);
        var (start, end) = SectionBounds(page, article, anchor, overview: anchor.Length == 0);
        var markdown = article.Body[start..end].Trim();
        var headings = new JsonArray();
        var bytes = (int)Math.Min((long)budget * 3, int.MaxValue);
        var text = TrimUtf8(markdown, bytes);
        var size = Encoding.UTF8.GetByteCount(text);
        if (anchor.Length == 0)
            foreach (var heading in page.Headings)
            {
                var item = new JsonObject { ["id"] = heading.Id, ["text"] = heading.Text, ["level"] = heading.Level };
                var cost = JsonSerializer.SerializeToUtf8Bytes(item, McpJsonContext.Default.JsonNode).Length + 1;
                if (cost > bytes - size)
                    break;
                size += cost;
                headings.Add((JsonNode)item);
            }
        return new JsonObject
        {
            ["url"] = page.PublicUrl,
            ["sourcePath"] = page.SourcePath,
            ["title"] = page.Title,
            ["anchor"] = anchor,
            ["markdown"] = text,
            ["headings"] = headings,
            ["estimatedTokens"] = (size + 2) / 3
        };
    }

    private static string TrimUtf8(string text, int bytes)
    {
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            bytes -= rune.Utf8SequenceLength;
            if (bytes < 0)
                break;
            length += rune.Utf16SequenceLength;
        }
        return text[..length];
    }

    private string Markdown(McpPage page)
    {
        var mirror = page.Mirror!;
        if (!mirror.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid Markdown mirror.");
        if (!mirrors.TryGetValue(mirror, out var markdown))
            mirrors.Add(mirror, markdown = StrictUtf8.GetString(Read(mirror)));
        return markdown;
    }

    private GuidePage Load(McpPage page) => ContentLoader.Load(page.Mirror!, Markdown(page), default)
        ?? throw new InvalidDataException("Missing Markdown body.");

    private static (int Start, int End) SectionBounds(McpPage page, GuidePage article, string anchor, bool overview)
    {
        if (!overview && anchor.Length == 0)
            return (0, article.Body.Length);
        var start = overview ? 0 : -1;
        var level = overview ? 6 : 0;
        var index = 0;
        foreach (var (node, heading) in article.Headings)
        {
            if (overview && heading.Level == 1)
                continue;
            if (start >= 0 && (overview || node.Span.Start > start) && heading.Level <= level)
                return (start, node.Span.Start);
            var id = heading.Level is 2 or 3 && index < page.Headings.Length ? page.Headings[index++].Id : heading.Id;
            if (id == anchor || heading.Level == 1 && anchor == "page-title")
            {
                start = node.Span.Start;
                level = heading.Level;
            }
        }
        if (start < 0)
            throw new InvalidDataException($"No heading named '{anchor}' in '{page.Title}'.");
        return (start, article.Body.Length);
    }

    internal JsonObject Symbol(string symbol)
    {
        var definitions = pages.Where(p => p.ApiSymbols is { Count: > 0 });
        var candidates = definitions.Where(p => p.ApiSymbols!.ContainsKey(symbol)).ToArray();
        if (candidates.Length == 0)
            candidates = definitions.Where(p => p.ApiSymbols!.Keys.Any(key =>
                key.StartsWith("T:", StringComparison.Ordinal) && key[2..].Split('.').Last().Split((char)96)[0] == symbol)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidDataException("Unknown API symbol.");
        if (candidates.Length > 1)
            throw Ambiguous(candidates.SelectMany(p => p.ApiSymbols!.Keys.Where(k => k.StartsWith("T:", StringComparison.Ordinal))));
        var page = candidates[0];
        var names = page.ApiSymbols!;
        var id = names.ContainsKey(symbol) && symbol.Length > 1 && symbol[1] == ':' ? symbol :
            names.Keys.FirstOrDefault(k => k.StartsWith("T:", StringComparison.Ordinal)) ??
            names.Keys.FirstOrDefault(k => k.Length > 1 && k[1] == ':' && names[k] == names.GetValueOrDefault(symbol)) ?? symbol;
        var anchor = names.GetValueOrDefault(id) ?? "";
        if (anchor.Length == 0 && !id.StartsWith("O:", StringComparison.Ordinal) && !id.StartsWith("S:", StringComparison.Ordinal))
        {
            var declarations = names.Where(p => p.Key.Length > 1 && p.Key[1] == ':' && p.Value.Length > 0)
                .DistinctBy(p => p.Value).ToArray();
            if (declarations.Length > 1)
                throw Ambiguous(declarations.Select(p => p.Key));
            if (declarations.Length == 1)
                (id, anchor) = declarations[0];
        }
        var parameters = new JsonArray();
        if (page.ApiParameters?.GetValueOrDefault(anchor) is { } arguments)
            foreach (var name in arguments)
                parameters.Add((JsonNode)new JsonObject { ["name"] = name, ["description"] = "" });
        var description = new StringBuilder();
        var signature = id.Length > 1 && id[1] == ':' ? id[2..] : id;
        var openApi = id.StartsWith("O:", StringComparison.Ordinal) || id.StartsWith("S:", StringComparison.Ordinal);
        string markdown;
        string? requestBody = null, responses = null, properties = null;
        if (openApi)
        {
            markdown = Markdown(page).ReplaceLineEndings("\n").Trim();
            if (id.StartsWith("O:", StringComparison.Ordinal))
            {
                responses = Extract(ref markdown, "\n## Responses\n");
                requestBody = Extract(ref markdown, "\n## Request body\n");
            }
            else
            {
                var lines = markdown.AsSpan().EnumerateLines();
                foreach (var line in lines)
                    if (line.StartsWith("`") && (line.EndsWith(" (required)") || line.EndsWith(" (optional)")))
                    {
                        properties = Extract(ref markdown, "\n" + line.ToString());
                        break;
                    }
            }
        }
        else
        {
            var article = Load(page);
            var (start, finish) = SectionBounds(page, article, anchor, overview: false);
            if (article.Blocks.OfType<Syntamark.MarkdownCodeNode>().FirstOrDefault(c => c.Span.Start >= start && c.Span.End <= finish) is { } code)
            {
                signature = code.Text.TrimEnd();
                start = code.Span.End;
            }
            markdown = article.Body[start..finish];
        }
        var inParameters = false;
        foreach (var line in markdown.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
                continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (line != "## Parameters")
                    break;
                inParameters = true;
                continue;
            }
            var end = line[0] == 96 ? line.IndexOf((char)96, 1) : -1;
            if (end > 1 && (inParameters && (!openApi || line[(end + 1)..].Contains(", ", StringComparison.Ordinal))
                || line[(end + 1)..].StartsWith(" — ", StringComparison.Ordinal)))
            {
                var name = line[1..end];
                var text = line[(end + 1)..].TrimStart(' ', '—');
                if (!openApi && parameters.FirstOrDefault(p => p!["name"]!.GetValue<string>() == name) is { } known)
                    known["description"] = text;
                else
                    parameters.Add((JsonNode)new JsonObject { ["name"] = name, ["description"] = text });
            }
            else if (inParameters && parameters.Count > 0)
                parameters[^1]!["description"] = parameters[^1]!["description"]!.GetValue<string>() + "\n" + line;
            else if (!openApi || line.Trim((char)96) != id && line.Trim((char)96) != signature)
                description.AppendLine(line);
        }
        var guides = new JsonArray();
        foreach (var related in pages.Where(p => p.ApiSymbols is not { Count: > 0 } &&
                     p.Symbols.Any(key => names.TryGetValue(key, out var target) && (target.Length == 0 || target == anchor))))
            guides.Add((JsonNode)new JsonObject { ["url"] = related.PublicUrl, ["sourcePath"] = related.SourcePath, ["title"] = related.Title });
        var result = new JsonObject
        {
            ["symbol"] = id,
            ["url"] = page.PublicUrl + (anchor.Length > 0 ? "#" + anchor : ""),
            ["signature"] = signature,
            ["description"] = description.ToString().Trim(),
            ["parameters"] = parameters,
            ["guides"] = guides
        };
        if (requestBody is not null)
            result["requestBody"] = requestBody;
        if (responses is not null)
            result["responses"] = responses;
        if (properties is not null)
            result["properties"] = properties;
        return result;

        static InvalidDataException Ambiguous(IEnumerable<string> ids) =>
            new("Ambiguous API symbol. Use one of these documentation IDs: " + string.Join(", ", ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));

        static string? Extract(ref string text, string marker)
        {
            var index = text.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0)
                return null;
            var section = text[(index + 1)..];
            text = text[..index].TrimEnd();
            return section;
        }
    }

    private static JsonArray Strings(string[] values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
}
