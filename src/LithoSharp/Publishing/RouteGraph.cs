using LithoSharp.Routing;

namespace LithoSharp;

internal sealed class RouteGraph
{
    private readonly Dictionary<string, SiteRoute> routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> symbols = new(StringComparer.Ordinal);
    private readonly DocsSite config;

    internal RouteGraph(DocsSite config, IReadOnlyList<GuidePage> pages)
    {
        this.config = config;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages)
        {
            var route = RouteFor(config, page.Path, page.Route);
            if (!names.Add(route.RelativeOutputPath) || !routes.TryAdd(page.Path, route))
                throw new InvalidDataException($"{page.Path}: Duplicate route '{route.PublicPath}'.");
            if (page.ApiSymbols is not null)
                foreach (var (symbol, id) in page.ApiSymbols)
                {
                    var url = route.PublicPath + (id.Length > 0 ? "#" + id : "");
                    if (!symbols.TryAdd(symbol, url) && symbols[symbol] != url)
                        symbols[symbol] = "";
                }
        }
        Entries = pages.Select(p => new NavigationEntry(this[p].PublicPath, p.Title,
            p.Path.Contains('/') ? p.Path[..p.Path.IndexOf('/')] : config.Site.Title)
        { Description = p.Description }).ToArray();
    }

    internal Uri Origin => config.BaseUri;
    internal IReadOnlyList<NavigationEntry> Entries { get; }
    internal SiteRoute this[GuidePage page] => routes[page.Path];
    internal bool SiteHasApi => symbols.Count > 0;
    internal string? Symbol(string name) => symbols.TryGetValue(name, out var url) && url.Length > 0 ? url : null;

    internal static SiteRoute RouteFor(DocsSite config, string sourcePath, string? customRoute)
    {
        var path = customRoute?.TrimStart('/') ?? Path.ChangeExtension(sourcePath, null);
        var prefix = config.RoutePrefix.Trim('/');
        if (prefix.Length != 0)
            path = prefix + "/" + path;
        return path.EndsWith('/') || config.UrlStyle == "clean" && !path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? SiteRoute.ForDirectoryIndex(path.TrimEnd('/'), config.Site.BaseUrl)
            : SiteRoute.ForFile(path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? path : path + ".html", config.Site.BaseUrl);
    }

    internal static void ValidatePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\\') || value.StartsWith('/') ||
            value.Split('/').Any(part => part is "" or "." or ".." || part.StartsWith(".lithosharp", StringComparison.OrdinalIgnoreCase))
            || SiteRoute.ForFile(value).RelativeOutputPath != value)
            throw new InvalidDataException($"Unsafe or noncanonical path '{value}'.");
    }

    internal string Link(GuidePage page, string value, int offset)
    {
        var link = value.Trim();
        if (link.Any(char.IsControl) || link.Contains('\\'))
            throw new InvalidDataException($"{page.Position(offset)}: LMD002 Unsafe URL '{value}'.");
        if (link.StartsWith("//", StringComparison.Ordinal))
            return link;
        if (!link.StartsWith('/') && Uri.TryCreate(link, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme is not ("https" or "http" or "mailto" or "tel"))
                throw new InvalidDataException($"{page.Position(offset)}: LMD002 Unsafe URL '{value}'.");
            return link;
        }
        var end = link.AsSpan().IndexOfAny('?', '#');
        var target = end < 0 ? link : link[..end];
        if (target.Length == 0)
        {
            if (link.StartsWith('#') && page.Document?.ResolveAnchor(link) is { } heading
                && page.OldIds.TryGetValue(heading.Slug, out var id))
                return "#" + id;
            return link;
        }
        if (config.RewriteRelativeMarkdownLinks && !target.StartsWith('/') &&
            Path.GetExtension(target).ToLowerInvariant() is ".md" or ".mdx")
        {
            var origin = new Uri("https://content.invalid/root/" + page.Path);
            var path = new Uri(origin, target).AbsolutePath;
            if (!path.StartsWith("/root/", StringComparison.Ordinal)
                || !routes.TryGetValue(Uri.UnescapeDataString(path[6..]), out var destination))
                throw new InvalidDataException($"{page.Position(offset)}: LMD003 Missing document '{target}'.");
            return destination.PublicPath + link[target.Length..];
        }
        if (target.StartsWith('/') && !target.StartsWith(config.BaseUri.AbsolutePath, StringComparison.Ordinal))
            return config.BaseUri.AbsolutePath + link[1..];
        return link;
    }
}
