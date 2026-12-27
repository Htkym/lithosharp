using LithoSharp.Routing;

namespace LithoSharp;

internal sealed class RouteGraph
{
    private readonly Dictionary<string, SiteRoute> routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> symbols = new(StringComparer.Ordinal);
    private readonly DocsSite config;
    private readonly Dictionary<string, NavigationEntry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (SiteLocale Locale, string Key)> localized = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Locale, string Key), string> translations = new();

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
        var ordered = new List<NavigationEntry>(pages.Count);
        var unmapped = pages.ToDictionary(p => p.Path, StringComparer.Ordinal);
        foreach (var group in config.Sidebar)
        {
            foreach (var path in group.Pages)
            {
                var key = path.TrimStart('/');
                if (!unmapped.ContainsKey(key) && group.Prefix?.Trim('/') is { Length: > 0 } parent)
                    key = parent + "/" + key;
                if (!unmapped.TryGetValue(key, out var page))
                    throw new InvalidDataException($"Unknown or duplicate sidebar page '{path}'.");
                Add(page, group.Title);
            }
            if (group.Prefix is not null)
                foreach (var page in pages)
                    if (unmapped.ContainsKey(page.Path) && InPrefix(page.Path, group.Prefix.Trim('/')))
                        Add(page, group.Title);
        }
        foreach (var page in pages)
            if (unmapped.ContainsKey(page.Path))
                Add(page, page.Path.Contains('/') ? page.Path[..page.Path.IndexOf('/')] : config.Site.Title);
        Entries = ordered;
        if (config.Locales.Length > 0)
        {
            var locales = config.Locales.OrderByDescending(locale => locale.Prefix.Trim('/').Length).ToArray();
            foreach (var page in pages)
            {
                var locale = locales.FirstOrDefault(l => InPrefix(page.Path, l.Prefix.Trim('/')));
                if (locale is null)
                    continue;
                var prefix = locale.Prefix.Trim('/');
                var key = prefix.Length == 0 ? page.Path : page.Path[(prefix.Length + 1)..];
                var url = this[page].PublicPath;
                localized[url] = (locale, key);
                translations[(locale.Code, key)] = url;
            }
        }

        void Add(GuidePage page, string group)
        {
            unmapped.Remove(page.Path);
            var entry = new NavigationEntry(this[page].PublicPath, page.Title, group) { Description = page.Description };
            ordered.Add(entry);
            entries.Add(page.Path, entry);
        }

        static bool InPrefix(string path, string prefix) => prefix.Length == 0 || path.StartsWith(prefix + "/", StringComparison.Ordinal);
    }

    internal NavigationEntry EntryFor(GuidePage page) => entries[page.Path];
    internal string? Language(string url) => localized.GetValueOrDefault(url).Locale?.Code;

    internal IEnumerable<(SiteLocale Locale, string Url)> Alternates(string url)
    {
        if (config.Locales.Length < 2 || !localized.TryGetValue(url, out var current))
            yield break;
        foreach (var locale in config.Locales)
            if (translations.TryGetValue((locale.Code, current.Key), out var target))
                yield return (locale, target);
    }

    internal Uri Origin => config.BaseUri;
    internal bool ExportKnowledge => config.Okf;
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
        var route = path.EndsWith('/') || config.UrlStyle == "clean" && !path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? SiteRoute.ForDirectoryIndex(path.TrimEnd('/'), config.Site.BaseUrl)
            : SiteRoute.ForFile(path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? path : path + ".html", config.Site.BaseUrl);
        return config.Okf && route.RelativeOutputPath.Equals("knowledge/index.html", StringComparison.OrdinalIgnoreCase)
            ? SiteRoute.ForDirectoryIndex("knowledge/index", config.Site.BaseUrl) : route;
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
                && page.AliasTarget(heading.Slug) is { } id)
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
