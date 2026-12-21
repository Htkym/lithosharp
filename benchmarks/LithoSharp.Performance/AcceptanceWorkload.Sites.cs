#if MAJOR_ACCEPTANCE_BENCHMARK
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Images;
using LithoSharp.Pages;
using LithoSharp.Routing;

namespace LithoSharp.Performance;

internal static partial class AcceptanceWorkload
{
    private static async Task Images(string root, int iteration)
    {
        var canvas = RgbaImage.Create(1920, 1080, 40, 80, 120);
        var logo = RgbaImage.Create(512, 256, 255, 32, 16, 128);
        var png = PngCodec.Encode(canvas);
        var identity = Convert.ToHexStringLower(SHA256.HashData(png));
        await Measure("png-decode", iteration, identity, () =>
        {
            var decoded = PngCodec.Decode(png);
            if (decoded.Width != 1920 || decoded.Height != 1080) throw new InvalidOperationException("PNG dimensions changed.");
            return Task.FromResult<object>(new { inputBytes = png.Length, decoded.Width, decoded.Height, profile = PngCodec.Profile });
        });
        await Measure("png-encode", iteration, identity, () => Task.FromResult<object>(new { outputBytes = PngCodec.Encode(canvas).Length, profile = PngCodec.Profile }));
        await Measure("image-resize", iteration, identity, () =>
        {
            var resized = canvas.Resize(640);
            if (resized.Height != 360) throw new InvalidOperationException("Resize aspect ratio changed.");
            return Task.FromResult<object>(new { resized.Width, resized.Height, profile = RgbaImage.ProcessingProfile });
        });
        await Measure("image-composite", iteration, identity, () =>
        {
            var target = new RgbaImage(canvas.Width, canvas.Height, canvas.Pixels.Span);
            target.Composite(logo, 128, 128);
            return Task.FromResult<object>(new { target.Width, target.Height, profile = RgbaImage.ProcessingProfile, scope = "canvas copy and source-over composition" });
        });
        var imageRoot = Path.Combine(root, "public", "images");
        Directory.CreateDirectory(imageRoot);
        Directory.CreateDirectory(Path.Combine(root, "content"));
        await File.WriteAllTextAsync(Path.Combine(root, "content", "index.md"), "# Images");
        var config = Path.Combine(root, "lithosharp.json");
        await File.WriteAllTextAsync(config, """{"site":{"baseUrl":"https://example.test/sub/"}}""");
        var copy = Path.Combine(imageRoot, "copied.webp");
        var variant = Path.Combine(imageRoot, "small.png");
        foreach (var name in new[] { "image-site-none", "image-site-copy", "image-site-png-miss", "image-site-png-hit" })
        {
            if (name == "image-site-copy")
                await File.WriteAllTextAsync(copy, "opaque pass-through fixture");
            if (name == "image-site-png-miss")
                File.Delete(copy);
            await Measure(name, iteration, identity, async () =>
            {
                if (name == "image-site-png-miss")
                    await File.WriteAllBytesAsync(variant, PngCodec.Encode(canvas.Resize(640)));
                var result = await new SiteBuild().RunAsync(new(config), default);
                if (result.Cached != (name == "image-site-png-hit"))
                    throw new InvalidOperationException($"Unexpected publication cache state for {name}.");
                var published = result.Files.Where(path => path.StartsWith("images/", StringComparison.Ordinal)).ToArray();
                if (published.Length != (name == "image-site-none" ? 0 : 1))
                    throw new InvalidOperationException("Unexpected image count.");
                foreach (var path in published)
                    if (BenchmarkIdentity.Hash(Path.Combine(result.Directory, path)) != BenchmarkIdentity.Hash(Path.Combine(root, "public", path)))
                        throw new InvalidDataException("The published image differs from its public source.");
                return new
                {
                    result.Cached,
                    resizeAndEncode = name == "image-site-png-miss",
                    scope = "The author prepares the PNG on the first pass. The subsequent build checks the published file cache.",
                    outputBytes = result.Files.Sum(file => new FileInfo(Path.Combine(result.Directory, file)).Length)
                };
            });
        }
    }

    private static async Task Site(string root, int count, int iteration)
    {
        var corpus = Path.Combine(root, "content"); Directory.CreateDirectory(corpus);
        for (var index = 0; index < count; index++)
            await File.WriteAllTextAsync(Path.Combine(corpus, $"page-{index:D5}.md"),
                $"---\ntitle: Page {index}\nsummary: Present summary\n---\n# Page {index}\n\nBody.\n\n:::component name=\"badge\" text=\"Shared\"\n:::\n");
        var schemaRevision = 1;
        var componentRevision = 1;
        var compiler = new SiteBuild(preview: true);
        var footer = "";
        foreach (var name in new[] { "site-first", "site-warm-cache", "site-no-change", "site-body", "site-layout", "site-shared-schema", "site-shared-component" })
        {
            if (name == "site-body")
                await File.AppendAllTextAsync(Path.Combine(corpus, "page-00000.md"), "\nChanged body.\n");
            if (name == "site-layout")
                footer = "New layout";
            if (name == "site-shared-schema")
                schemaRevision++;
            if (name == "site-shared-component")
                componentRevision++;
            var corpusIdentity = Hash(string.Join('\n', Directory.EnumerateFiles(corpus).Order(StringComparer.Ordinal)
                .Select(file => Path.GetRelativePath(corpus, file) + ":" + BenchmarkIdentity.Hash(file))));
            var fingerprint = $"{schemaRevision}:{componentRevision}:{footer}:{corpusIdentity}";
            await Measure(name, iteration, fingerprint, async () =>
            {
                var load = Stopwatch.StartNew();
                var binder = new FrontBinder(schemaRevision);
                var loaded = await new MarkdownContentCollectionLoader<Front>(new("acceptance-docs"), corpus,
                    entry => SiteRoute.ForFile(entry.Id.Value.Replace(".md", ".html", StringComparison.Ordinal)),
                    entry => new PageMetadata(schemaRevision == 1 ? entry.FrontMatter.Title :
                        $"{entry.FrontMatter.Title} {entry.FrontMatter.Summary}"), binder).LoadAsync();
                if (!loaded.IsSuccess || loaded.Collection?.Entries.Count != count)
                    throw new InvalidOperationException("Acceptance Docs input failed: " + string.Join("; ", loaded.Diagnostics.Select(d => d.Message)));
                var site = new DocsSite
                {
                    Site = new() { BaseUrl = "https://example.test/" },
                    Pages = loaded.Collection.ToPages(entry => entry.Body, CorpusGenerator.BuildTimestamp).ToArray(),
                    Footer = footer,
                    Component = (tag, props) => tag == "badge" && props["text"] is string text
                        ? new HtmlNode("span", text).With(("class", $"badge-{componentRevision}"))
                        : throw new InvalidOperationException($"Unexpected component: {tag}.")
                };
                load.Stop();
                var generate = Stopwatch.StartNew();
                var result = await compiler.RunAsync(new(Path.Combine(root, "lithosharp.json"), Definition: site), default);
                generate.Stop();
                var expected = name switch { "site-first" or "site-shared-schema" => count, "site-body" => 1, _ => 0 };
                if (result.ParsedPages != expected || result.ReusedPages + result.ParsedPages != count)
                    throw new InvalidOperationException($"Unexpected page reuse for {name}: {result.ParsedPages} parsed.");
                var html = Encoding.UTF8.GetString(result.Preview!["page-00000.html"]);
                if (!html.Contains($"badge-{componentRevision}", StringComparison.Ordinal) ||
                    !html.Contains(footer, StringComparison.Ordinal) ||
                    schemaRevision > 1 && !html.Contains("Present summary", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Stale HTML after {name}.");
                return new
                {
                    inputLoadMilliseconds = load.Elapsed.TotalMilliseconds, generationMilliseconds = generate.Elapsed.TotalMilliseconds,
                    scope = "Typed input binding and in-memory preview generation with quality verification.",
                    schemaRevision, componentRevision, qualityEnabled = true,
                    cacheHitCount = result.ReusedPages, cacheMissCount = result.ParsedPages,
                    artifactCount = result.Files.Length
                };
            });
        }
    }

    private static async Task Factory(BenchmarkArguments arguments, string root, int iteration)
    {
        if (arguments.FactoryAssembly is null || arguments.FactoryDirectory is null)
            throw new ArgumentException("Factory acceptance requires explicit --factory-assembly and --factory-directory.");
        var path = Path.GetFullPath(arguments.FactoryAssembly);
        var directory = Path.GetFullPath(arguments.FactoryDirectory);
        var resolver = new AssemblyDependencyResolver(path);
        Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
        {
            var dependency = resolver.ResolveAssemblyToPath(name);
            return dependency is null ? null : context.LoadFromAssemblyPath(dependency);
        }
        AssemblyLoadContext.Default.Resolving += Resolve;
        DocsSite? definition = null;
        try
        {
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            var type = assembly.GetExportedTypes().Single(candidate => candidate is { IsClass: true, IsAbstract: false }
                && typeof(ISiteFactory).IsAssignableFrom(candidate) && candidate.GetConstructor(Type.EmptyTypes) is not null);
            var factory = (ISiteFactory)Activator.CreateInstance(type)!;
            await Measure("factory-create", iteration, BenchmarkIdentity.Hash(path)!, async () =>
            {
                definition = await factory.CreateAsync(new SiteFactoryContext(directory));
                return new { factory = BenchmarkIdentity.AssemblyIdentity(assembly), pages = definition.Pages.Count,
                    assets = definition.Assets.Count, definition.Site.Title };
            });
            var compiler = new SiteBuild();
            foreach (var name in new[] { "factory-site-first", "factory-site-warm-cache", "factory-site-no-change" })
            {
                if (name == "factory-site-warm-cache")
                    compiler = new SiteBuild();
                await Measure(name, iteration, BenchmarkIdentity.Hash(path)!, async () =>
                {
                    var config = Path.Combine(directory, "lithosharp.json");
                    var result = await compiler.RunAsync(new(config, Path.Combine(root, "site"), Path.Combine(root, "state"),
                        Definition: definition), default);
                    if (!result.Files.Contains("index.html") || result.Files.Length < definition!.Pages.Count)
                        throw new InvalidOperationException($"Incomplete factory output for {name}.");
                    return new
                    {
                        pages = definition.Pages.Count, artifactCount = result.Files.Length, result.Cached,
                        result.ReusedPages, result.ParsedPages, qualityConfigured = true,
                        scope = "Factory definition retained across full, verified disk builds."
                    };
                });
            }
        }
        finally
        {
            definition = null;
            AssemblyLoadContext.Default.Resolving -= Resolve;
        }
        await Measure("factory-after-dispose", iteration, BenchmarkIdentity.Hash(path)!, () => Task.FromResult<object>(new
        { retainedContext = "Site definition released and resolver detached. The default assembly load context remains live." }));
    }

    public sealed class Front { public required string Title { get; init; } public string? Summary { get; init; } }
    private sealed class FrontBinder(int revision) : IContentFrontMatterBinder<Front>, IContentFrontMatterSchemaProvider
    {
        private readonly ReflectionContentFrontMatterBinder<Front> binder = new();
        public string SchemaJson => "{\"x-lithosharp-schemaVersion\":\"1.0\",\"$ref\":\"#/$defs/Front\",\"$defs\":{\"Front\":{\"type\":\"object\",\"properties\":{\"title\":{\"type\":\"string\"},\"summary\":{\"type\":\"string\"}},\"required\":[\"title\"" + (revision > 1 ? ",\"summary\"" : "") + "]}}}";
        public ContentParseResult<Front> Bind(IReadOnlyDictionary<string, object?> values, SiteSourceLocation? sourceLocation = null)
        {
            var result = binder.Bind(values, sourceLocation);
            return revision > 1 && result.IsSuccess && string.IsNullOrEmpty(result.Value!.Summary)
                ? ContentParseResult<Front>.Failure([new(ContentFrontMatterDiagnosticIds.MissingRequiredField, SiteDiagnosticSeverity.Error, "Summary is required.", sourceLocation)]) : result;
        }
    }
}
#endif
