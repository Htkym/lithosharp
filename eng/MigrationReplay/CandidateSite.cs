using System.Globalization;
using System.Text.Json;
using LithoSharp;
using LithoSharp.Content.Compilation;
using LithoSharp.Documentation;
using LithoSharp.Mdx;
using LithoSharp.Routing;

internal sealed record CandidatePage(string Route, string SourcePath, string Kind, GuideSource Source);

internal sealed record CandidateSite(CandidatePage[] Pages, ServedRoute[] Routes, string[] Warnings,
    int CompiledModules, int RenderedPages)
{
    internal static async Task<CandidateSite> BuildAsync(ReplayConfig config, DocusaurusMigrationReport original,
        DocusaurusMigrationReport candidate, IReadOnlyList<RouteSource> selected)
    {
        var root = Path.GetFullPath(config.CandidateSourceDirectory);
        var basePath = SiteRoute.ForDirectoryIndex("", config.BaseUrl).PublicPath;
        var timestamp = DateTimeOffset.Parse(config.BuildTimestamp, CultureInfo.InvariantCulture);
        var authors = candidate.Manifest.BlogAuthors.ToDictionary(author => author.Id, author => author.Name, StringComparer.Ordinal);
        var pages = new List<CandidatePage>();
        foreach (var item in selected)
        {
            var path = original.Files.Single(file => file.SourcePath == item.SourcePath).ConvertedPath!;
            var file = candidate.Files.SingleOrDefault(entry => entry.SourcePath == path);
            if (file?.Verdict is not (MigrationVerdict.Automatic or MigrationVerdict.Convertible)
                || file.ComponentChanges.Count != 0)
                throw new InvalidDataException($"The converted source '{path}' needs manual review.");
            var route = candidate.ConvertedRoutes.Single(entry => entry.SourceFile == file.ConvertedPath);
            if (!route.Route.StartsWith(basePath, StringComparison.Ordinal))
                throw new InvalidDataException($"Candidate route '{route.Route}' is outside '{basePath}'.");
            var markdown = await File.ReadAllTextAsync(Path.Combine(root, "content", path));
            var source = new GuideSource(path, markdown)
            {
                Route = route.Route[basePath.Length..],
                Language = item.Locale ?? config.DefaultLocale,
                Appendix = route.Kind == "blog" ? BlogMetadata(path, markdown, timestamp, authors) : null
            };
            pages.Add(new(route.Route, item.SourcePath!, route.Kind, source));
        }

        var compiled = 0;
        var rendered = 0;
        void Observe(JsonElement response, double _)
        {
            var work = response.GetProperty("metrics").GetProperty("workMetrics");
            if (!work.GetProperty("complete").GetBoolean())
                throw new InvalidDataException("The MDX worker returned incomplete work counters.");
            compiled += work.GetProperty("compiledModules").GetInt32();
            rendered += work.GetProperty("renderedPages").GetInt32();
        }

        var site = new DocsSite
        {
            Site = new() { BaseUrl = config.BaseUrl, Title = config.SiteId, Language = config.DefaultLocale },
            Template = new() { EnableHeaderSearch = true },
            Pages = pages.Select(page => page.Source).ToArray(),
            Blog = pages.Any(page => page.Kind == "blog"),
            UrlStyle = "clean",
            OutputDir = Path.GetFullPath(config.CandidateOutputDirectory),
            Renderer = new MdxRenderer(config.WorkerDirectory) { ObserveWorker = Observe }
        };
        await using var renderer = site.Renderer as IAsyncDisposable;
        var build = await new SiteBuild(mdx: site.Renderer).RunAsync(
            new(Path.Combine(root, "lithosharp.json"), Definition: site), CancellationToken.None);
        var routes = build.Files.Select(path => FromOutput(path, config.BaseUrl)).ToArray();
        var missing = pages.Select(page => page.Route).Except(routes.Select(route => route.PublicPath), StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("The generated candidate omitted selected routes: " + string.Join(", ", missing));
        return new(pages.OrderBy(page => page.Route, StringComparer.Ordinal).ToArray(), routes, build.Warnings, compiled, rendered);
    }

    private static ServedRoute FromOutput(string path, string baseUrl)
    {
        var route = path.EndsWith("/index.html", StringComparison.Ordinal)
            ? SiteRoute.ForDirectoryIndex(path[..^"/index.html".Length], baseUrl)
            : SiteRoute.ForFile(path, baseUrl);
        return new(route.PublicPath, path);
    }

    private static HtmlNode BlogMetadata(string path, string markdown, DateTimeOffset timestamp,
        IReadOnlyDictionary<string, string> authors)
    {
        var header = FrontMatterSplitter.TrySplit(markdown, default);
        var values = ContentLoader.Metadata(header.Yaml, path, default);
        DateTimeOffset Date(string name) => DateTimeOffset.TryParse(values.GetValueOrDefault(name) as string,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value
            : throw new InvalidDataException($"{path}: expected a valid {name}.");
        var published = Date("date");
        if (published > timestamp || values.ContainsKey("publish_until") && Date("publish_until") <= timestamp)
            throw new InvalidDataException($"{path}: outside the publication window at {timestamp:O}.");
        var date = published.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var children = new List<HtmlNode> { new HtmlNode("time", date).With(("datetime", date)) };
        var byline = values.GetValueOrDefault("authors");
        IEnumerable<string> ids = byline is IEnumerable<object?> sequence ? sequence.OfType<string>() : byline is string id ? [id] : [];
        foreach (var author in ids)
            children.Add(new HtmlNode("span", authors[author]));
        return HtmlNode.Element("footer", children.ToArray());
    }
}
