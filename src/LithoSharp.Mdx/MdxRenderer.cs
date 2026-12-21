using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Internal;
using LithoSharp.Routing;

namespace LithoSharp.Mdx;

public sealed class MdxRenderer(string? workerDirectory = null, string nodeExecutable = "node") : IBatchMarkdownRenderer
{
    private const int MaximumBytes = 128 * 1024 * 1024;
    private readonly string worker = Path.GetFullPath(workerDirectory ?? Path.Combine(CompilerBridge.CompanionRoot, "worker"));
    private string basePath = "/";
    private IReadOnlyDictionary<string, NavigationEntry> routes = new Dictionary<string, NavigationEntry>();
    private Dictionary<string, byte[]> assets = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, byte[]> Assets => assets;
    internal Action<JsonElement, double>? ObserveWorker { get; init; }

    public void Configure(string basePath, IReadOnlyDictionary<string, NavigationEntry> routes)
    {
        this.basePath = basePath.TrimEnd('/') + "/";
        this.routes = routes;
        assets = new(StringComparer.Ordinal);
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
        var scratch = Directory.CreateTempSubdirectory("lithosharp-mdx-");
        try
        {
            var request = new RenderRequest(root, scratch.FullName, requested, sources, new(), prefix, siblings);
            while (true)
            {
                CheckGeneration();
                var started = ObserveWorker is null ? 0 : Stopwatch.GetTimestamp();
                using var response = await ExecuteAsync(request, token).ConfigureAwait(false);
                CheckGeneration();
                if (!response.RootElement.TryGetProperty("requiredSources", out var missing))
                {
                    ObserveWorker?.Invoke(response.RootElement, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    var rendered = ReadPages(response.RootElement, paths, target, prefix, token);
                    CheckGeneration();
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
                    var bytes = await ContentPath.ReadAllBytesAsync(root, file, token).ConfigureAwait(false);
                    CheckGeneration();
                    request.CapturedInputs.Add(key, Convert.ToHexStringLower(SHA256.HashData(bytes)));
                    request.Sources.Add(key, Partial(key, bytes, token));
                }
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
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

    private async Task<JsonDocument> ExecuteAsync(RenderRequest request, CancellationToken token)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(request, MdxRenderJson.Default.RenderRequest);
        if (json.Length > MaximumBytes)
            throw new InvalidDataException("LSMDX003 MDX request exceeds the message size limit.");
        var entry = Path.Combine(worker, "render.mjs");
        if (!File.Exists(entry) || !Directory.Exists(Path.Combine(worker, "node_modules")))
            throw new InvalidDataException($"LSMDX002 Install the MDX worker and run npm ci in '{worker}'.");
        var start = new ProcessStartInfo(nodeExecutable)
        {
            WorkingDirectory = worker,
            ArgumentList = { entry },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false, true),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "TEMP", "TMP" })
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;
        start.Environment["NODE_ENV"] = "production";
        if (ObserveWorker is not null)
            start.Environment["LITHOSHARP_MEASURE_MDX"] = "1";
        ChildProcess.Configure(start, killOnParentExit: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                throw new IOException("LSMDX002 Could not start the MDX worker.");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException("LSMDX002 Install Node.js 24.13.0 to render MDX.", error);
        }
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var output = ChildProcess.CaptureOutputAsync(process.StandardOutput, drain.Token, MaximumBytes);
        var errors = ChildProcess.CaptureOutputAsync(process.StandardError, drain.Token, 4096);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(json, timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await ChildProcess.WaitForExitOrKillTreeAsync(process, timeout.Token).ConfigureAwait(false);
            ChildProcess.LimitOutputDrain(drain);
            await Task.WhenAll(output, errors).WaitAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            var text = await output.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var source = request.Pages.Count == 1 ? request.Pages.Values.Single() : "MDX";
                if (string.IsNullOrWhiteSpace(text))
                    throw new InvalidDataException($"{source}: LSMDX002 Worker startup failed. Check Node.js 24.13.0 and npm ci.");
                using var failure = JsonDocument.Parse(text);
                throw new InvalidDataException($"{source}: LSMDX001 {failure.RootElement.GetProperty("error").GetString()}");
            }
            if (Encoding.UTF8.GetByteCount(text) > MaximumBytes)
                throw new InvalidDataException("LSMDX003 MDX response exceeds the message size limit.");
            return JsonDocument.Parse(text, new() { MaxDepth = 256 });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("LSMDX004 Timed out waiting for the MDX worker.");
        }
        finally
        {
            if (!process.HasExited)
                await ChildProcess.KillTreeAsync(process).ConfigureAwait(false);
        }
    }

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
    Dictionary<string, string> Sources, Dictionary<string, string> CapturedInputs, string BasePath, CardEntry[] Siblings);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RenderRequest))]
internal partial class MdxRenderJson : JsonSerializerContext;
