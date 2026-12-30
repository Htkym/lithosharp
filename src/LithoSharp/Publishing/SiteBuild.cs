using LithoSharp.Documentation;
using System.Buffers;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LithoSharp.Quality;
using LithoSharp.Searching;
using LithoSharp.OpenKnowledge;

namespace LithoSharp;

internal sealed record BuildRequest(string Project, string? Output = null, string? StateDir = null,
    string? DeployManifest = null, bool DryRun = false, DocsSite? Definition = null, bool VerifyHashes = false, bool NoBuild = false);

internal sealed record BuildOutput(string Directory, string BasePath, string[] Files, string[] Warnings, bool Cached,
    Dictionary<string, byte[]>? Preview = null, int ReusedPages = 0, int ParsedPages = 0, string AssetRevision = "");

internal sealed class SiteBuild
{
    private static readonly UTF8Encoding Strict = new(false, true);
    private static readonly string CompilerVersion =
        typeof(SiteBuild).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion + "/" + ContentLoader.Fingerprint;
    private BuildOutput? snapshot;
    private string? snapshotStamp;
    private FileStamp[] previewDependencies = [];
    private FileStamp[] previewIncludes = [];
    private string? previewApi;
    private string? previewOpenApiStamp;
    private GuidePage[] previewOpenApiPages = [];
    private readonly Dictionary<string, (string Hash, GuidePage? Page)> parsed = new(StringComparer.Ordinal);
    private Dictionary<string, Article> rendered = new(StringComparer.Ordinal);
    private string? configurationHash;
    private string? lastStructure;
    private readonly SearchSession search = new();
    private readonly bool preview;
    private readonly IMarkdownRenderer? mdx;
    internal CompilerSession? Compiler { get; init; }
    internal Action? GenerationStarted { get; init; }
    internal Action<string, string, Routing.SiteRoute>? SourceRoute { get; init; }
    internal Action<string[]>? WatchBundles { get; init; }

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
        var configTask = OperatingSystem.IsLinux() && !preview && !request.DryRun
            ? Task.Run(() => AtomicPublisher.Hash(json), token) : null;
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
        var directories = site.Bundles.Select(mount => mount.DirectoryFor(root)).ToArray();
        foreach (var directory in directories)
            if (new[] { content, assets, output, state, deploy }.Any(path => path is not null
                && (AtomicPublisher.Contains(directory, path) || AtomicPublisher.Contains(path, directory))))
                throw new InvalidDataException($"OKF inputs cannot overlap content, public assets, output or build state: {directory}");
        WatchBundles?.Invoke(directories);
        var mounts = new List<DocsSite>(directories.Length);
        var bundleStamp = "";
        if (directories.Length != 0)
        {
            var snapshots = new StringBuilder(JsonSerializer.Serialize(site.Bundles, SiteJson.Default.OpenKnowledgeBundleMountArray));
            for (var i = 0; i < directories.Length; i++)
            {
                var bundle = await OkfBundle.ReadAsync(directories[i], new() { BaseUrl = site.Site.BaseUrl }, token);
                token.ThrowIfCancellationRequested();
                snapshots.Append(bundle.SnapshotFingerprint);
                mounts.Add(bundle.Project(site, site.Bundles[i]));
            }
            bundleStamp = BuildCacheStore.Key(snapshots.ToString());
        }
        var inputs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var disk = new List<(string Name, FileInfo File)>();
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
                disk.Add(((directory == content ? "c/" : "p/") + name, file));
            }
        }
        foreach (var css in site.Theme.CssFiles)
        {
            ValidateAsset(css);
            if (!css.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Expected a CSS file: {css}");
            if (!site.Assets.ContainsKey(css) && !disk.Any(file => file.Name == "p/" + css))
                disk.Add(("p/" + css, new FileInfo(Input(css))));
        }
        foreach (var path in site.Api.OpenApi)
            disk.Add(("api/" + path, new FileInfo(Input(path))));
        var font = site.Cards is null ? null : Input(site.Cards.Font);
        if (font is not null)
            disk.Add(("font", new FileInfo(font)));
        using var publisher = preview || request.DryRun ? null : new AtomicPublisher(root, output, state, deploy);
        var parallel = new ParallelOptions { CancellationToken = token };
        var configHash = configTask is null ? AtomicPublisher.Hash(json) : await configTask.ConfigureAwait(false);
        if (mounts.Count != 0)
            configHash = BuildCacheStore.Key(configHash + bundleStamp);
        var persist = publisher is not null && request.Definition is null;
        var prior = persist ? BuildCacheStore.Read(publisher!.MetadataPath, SiteJson.Default.StageCacheIndex) : null;
        if (prior is not null)
        {
            publisher!.Inspect(prior, request.VerifyHashes);
            if (prior.CompilerVersion != CompilerVersion)
                prior = null;
        }
        var sameConfig = prior?.ConfigHash == configHash;
        var savedInputs = prior?.Inputs.ToDictionary(f => f.Path, StringComparer.Ordinal);
        if (sameConfig && !request.VerifyHashes && prior is { Fingerprint.Length: > 0, ApiStamp: null, MdxStamp: null, Includes.Length: 0 }
            && savedInputs!.Count == disk.Count
            && disk.All(f => savedInputs.TryGetValue(f.Name, out var input) && input.Matches(f.File))
            && publisher!.Check(prior.Fingerprint) is { } unchanged)
            return new(output, basePath, unchanged.Files.Select(f => f.Path).ToArray(), unchanged.Warnings, true,
                ReusedPages: disk.Count(f => f.Name.StartsWith("c/", StringComparison.Ordinal)) + mounts.Sum(m => m.Pages.Count));
        var stamps = new FileStamp[disk.Count];
        var buffers = new byte[disk.Count][];
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (preview)
            await Parallel.ForAsync(0, disk.Count, parallel, async (i, ct) => buffers[i] = await ReadSnapshotAsync(disk[i].File.FullName, ct));
        Parallel.For(0, disk.Count, parallel, i =>
        {
            var (key, file) = disk[i];
            var saved = savedInputs?.GetValueOrDefault(key);
            if (sameConfig && !request.VerifyHashes && saved?.Matches(file) == true)
            {
                stamps[i] = saved;
                return;
            }
            var ticks = file.LastWriteTimeUtc.Ticks;
            var bytes = buffers[i] ??= File.ReadAllBytes(file.FullName);
            stamps[i] = new(key, bytes.Length, ticks, AtomicPublisher.Hash(bytes));
        });
        for (var i = 0; i < disk.Count; i++)
        {
            var key = disk[i].Name;
            inputs.Add(key, buffers[i]);
            hashes.Add(key, stamps[i].Sha256);
        }
        foreach (var (name, bytes) in site.Assets.Concat(mounts.SelectMany(m => m.Assets)))
        {
            ValidateAsset(name);
            inputs.Add("p/" + name, bytes);
        }
        var definitions = site.Pages.Concat(mounts.SelectMany(m => m.Pages)).ToDictionary(p => p.Path, StringComparer.Ordinal);
        foreach (var page in definitions.Values)
            inputs.Add("c/" + page.Path, Strict.GetBytes(page.Markdown));
        var sources = inputs.Keys.Where(k => k.StartsWith("c/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        if (sources.Length == 0 && site.Api.Projects.Length == 0 && site.Api.OpenApi.Length == 0)
            throw new InvalidDataException($"No Markdown files in '{content}'.");
        var fingerprint = new StringBuilder(CompilerVersion).Append(configHash);
        var assetsStamp = preview ? new StringBuilder(configHash) : null;
        foreach (var (key, value) in inputs.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if (!hashes.TryGetValue(key, out var hash))
                hashes.Add(key, hash = AtomicPublisher.Hash(value));
            if (assetsStamp is not null && key.StartsWith("p/", StringComparison.Ordinal))
                assetsStamp.Append(key.Length).Append(':').Append(key).Append(hash);
            fingerprint.Append(key.Length).Append(':').Append(key).Append(hash);
        }
        var stamp = AtomicPublisher.Hash(Encoding.UTF8.GetBytes(fingerprint.ToString()));
        var openApiStamp = site.Api.OpenApi.Length == 0 ? "" : BuildCacheStore.Key(string.Concat(site.Api.OpenApi.Select(path => hashes["api/" + path])));
        var hasMdx = sources.Any(k => k.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase));
        var cacheable = request.Definition is null && (!hasMdx || mdx is IBatchMarkdownRenderer);
        string? ProjectStamp() => site.Api.Projects.Length == 0 ? null :
            CompilerBridge.ProjectStamp(root, site.Api.Projects, request.NoBuild, request.VerifyHashes);
        var apiStamp = ProjectStamp();
        var dependencies = preview ? previewDependencies : prior?.Dependencies ?? [];
        var mdxCurrent = !hasMdx || (preview ? snapshot is not null : sameConfig && prior?.MdxStamp is not null)
            && BuildCacheStore.Current(dependencies, request.VerifyHashes);
        var apiCurrent = apiStamp == (preview ? previewApi : prior?.ApiStamp) &&
            (apiStamp is null || request.NoBuild || persist && CompilerBridge.ReferencesCurrent(state, apiStamp, request.VerifyHashes));
        bool IncludesCurrent(FileStamp[] includes)
        {
            foreach (var file in includes)
                GeneratedSiteInspector.EnsureSafeAncestors(file.Path);
            return BuildCacheStore.Current(includes, request.VerifyHashes);
        }
        if (cacheable && mdxCurrent && apiCurrent && stamp == (preview ? snapshotStamp : prior?.Fingerprint)
            && IncludesCurrent(preview ? previewIncludes : prior!.Includes))
        {
            if (preview && snapshot is not null)
                return snapshot with { Cached = true, ReusedPages = sources.Length, ParsedPages = 0 };
            if (publisher?.Check(stamp) is { } previous)
                return new(output, basePath, previous.Files.Select(f => f.Path).ToArray(), previous.Warnings, true, ReusedPages: sources.Length);
        }
        if (persist && !hasMdx && site.Api.Projects.Length == 0 && site.Cards is null)
            GenerationStarted?.Invoke();
        var byName = disk.ToDictionary(f => f.Name, f => f.File.FullName, StringComparer.Ordinal);
        byte[] Bytes(string key) => inputs[key] ?? File.ReadAllBytes(byName[key]);
        var restored = new CachedArticle?[sources.Length];
        string PageRoot() => Path.Combine(state, "pages", BuildCacheStore.Key(string.Join('\0',
            CompilerVersion, content, output, site.BaseUri.AbsoluteUri, site.UrlStyle, site.RoutePrefix,
            site.RewriteRelativeMarkdownLinks.ToString(), (site.StripLeadingH1 && site.Template.DeduplicateLeadingH1).ToString(),
            openApiStamp, apiStamp, bundleStamp, site.Okf.ToString(), string.Join('\0', site.Api.Projects))));
        const int packCount = 128;
        var shards = persist && cacheable ? Enumerable.Range(0, sources.Length)
            .Where(i => !sources[i].EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
            .GroupBy(i => SearchSession.Bucket(sources[i], packCount)).ToArray() : [];
        var pagePacks = shards.Length == 0 ? [] : new string?[packCount];
        var pageRoot = shards.Length == 0 ? null : PageRoot();
        _ = TimeZoneInfo.FindSystemTimeZoneById(site.Site.TimeZone);
        var pages = new GuidePage?[sources.Length];
        var reused = 0;
        var searchPath = persist && sources.Length > 100
            ? Path.Combine(state, "stages", "search-" + BuildCacheStore.Key(CompilerVersion + output) + ".json") : null;
        SearchSnapshot? savedSearch = null;
        if (searchPath is not null && prior is not null)
            Parallel.Invoke(parallel, () => savedSearch = BuildCacheStore.Read(searchPath, SiteJson.Default.SearchSnapshot), LoadPages);
        else
            LoadPages();

        void LoadPages()
        {
            if (pageRoot is not null && prior is { Fingerprint.Length: > 0, PagePacks.Length: packCount }
                && prior.OpenApiStamp == openApiStamp && apiCurrent)
                Parallel.ForEach(shards, parallel, shard =>
                {
                    if (prior.PagePacks[shard.Key] is not { } hash
                        || BuildCacheStore.ReadPages(pageRoot, shard.Key, hash) is not { } entries)
                        return;
                    var cursor = 0;
                    foreach (var i in shard)
                    {
                        var path = sources[i].AsSpan(2);
                        while (cursor < entries.Length && path.CompareTo(entries[cursor].Path, StringComparison.Ordinal) > 0)
                            cursor++;
                        if (cursor < entries.Length && path.SequenceEqual(entries[cursor].Path))
                            restored[i] = entries[cursor++];
                    }
                    if (entries.Length == shard.Count())
                        pagePacks[shard.Key] = hash;
                });
            Parallel.For(0, sources.Length, parallel, LoadPage);
        }

        void LoadPage(int i)
        {
            var key = sources[i];
            var definition = definitions.GetValueOrDefault(key[2..]);
            if (preview && parsed.TryGetValue(key, out var hit) && hashes[key] == hit.Hash
                && hit.Page?.Source?.Title == definition?.Title && hit.Page?.Source?.Route == definition?.Route
                && hit.Page?.Source?.Description == definition?.Description
                && hit.Page?.Source?.OkfBodyStartLine == definition?.OkfBodyStartLine
                && (definition is null || hit.Page?.Source?.Symbols.SequenceEqual(definition.Symbols) == true))
            {
                pages[i] = hit.Page is not null && definition is not null ? hit.Page with { Source = definition } : hit.Page;
                Interlocked.Increment(ref reused);
                return;
            }
            if (restored[i] is { } cached
                && (definition is not null || savedInputs?.GetValueOrDefault(key)?.Sha256 == hashes[key])
                && (cached.Includes is null || IncludesCurrent(cached.Includes)))
            {
                pages[i] = cached.Page();
                Interlocked.Increment(ref reused);
                return;
            }
            restored[i] = null;
            var text = Strict.GetString(Bytes(key));
            pages[i] = ContentLoader.Load(key[2..], text, token, definition: definition);
        }
        if (preview)
        {
            parsed.Clear();
            for (var i = 0; i < sources.Length; i++)
                parsed.Add(sources[i], (hashes[sources[i]], pages[i]));
        }
        var active = pages.OfType<GuidePage>().ToList();
        if (site.Locales.Length > 1)
            assetsStamp?.Append(BuildCacheStore.Key(string.Join("\n", active.Select(p => p.Path + "\0" + p.Route))));
        if (prior is not null && reused > 0)
        {
            var destinations = active.ToDictionary(p => p.Path, StringComparer.Ordinal);
            Parallel.For(0, sources.Length, parallel, i =>
            {
                if (restored[i]?.Targets is not { } targets || targets.All(target =>
                    destinations.TryGetValue(target.Key, out var page) && page.Route == target.Value))
                    return;
                var path = sources[i][2..];
                pages[i] = ContentLoader.Load(path, Strict.GetString(Bytes(sources[i])), token, definition: definitions.GetValueOrDefault(path));
                restored[i] = null;
                Interlocked.Decrement(ref reused);
            });
            active = pages.OfType<GuidePage>().ToList();
        }
        var cachedArticles = restored.OfType<CachedArticle>().ToDictionary(p => p.Path, StringComparer.Ordinal);
        var fences = CompilerBridge.Fences(active, cachedArticles).ToArray();
        var (excerpts, includes) = await CompilerBridge.ExpandAsync(root, site, active, fences, token,
            publisher is null ? null : state, Compiler, request.NoBuild, request.VerifyHashes);
        var compiled = includes is not null;
        var checkedPages = fences.ToLookup(f => f.Snippet.Path, f => f.Snippet, StringComparer.Ordinal);
        var includedFiles = includes?.SelectMany(group => group).Distinct().ToArray() ?? [];
        if (compiled)
        {
            apiStamp = ProjectStamp();
            cacheable &= BuildCacheStore.Current(includedFiles, request.VerifyHashes);
        }
        if (!cacheable)
            stamp = "";
        var reuseOpenApi = preview && cacheable && snapshot is not null && configurationHash == configHash
            && previewOpenApiStamp == openApiStamp;
        var firstOpenApi = active.Count;
        if (reuseOpenApi)
            active.AddRange(previewOpenApiPages);
        foreach (var path in reuseOpenApi ? [] : site.Api.OpenApi)
        {
            try
            {
                foreach (var member in OpenApiReferenceReader.Read(Bytes("api/" + path), includeSchemas: true))
                    active.Add(OpenApiPage.Create(member, site));
            }
            catch (Exception error) when (error is ArgumentException or JsonException or InvalidOperationException or System.Xml.XmlException)
            {
                throw new InvalidDataException($"{path}: LSAPI001 {error.Message}", error);
            }
        }
        var routes = new RouteGraph(site, active);
        if (SourceRoute is not null && definitions.Count == 0)
        {
            var relativeRoot = Path.GetRelativePath(root, content).Replace('\\', '/');
            foreach (var page in pages)
                if (page is not null)
                    SourceRoute(relativeRoot, page.Path, routes[page]);
        }
        var firstMdx = active.FirstOrDefault(p => p.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase));
        var renderer = firstMdx is null ? null : site.Renderer ?? mdx
            ?? throw new InvalidDataException($"{firstMdx.Path}: Configure the MDX renderer.");
        var structure = string.Join("\n", active.Select(page => page.Path + "\0" + routes[page].PublicPath + "\0" + page.Title));
        var layoutStamp = BuildCacheStore.Key(structure);
        string? mdxStamp = null;
        MdxStage? stage = null;
        string MdxPath() => Path.Combine(state, "stages", "mdx-" + mdxStamp + ".json");
        if (renderer is not null)
        {
            var siblings = active.ToDictionary(page => Path.GetFullPath(page.Path, content), routes.EntryFor, StringComparer.Ordinal);
            var signature = new StringBuilder(CompilerVersion).Append(configHash).Append(layoutStamp);
            foreach (var page in active)
            {
                signature.Append('\0').Append(page.Description);
                if (page.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
                    signature.Append('\0').Append(hashes["c/" + page.Path]);
            }
            string Signature() => BuildCacheStore.Key(signature.ToString() +
                string.Concat(dependencies.Select(file => file.Sha256)));
            if (persist && mdxCurrent && (mdxStamp = Signature()) == prior?.MdxStamp)
                stage = BuildCacheStore.Read(MdxPath(), SiteJson.Default.MdxStage);
            if (stage is not null)
            {
                foreach (var page in stage.Pages)
                    cachedArticles.Add(page.Path, page);
            }
            else
            {
                renderer.Configure(basePath, siblings);
                await MarkdownRendering.RenderAsync(renderer, root, content,
                    site.StripLeadingH1 && site.Template.DeduplicateLeadingH1, active, token);
                if (cacheable && renderer is IBatchMarkdownRenderer batch)
                {
                    dependencies = batch.Inputs.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                    {
                        var file = new FileInfo(pair.Key);
                        return new FileStamp(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, pair.Value);
                    }).ToArray();
                    mdxStamp = Signature();
                }
            }
        }
        var pipeline = new RenderPipeline(site, routes, excerpts);
        var reuse = reuseOpenApi && !compiled && lastStructure == structure;
        var articles = new Article[active.Count];
        Parallel.For(0, active.Count, parallel, static () => new StringBuilder(), (i, _, writer) =>
        {
            var page = active[i];
            articles[i] = reuse && rendered.TryGetValue(page.Path, out var old) && ReferenceEquals(old.Source, page)
                ? old : cachedArticles.TryGetValue(page.Path, out var cached) ? cached.Restore(page, routes) : pipeline.Render(page, writer);
            return writer;
        }, static _ => { });
        var files = RenderPipeline.BaseAssets();
        if (pipeline.Sidebar is { Path: { } navigation, Data: { } navigationBytes })
            files.Add(navigation, navigationBytes);
        foreach (var key in inputs.Keys)
            if (key.StartsWith("p/", StringComparison.Ordinal))
            {
                var name = key[2..];
                var linked = name.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? null : publisher?.Reuse(name, hashes[key]);
                files.Add(name, linked ?? Bytes(key));
            }
        if (renderer is not null)
            foreach (var (name, data) in stage?.Assets ?? renderer.Assets)
            {
                RouteGraph.ValidatePath(name);
                files.Add(name, data);
            }
        var guides = articles.SelectMany(a => a.Facts.Related.Values.Select(url => (Url: url.Split('#')[0], Page: a.Source)))
            .ToLookup(pair => pair.Url, pair => new NavigationEntry(routes[pair.Page].PublicPath, pair.Page.Title, ""));
        var changedGuides = reuse && previewOpenApiPages.Length != 0
            ? articles.Where(a => !ReferenceEquals(a, rendered[a.Source.Path])
                    && !a.Facts.Related.Values.SequenceEqual(rendered[a.Source.Path].Facts.Related.Values))
                .SelectMany(a => a.Facts.Related.Values.Concat(rendered[a.Source.Path].Facts.Related.Values))
                .Select(url => url.Split('#')[0]).ToHashSet(StringComparer.Ordinal)
            : null;
        var cards = new Dictionary<string, string>();
        var urls = new List<string>();
        var html = new byte[articles.Length][];
        Dictionary<string, byte[]> index = null!;
        Parallel.Invoke(parallel, RenderPages, SavePages,
            () => index = search.Build(articles.SelectMany(a => a.Facts.Sections).ToArray(), articles.Length, searchPath, savedSearch));

        void SavePages()
        {
            if (pageRoot is null || !cacheable)
                return;
            var writeRoot = compiled ? PageRoot() : pageRoot;
            if (writeRoot != pageRoot)
                Array.Clear(pagePacks);
            if (!BuildCacheStore.PreparePages(writeRoot))
            {
                Array.Clear(pagePacks);
                return;
            }
            var destinations = pages.OfType<GuidePage>().ToDictionary(page => routes[page].PublicPath, StringComparer.Ordinal);
            var changed = articles.Where(a => a.Source.ApiSymbols is null && !cachedArticles.ContainsKey(a.Source.Path))
                .ToDictionary(a => a.Source.Path, StringComparer.Ordinal);
            Parallel.ForEach(shards, parallel, static () => new ArrayBufferWriter<byte>(), (shard, _, buffer) =>
            {
                if (pagePacks[shard.Key] is not null && shard.All(i => restored[i] is not null))
                    return buffer;
                var entries = new List<CachedArticle>(shard.Count());
                foreach (var i in shard)
                {
                    if (pages[i] is not { } source)
                        continue;
                    if (restored[i] is { } cached)
                        entries.Add(cached);
                    else
                    {
                        var page = CachedArticle.Capture(changed[source.Path], destinations);
                        if (checkedPages.Contains(source.Path))
                            page = page with { Snippets = [.. checkedPages[source.Path]], Includes = [.. includes![source.Path]] };
                        entries.Add(page);
                    }
                }
                pagePacks[shard.Key] = entries.Count == 0 ? null : BuildCacheStore.WritePages(writeRoot, shard.Key, [.. entries], buffer);
                return buffer;
            }, static _ => { });
        }

        void RenderPages() => Parallel.For(0, articles.Length, parallel, static () => new ArrayBufferWriter<byte>(), (i, _, buffer) =>
        {
            var article = articles[i];
            var route = routes[article.Source];
            html[i] = reuse && snapshot is not null && ReferenceEquals(rendered.GetValueOrDefault(article.Source.Path), article)
                && changedGuides?.Contains(route.PublicPath) != true
                ? snapshot.Preview![route.RelativeOutputPath]
                : (sameConfig && prior?.Structure == layoutStamp && cachedArticles.ContainsKey(article.Source.Path)
                    ? publisher!.Reuse(route.RelativeOutputPath) : null) ?? pipeline.Document(article, guides[route.PublicPath].Distinct(), buffer);
            return buffer;
        }, static _ => { });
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
        string? cardsStamp = null;
        if (site.Cards is not null)
        {
            cardsStamp = BuildCacheStore.Key(CompilerVersion + hashes["font"] + site.Cards.Format + site.Site.Title + "\0" + structure);
            var cardPath = Path.Combine(state, "stages", "cards-" + cardsStamp + ".json");
            if (persist && BuildCacheStore.Read(cardPath, SiteJson.Default.Artifacts) is { } saved)
                foreach (var (path, data) in saved)
                    files.Add(path, data);
            else
            {
                await Cards.RasterizeAsync(font!, site.Cards.Format, site.Site.Title, cards, files, token);
                if (persist)
                    BuildCacheStore.Write(cardPath, cards.Keys.Select(k => Path.ChangeExtension(k, site.Cards.Format))
                        .ToDictionary(k => k, k => files[k]), SiteJson.Default.Artifacts);
            }
        }
        foreach (var (key, value) in index)
            files.Add(key, value);
        files.Add("sitemap.xml", Encoding.UTF8.GetBytes("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
            string.Concat(urls.Select(url => "<url><loc>" + Html.Encode(new Uri(site.BaseUri, url).AbsoluteUri) + "</loc></url>")) + "</urlset>"));
        if (site.AgentReady || site.Okf)
            KnowledgeIndex.Write(site, routes, articles, files);
        QualityVerifier.CheckPaths(files);
        var warnings = articles.SelectMany(a => a.Warnings).ToArray();
        void Validate() => QualityVerifier.Verify(site, routes, articles, files, pipeline.Menus, token, pipeline.Sidebar.Path);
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
        if (persist)
        {
            if (mdxStamp is not null && stage is null)
            {
                var renderedMdx = articles.Where(a => a.Source.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
                    .Select(article => CachedArticle.Capture(article)).ToArray();
                BuildCacheStore.Write(MdxPath(), new MdxStage(renderedMdx, new(renderer!.Assets)), SiteJson.Default.MdxStage);
            }
            BuildCacheStore.Write(publisher!.MetadataPath,
                new StageCacheIndex(CompilerVersion, configHash, stamps, publisher.Outputs, apiStamp, cardsStamp, mdxStamp)
                {
                    Structure = layoutStamp,
                    Dependencies = hasMdx ? dependencies : [],
                    Includes = includedFiles,
                    OpenApiStamp = openApiStamp,
                    PagePacks = pagePacks,
                    Fingerprint = stamp
                }, SiteJson.Default.StageCacheIndex);
        }
        var result = new BuildOutput(output, basePath, files.Keys.Order(StringComparer.Ordinal).ToArray(), warnings, false,
            preview ? files : null, reused, sources.Length - reused,
            assetsStamp is null ? "" : AtomicPublisher.Hash(Encoding.UTF8.GetBytes(assetsStamp.ToString())));
        if (preview)
        {
            snapshot = cacheable ? result : null;
            snapshotStamp = cacheable ? stamp : null;
            previewDependencies = hasMdx ? dependencies : [];
            previewIncludes = includedFiles;
            previewApi = apiStamp;
            previewOpenApiStamp = openApiStamp;
            if (!reuseOpenApi)
                previewOpenApiPages = cacheable ? [.. active.Skip(firstOpenApi)] : [];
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
