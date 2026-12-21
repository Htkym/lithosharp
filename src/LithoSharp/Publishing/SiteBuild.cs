using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LithoSharp.Quality;
using LithoSharp.Searching;

namespace LithoSharp;

internal sealed record BuildRequest(string Project, string? Output = null, string? StateDir = null,
    string? DeployManifest = null, bool DryRun = false, DocsSite? Definition = null);

internal sealed record BuildOutput(string Directory, string BasePath, string[] Files, string[] Warnings, bool Cached,
    Dictionary<string, byte[]>? Preview = null, int ReusedPages = 0, int ParsedPages = 0, string AssetRevision = "");

internal sealed class SiteBuild
{
    private static readonly UTF8Encoding Strict = new(false, true);
    private static readonly string CompilerVersion =
        typeof(SiteBuild).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion + "/" + ContentLoader.Fingerprint;
    private BuildOutput? snapshot;
    private string? snapshotStamp;
    private readonly Dictionary<string, (string Hash, GuidePage? Page)> parsed = new(StringComparer.Ordinal);
    private Dictionary<string, Article> rendered = new(StringComparer.Ordinal);
    private string? configurationHash;
    private string? lastStructure;
    private readonly SearchSession search = new();
    private readonly bool preview;
    private readonly IMarkdownRenderer? mdx;
    internal Action<string, string, Routing.SiteRoute>? SourceRoute { get; init; }

    internal SiteBuild(bool preview = false, IMarkdownRenderer? mdx = null)
    {
        this.preview = preview;
        this.mdx = mdx;
    }

    internal async Task<BuildOutput> RunAsync(BuildRequest request, CancellationToken token)
    {
        try
        {
            return await BuildAsync(request, token).ConfigureAwait(false);
        }
        catch (AggregateException e) when (e.Flatten().InnerExceptions.All(error => error is InvalidDataException))
        {
            var errors = e.Flatten().InnerExceptions.Select(error => error.Message).Order(StringComparer.Ordinal);
            throw new InvalidDataException(string.Join(Environment.NewLine, errors), e);
        }
    }

    private async Task<BuildOutput> BuildAsync(BuildRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = AtomicPublisher.Normalize(Path.GetDirectoryName(request.Project)!);
        var deploy = request.DeployManifest is { } destination ? AtomicPublisher.Normalize(Path.GetFullPath(destination, root)) : null;
        if (deploy is not null && (AtomicPublisher.Contains(deploy, request.Project) || request.DryRun))
            throw new InvalidDataException("A deploy manifest requires a separate file and a publishing build.");
        var json = request.Definition is null ? await ReadAsync(request.Project, token) : [];
        var site = request.Definition ?? JsonSerializer.Deserialize(json.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? json.AsSpan(3) : json, SiteJson.Default.DocsSite)
            ?? throw new InvalidDataException("Expected a site configuration.");
        site.Validate();
        var output = AtomicPublisher.Normalize(Path.GetFullPath(request.Output ?? site.OutputDir, root));
        var state = AtomicPublisher.Normalize(Path.GetFullPath(request.StateDir ?? ".lithosharp", root));
        var content = Input(site.ContentDir);
        var assets = Input(site.PublicDir);
        var basePath = site.BaseUri.AbsolutePath;
        if (AtomicPublisher.Contains(assets, content) || AtomicPublisher.Contains(content, assets))
            throw new InvalidDataException("Public assets must be separate from Markdown sources.");
        var inputs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var disk = new List<(string Name, string Path)>();
        foreach (var directory in new[] { content, assets })
        {
            if (!Directory.Exists(directory) || directory == content && site.Pages.Count > 0)
                continue;
            GeneratedSiteInspector.EnsureSafeAncestors(directory);
            foreach (var file in AtomicPublisher.Files(directory))
            {
                if (directory == content && file.Extension.ToLowerInvariant() is not (".md" or ".mdx"))
                    continue;
                var name = Path.GetRelativePath(directory, file.FullName).Replace('\\', '/');
                if (directory == content && file.Extension.Equals(".mdx", StringComparison.OrdinalIgnoreCase)
                    && name.Split('/').Any(part => part.StartsWith('_')))
                    continue;
                if (directory == assets)
                    ValidateAsset(name);
                disk.Add(((directory == content ? "c/" : "p/") + name, file.FullName));
            }
        }
        foreach (var css in site.Theme.CssFiles)
        {
            ValidateAsset(css);
            if (!css.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Expected a CSS file: {css}");
            if (!site.Assets.ContainsKey(css) && !disk.Any(file => file.Name == "p/" + css))
                disk.Add(("p/" + css, Input(css)));
        }
        var font = site.Cards is null ? null : Input(site.Cards.Font);
        using var publisher = preview || request.DryRun ? null : new AtomicPublisher(root, output, state, deploy);
        var parallel = new ParallelOptions { CancellationToken = token };
        if (disk.Count >= 16)
        {
            var buffers = new byte[disk.Count][];
            void ReadFiles() => Parallel.For(0, disk.Count, parallel, i => buffers[i] = File.ReadAllBytes(disk[i].Path));
            if (preview)
                await Parallel.ForAsync(0, disk.Count, parallel, async (i, ct) => buffers[i] = await ReadSnapshotAsync(disk[i].Path, ct));
            else if (publisher is not null && request.Definition is null && site.Api.Projects.Length == 0 && disk.Count <= 100)
                Parallel.Invoke(parallel, publisher.VerifyPrevious, ReadFiles);
            else
                ReadFiles();
            for (var i = 0; i < disk.Count; i++)
                inputs.Add(disk[i].Name, buffers[i]);
        }
        else
            foreach (var (key, path) in disk)
                inputs.Add(key, await ReadAsync(path, token));
        foreach (var (name, bytes) in site.Assets)
        {
            ValidateAsset(name);
            inputs.Add("p/" + name, bytes);
        }
        var definitions = site.Pages.ToDictionary(p => p.Path, StringComparer.Ordinal);
        foreach (var page in site.Pages)
            inputs.Add("c/" + page.Path, Strict.GetBytes(page.Markdown));
        var sources = inputs.Keys.Where(k => k.StartsWith("c/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        if (sources.Length == 0 && site.Api.Projects.Length == 0)
            throw new InvalidDataException($"No Markdown files in '{content}'.");
        var configHash = AtomicPublisher.Hash(json);
        var fingerprint = new StringBuilder(CompilerVersion).Append(configHash);
        var assetsStamp = preview ? new StringBuilder(configHash) : null;
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in inputs.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            var hash = AtomicPublisher.Hash(value);
            hashes.Add(key, hash);
            if (assetsStamp is not null && key.StartsWith("p/", StringComparison.Ordinal))
                assetsStamp.Append(key.Length).Append(':').Append(key).Append(hash);
            fingerprint.Append(key.Length).Append(':').Append(key).Append(hash);
        }
        var stamp = AtomicPublisher.Hash(Encoding.UTF8.GetBytes(fingerprint.ToString()));
        var cacheable = site.Cards is null && request.Definition is null && site.Api.Projects.Length == 0 &&
            sources.All(k => !k.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase));
        if (preview && cacheable && stamp == snapshotStamp && snapshot is not null)
            return snapshot with { Cached = true, ReusedPages = sources.Length, ParsedPages = 0 };
        if (publisher?.Check(cacheable ? stamp : null) is { } previous)
            return new(output, basePath, previous.Files.Select(f => f.Path).ToArray(), previous.Warnings, true);
        _ = TimeZoneInfo.FindSystemTimeZoneById(site.Site.TimeZone);
        var pages = new GuidePage?[sources.Length];
        var reused = 0;
        Parallel.For(0, sources.Length, parallel, i =>
        {
            var key = sources[i];
            var definition = definitions.GetValueOrDefault(key[2..]);
            if (preview && parsed.TryGetValue(key, out var hit) && hashes[key] == hit.Hash
                && hit.Page?.Source?.Title == definition?.Title && hit.Page?.Source?.Route == definition?.Route)
            {
                pages[i] = hit.Page is not null && definition is not null ? hit.Page with { Source = definition } : hit.Page;
                Interlocked.Increment(ref reused);
                return;
            }
            var text = Strict.GetString(inputs[key]);
            var page = ContentLoader.Load(key[2..], text, token, definition?.Title);
            pages[i] = page is null || definition is null ? page :
                page with { Source = definition, Route = definition.Route ?? page.Route };
        });
        if (preview)
        {
            parsed.Clear();
            for (var i = 0; i < sources.Length; i++)
                parsed.Add(sources[i], (hashes[sources[i]], pages[i]));
        }
        var active = pages.OfType<GuidePage>().ToList();
        var (excerpts, compiled) = await CompilerBridge.ExpandAsync(root, site, active, token);
        if (compiled || !cacheable)
        {
            stamp = "";
            cacheable = false;
        }
        var routes = new RouteGraph(site, active);
        if (SourceRoute is not null && definitions.Count == 0)
        {
            var relativeRoot = Path.GetRelativePath(root, content).Replace('\\', '/');
            foreach (var page in pages)
                if (page is not null)
                    SourceRoute(relativeRoot, page.Path, routes[page]);
        }
        var renderer = active.Any(p => p.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
            ? site.Renderer ?? mdx : null;
        if (renderer is not null)
            renderer.Configure(basePath, active.Select((page, i) => (Path: Path.GetFullPath(page.Path, content), Entry: routes.Entries[i]))
                .ToDictionary(p => p.Path, p => p.Entry, StringComparer.Ordinal));
        await MarkdownRendering.RenderAsync(renderer, root, content,
            site.StripLeadingH1 && site.Template.DeduplicateLeadingH1, active, token);
        var pipeline = new RenderPipeline(site, routes, excerpts);
        var structure = string.Join("\n", routes.Entries.Select((e, i) => active[i].Path + "\0" + e.Url + "\0" + e.Title));
        var reuse = preview && cacheable && configurationHash == configHash && lastStructure == structure;
        var articles = new Article[active.Count];
        Parallel.For(0, active.Count, parallel, i =>
        {
            var page = active[i];
            articles[i] = reuse && rendered.TryGetValue(page.Path, out var old) && ReferenceEquals(old.Source, page)
                ? old : pipeline.Render(page);
        });
        var files = RenderPipeline.BaseAssets();
        foreach (var (key, value) in inputs)
            if (key.StartsWith("p/", StringComparison.Ordinal))
                files.Add(key[2..], value);
        if (renderer is not null)
            foreach (var (name, data) in renderer.Assets)
            {
                RouteGraph.ValidatePath(name);
                files.Add(name, data);
            }
        var guides = articles.SelectMany(a => a.Facts.Related.Values.Select(url => (Url: url.Split('#')[0], Page: a.Source)))
            .ToLookup(pair => pair.Url, pair => new NavigationEntry(routes[pair.Page].PublicPath, pair.Page.Title, ""));
        var cards = new Dictionary<string, string>();
        var urls = new List<string>();
        var html = new byte[articles.Length][];
        Parallel.For(0, articles.Length, parallel, i =>
        {
            var article = articles[i];
            var route = routes[article.Source];
            html[i] = reuse && snapshot is not null && ReferenceEquals(rendered.GetValueOrDefault(article.Source.Path), article)
                ? snapshot.Preview![route.RelativeOutputPath]
                : pipeline.Document(article, guides[route.PublicPath].Distinct());
        });
        for (var i = 0; i < articles.Length; i++)
        {
            var page = articles[i].Source;
            var route = routes[page];
            files.Add(route.RelativeOutputPath, html[i]);
            AddCard(route.PublicPath, page.Title);
            urls.Add(route.PublicPath);
        }
        foreach (var name in new[] { "index.html", "404.html", "search.html" })
        {
            if (name == "index.html" && files.ContainsKey(name))
                continue;
            files.Add(name, pipeline.Utility(name));
            var url = name == "index.html" ? basePath : basePath + name;
            AddCard(url, name == "index.html" ? site.Site.Title : Path.GetFileNameWithoutExtension(name));
            if (name == "index.html")
                urls.Add(url);
        }
        if (site.Cards is not null)
            await Cards.RasterizeAsync(font!, site.Cards.Format, site.Site.Title, cards, files, token);
        var index = search.Build(articles.SelectMany(a => a.Facts.Sections).ToArray(), articles.Length);
        foreach (var (key, value) in index)
            files.Add(key, value);
        files.Add("sitemap.xml", Encoding.UTF8.GetBytes("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
            string.Concat(urls.Select(url => "<url><loc>" + Html.Encode(new Uri(site.BaseUri, url).AbsoluteUri) + "</loc></url>")) + "</urlset>"));
        if (site.AgentReady || site.Okf)
            KnowledgeIndex.Write(site, routes, articles, files);
        QualityVerifier.CheckPaths(files);
        var warnings = articles.SelectMany(a => a.Warnings).ToArray();
        void Validate() => QualityVerifier.Verify(site, routes, articles, files, pipeline.Menus, token);
        if (preview)
        {
            Validate();
            rendered = articles.ToDictionary(a => a.Source.Path, StringComparer.Ordinal);
            lastStructure = structure;
            configurationHash = configHash;
        }
        else if (request.DryRun)
        {
            using var check = new AtomicPublisher(root, output, state, null);
            check.Publish(stamp, files, warnings, Validate, true, token);
        }
        else
            publisher!.Publish(stamp, files, warnings, Validate, false, token);
        var result = new BuildOutput(output, basePath, files.Keys.Order(StringComparer.Ordinal).ToArray(), warnings, false,
            preview ? files : null, reused, sources.Length - reused,
            assetsStamp is null ? "" : AtomicPublisher.Hash(Encoding.UTF8.GetBytes(assetsStamp.ToString())));
        if (preview)
        {
            snapshot = cacheable ? result : null;
            snapshotStamp = cacheable ? stamp : null;
        }
        return result;

        static void ValidateAsset(string name)
        {
            RouteGraph.ValidatePath(name);
            if (name.Split('/').Any(s => s.StartsWith('.') && s != ".well-known"))
                throw new InvalidDataException($"Hidden public input '{name}'.");
        }

        void AddCard(string url, string title)
        {
            var path = Cards.Path(url);
            files.Add(path, Cards.Create(site.Site.Title, title));
            cards.Add(path, title);
        }

        string Input(string path)
        {
            var full = AtomicPublisher.Normalize(Path.GetFullPath(path, root));
            if (deploy is not null && (AtomicPublisher.Contains(full, deploy) || AtomicPublisher.Contains(deploy, full))
                || !AtomicPublisher.Contains(root, full) || AtomicPublisher.Contains(full, output) || AtomicPublisher.Contains(output, full)
                || AtomicPublisher.Contains(state, full) || AtomicPublisher.Contains(full, state))
                throw new InvalidDataException($"Input overlaps output or escapes the project: {path}");
            GeneratedSiteInspector.EnsureSafeAncestors(full);
            return full;
        }
    }

    private ValueTask<byte[]> ReadAsync(string path, CancellationToken token) =>
        preview ? ReadSnapshotAsync(path, token) : ValueTask.FromResult(File.ReadAllBytes(path));

    internal static async ValueTask<byte[]> ReadSnapshotAsync(string path, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                var data = GC.AllocateUninitializedArray<byte>(checked((int)file.Length));
                if (data.Length == 0 && OperatingSystem.IsWindows())
                {
                    using var empty = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (RandomAccess.GetLength(empty) == 0)
                        return [];
                }
                else if ((data.Length != 0 || attempt != 0)
                    && file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) == data.Length && file.Length == data.Length)
                    return data;
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 500)
                    throw new IOException($"Input changed while reading '{path}'.");
            }
            catch (IOException e) when (OperatingSystem.IsWindows() && (e.HResult & 0xffff) is 32 or 33
                && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 500)
            {
            }
            if (attempt < 3)
                await Task.Yield();
            else
                await Task.Delay(Math.Min(attempt, 10), token);
        }
    }
}
