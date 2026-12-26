using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Documentation;
using LithoSharp.Routing;

namespace LithoSharp.Mdx;

public sealed class MdxRenderer(string? workerDirectory = null, string nodeExecutable = "node") : IBatchMarkdownRenderer
{
    private readonly MdxWorker worker = new(new MdxOptions(".", workerDirectory) { NodeExecutable = nodeExecutable }, render: true);
    private readonly Dictionary<string, string> inputs = new(StringComparer.Ordinal);
    private string basePath = "/";
    private IReadOnlyDictionary<string, NavigationEntry> routes = new Dictionary<string, NavigationEntry>();
    private Dictionary<string, byte[]> assets = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, byte[]> Assets => assets;
    IReadOnlyDictionary<string, string> IBatchMarkdownRenderer.Inputs => inputs;
    internal int WorkerStarts => worker.Starts;
    internal int WorkerRequests { get; private set; }
    internal Action<JsonElement, double>? ObserveWorker { get; init; }

    public void Configure(string basePath, IReadOnlyDictionary<string, NavigationEntry> routes)
    {
        this.basePath = basePath.TrimEnd('/') + "/";
        this.routes = routes;
        assets = new(StringComparer.Ordinal);
        inputs.Clear();
    }

    public async Task<HtmlNode> RenderAsync(string root, string path, string body, CancellationToken token)
    {
        var pages = await RenderManyAsync(root, new Dictionary<string, string> { [path] = body }, token).ConfigureAwait(false);
        return pages[path];
    }

    Task<IReadOnlyDictionary<string, HtmlNode>> IBatchMarkdownRenderer.RenderBatchAsync(
        string root, IReadOnlyDictionary<string, string> pages, CancellationToken token) =>
        RenderManyAsync(root, pages, token);

    private async Task<IReadOnlyDictionary<string, HtmlNode>> RenderManyAsync(
        string root, IReadOnlyDictionary<string, string> pages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var target = assets;
        var prefix = basePath;
        var siblings = routes.Select(item => new CardEntry(Relative(item.Key), item.Value.Url, item.Value.Title, item.Value.Description))
            .OrderBy(item => item.Source, StringComparer.Ordinal).ToArray();
        var known = siblings.Select(s => s.Source).ToHashSet(StringComparer.Ordinal);
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var requested = new Dictionary<string, string>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, body) in pages)
        {
            token.ThrowIfCancellationRequested();
            var source = Relative(path);
            if (!known.Contains(source))
                throw new InvalidDataException($"{source}: Missing published MDX route.");
            var id = "mdx-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..24];
            requested.Add(id, source);
            paths.Add(id, path);
            sources.Add(source, body);
        }
        var captured = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Queue<string>(sources.Keys);
        while (pending.TryDequeue(out var source))
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(source, root))!;
            foreach (var import in DocusaurusMigration.MarkdownImports(sources[source]))
            {
                CheckGeneration();
                var file = Path.GetFullPath(import, directory);
                var key = Relative(file);
                if (!sources.ContainsKey(key) && key.Split('/').Any(part => part.StartsWith('_')))
                {
                    await CaptureAsync(file, key).ConfigureAwait(false);
                    pending.Enqueue(key);
                }
            }
        }
        var scratch = Directory.CreateTempSubdirectory("lithosharp-mdx-");
        try
        {
            while (true)
            {
                CheckGeneration();
                var started = ObserveWorker is null ? 0 : Stopwatch.GetTimestamp();
                var request = new RenderRequest(root, scratch.FullName, requested, sources, captured, prefix, siblings,
                    Guid.NewGuid().ToString("N"), ObserveWorker is not null);
                var response = await ExecuteAsync(request, token).ConfigureAwait(false);
                CheckGeneration();
                if (!response.TryGetProperty("requiredSources", out var missing))
                {
                    ObserveWorker?.Invoke(response, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    var rendered = ReadPages(response, paths, target, prefix, token);
                    CheckGeneration();
                    foreach (var input in response.GetProperty("inputs").EnumerateArray())
                        inputs[input.GetProperty("file").GetString()!] = input.GetProperty("hash").GetString()!;
                    return rendered;
                }
                if (missing.GetArrayLength() == 0 || request.Sources.Count + missing.GetArrayLength() > 10000)
                    throw new InvalidDataException("LSMDX003 Invalid MDX dependency request.");
                foreach (var item in missing.EnumerateArray())
                {
                    var file = Path.GetFullPath(item.GetString()!, root);
                    var key = Relative(file);
                    if (!key.Split('/').Any(part => part.StartsWith('_')) || request.Sources.ContainsKey(key) ||
                        Path.GetExtension(key).ToLowerInvariant() is not (".mdx" or ".md"))
                        throw new InvalidDataException($"{key}: LSMDX006 Import only underscore-prefixed Markdown partials.");
                    await CaptureAsync(file, key).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        async Task CaptureAsync(string file, string key)
        {
            if (sources.Count >= 10000)
                throw new InvalidDataException("LSMDX003 Too many MDX dependencies.");
            var bytes = await ContentPath.ReadAllBytesAsync(root, file, token).ConfigureAwait(false);
            CheckGeneration();
            captured.Add(key, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            sources.Add(key, Partial(key, bytes, token));
        }

        void CheckGeneration()
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(target, assets))
                throw new InvalidOperationException("The MDX generation changed during rendering.");
        }

        string Relative(string file)
        {
            var relative = Path.GetRelativePath(root, Path.GetFullPath(file, root)).Replace('\\', '/');
            if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                throw new InvalidDataException("MDX source outside the project root.");
            return relative;
        }
    }

    private static string Partial(string path, byte[] bytes, CancellationToken token)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        var split = FrontMatterSplitter.TrySplit(text, token);
        if (split.Status == FrontMatterSplitStatus.MissingFrontMatter)
            return text;
        if (split.Status != FrontMatterSplitStatus.Ok)
            throw new InvalidDataException($"{path}({split.FailureLine},1): LSMDX006 Invalid partial header.");
        var yaml = MarkdownContentCollectionLoader<string>.ParseYaml(split.Yaml, path, 2, token);
        if (!yaml.IsSuccess)
            throw new InvalidDataException(string.Join("\n", yaml.Diagnostics.Select(item => $"{path}: {item.Id} {item.Message}")));
        return new string('\n', text.AsSpan(0, split.BodyStartOffset).Count('\n')) + split.Body;
    }

    private async Task<JsonElement> ExecuteAsync(RenderRequest request, CancellationToken token)
    {
        JsonElement response;
        try
        {
            WorkerRequests++;
            response = await worker.SendAsync(request, MdxRenderJson.Default.RenderRequest, request.RequestId, token).ConfigureAwait(false);
        }
        catch (SiteBuildExtensionException e)
        {
            throw e.Diagnostics[0].Id switch
            {
                "LSMDX002" => new IOException(e.Message, e),
                "LSMDX004" => new TimeoutException(e.Message, e),
                _ => new InvalidDataException(e.Message, e)
            };
        }
        if (response.GetProperty("success").GetBoolean())
            return response.GetProperty("result");
        var source = request.Pages.Count == 1 ? request.Pages.Values.Single() : "MDX";
        var detail = response.GetProperty("diagnostics")[0];
        var file = detail.GetProperty("file").GetString();
        var where = string.IsNullOrEmpty(file) ? "" : $"{file}({detail.GetProperty("line")},{detail.GetProperty("column")}): ";
        throw new InvalidDataException($"{source}: LSMDX001 {where}{detail.GetProperty("message").GetString()}");
    }

    public ValueTask DisposeAsync() => worker.DisposeAsync();

    private static IReadOnlyDictionary<string, HtmlNode> ReadPages(JsonElement result, Dictionary<string, string> paths,
        Dictionary<string, byte[]> target, string basePath, CancellationToken token)
    {
        var additions = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);
        string? license = null;
        foreach (var file in result.GetProperty("assets").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var path = file.GetProperty("path").GetString()!;
            var bytes = file.GetProperty("bytes").GetBytesFromBase64();
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (hash != file.GetProperty("hash").GetString() || SiteRoute.NormalizeRelativeOutputPath(path) != path)
                throw new InvalidDataException("LSMDX003 Invalid MDX asset path or hash.");
            if (path == "third-party-notices.txt")
                license = path = "third-party-notices-" + hash[..16] + ".txt";
            if (!additions.TryAdd(path, bytes) || target.TryGetValue("_mdx/" + path, out var existing) && !existing.AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"LSMDX003 Conflicting MDX asset '{path}'.");
            foreach (var import in file.GetProperty("imports").EnumerateArray())
                imports.Add(import.GetString()!);
        }
        if (!imports.IsSubsetOf(additions.Keys) || license is null)
            throw new InvalidDataException("LSMDX003 Incomplete MDX assets.");
        var rendered = new Dictionary<string, HtmlNode>(StringComparer.Ordinal);
        foreach (var page in result.GetProperty("pages").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var id = page.GetProperty("id").GetString()!;
            if (!paths.TryGetValue(id, out var source) || rendered.ContainsKey(source))
                throw new InvalidDataException($"LSMDX003 Unexpected MDX page '{id}'.");
            try
            {
                var children = new List<HtmlNode> { Link("license", license) };
                foreach (var style in page.GetProperty("css").EnumerateArray())
                    children.Add(Link("stylesheet", style.GetString()!));
                children.Add(HtmlNode.Element("div", page.GetProperty("nodes").EnumerateArray().Select(ReadNode).ToArray())
                    .With(("id", id)));
                if (page.GetProperty("entry").GetString() is { } script)
                    children.Add(new HtmlNode("script").With(("type", "module"), ("src", Url(script))));
                rendered.Add(source, HtmlNode.Element("div", children.ToArray()).With(("class", "mdx")));
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{source}: {error.Message}", error);
            }
        }
        if (rendered.Count != paths.Count)
            throw new InvalidDataException("LSMDX003 Missing MDX pages.");
        token.ThrowIfCancellationRequested();
        foreach (var (path, data) in additions)
            target.TryAdd("_mdx/" + path, data);
        return rendered;

        HtmlNode Link(string rel, string path) => new HtmlNode("link").With(("rel", rel), ("href", Url(path)));
        string Url(string path) => additions.ContainsKey(path) ? basePath + "_mdx/" + path
            : throw new InvalidDataException($"LSMDX003 Missing MDX asset '{path}'.");
    }

    private static HtmlNode ReadNode(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.String)
            return HtmlNode.Text(node.GetString()!);
        if (node.ValueKind == JsonValueKind.Null)
            return new HtmlNode("");
        var tag = node[0].GetString()!;
        if (!ValidName(tag) || tag.ToLowerInvariant() is "script" or "iframe" or "object" or "embed" or "base" or "meta" or "style")
            throw new InvalidDataException($"LSMDX003 Invalid MDX element '{tag}'.");
        var attributes = new List<(string, string?)>();
        var offset = -1;
        foreach (var property in node[1].EnumerateObject())
        {
            var name = property.Name;
            var value = property.Value.GetString()!;
            if (!ValidName(name) || name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name == "srcdoc")
                throw new InvalidDataException($"LSMDX003 Invalid MDX attribute '{name}'.");
            if (name is "href" or "src" or "poster" or "xlink:href" or "action" or "formaction")
            {
                var url = value.Trim();
                if (url.Contains('\\') || value.Any(char.IsControl) || !url.StartsWith('/') &&
                    Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is not ("https" or "http" or "mailto" or "tel"))
                    throw new InvalidDataException($"LSMDX003 Unsafe MDX URL '{value}'.");
            }
            if (name == "data-ls-offset" && int.TryParse(value, out var position))
                offset = position;
            attributes.Add((name, value));
        }
        var children = node[2].EnumerateArray().Select(ReadNode).ToArray();
        if (children is [{ Tag: "", Value: { } text }])
            return new(tag, text, null, Attributes: attributes.ToArray(), Offset: offset);
        return new(tag, null, Children: children, Attributes: attributes.ToArray(), Offset: offset);

        static bool ValidName(string name) => name.Length != 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or ':' or '_' or '.');
    }
}

internal sealed record CardEntry(string Source, string Url, string Title, string Description);
internal sealed record RenderRequest(string Root, string WorkRoot, Dictionary<string, string> Pages,
    Dictionary<string, string> Sources, Dictionary<string, string> CapturedInputs, string BasePath, CardEntry[] Siblings,
    string RequestId, bool Measure)
{
    public int Protocol => 1;
    public string Type => "render";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RenderRequest))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
internal partial class MdxRenderJson : JsonSerializerContext;
