using System.Text.Json;
using System.Text;
using LithoSharp.Quality;

namespace LithoSharp;

internal static class QualityVerifier
{
    internal static void CheckPaths(Dictionary<string, byte[]> files)
    {
        foreach (var path in files.Keys)
            for (var end = path.IndexOf('/'); end >= 0; end = path.IndexOf('/', end + 1))
                if (files.ContainsKey(path[..end]))
                    throw new InvalidDataException($"Output '{path[..end]}' is both a file and a directory in '{path}'.");
    }

    internal static void Verify(DocsSite site, RouteGraph routes, IEnumerable<Article> articles,
        IReadOnlyDictionary<string, byte[]> output, IReadOnlyDictionary<string, PageReferences>? menus, CancellationToken token, string? navigation = null)
    {
        var byPath = articles.ToDictionary(a => routes[a.Source].RelativeOutputPath, StringComparer.Ordinal);
        var origin = site.BaseUri;
        var paths = output.Keys.ToHashSet(StringComparer.Ordinal);
        if (navigation is not null)
        {
            var groups = JsonSerializer.Deserialize(output[navigation], SiteJson.Default.SidebarLinks)
                ?? throw new InvalidDataException("Invalid navigation data.");
            foreach (var link in groups.Values.SelectMany(links => links))
                VerifyLink(origin, new(link.Url, 0), navigation);
        }
        foreach (var path in site.Theme.CssFiles)
            if (!paths.Contains(path))
                throw new InvalidDataException($"Missing stylesheet '{path}'.");
        foreach (var (path, article) in byPath)
        {
            token.ThrowIfCancellationRequested();
            if (!paths.Contains(path))
                throw new InvalidDataException($"Missing rendered page '{path}'.");
            var menu = menus?.GetValueOrDefault(path);
            if (menu is null && article.Facts.Ids.Contains("docs-sidebar"))
                throw new InvalidDataException($"{path}: LMD004 Duplicate id 'docs-sidebar'.");
            if (menu is not null && article.Facts.Ids.FirstOrDefault(menu.Ids.Contains) is { } duplicate)
                throw new InvalidDataException($"{path}: LMD004 Duplicate id '{duplicate}'.");
            var url = new Uri(origin, routes[article.Source].PublicPath);
            foreach (var link in article.Facts.Links)
                VerifyLink(url, link, path, article.Source);
        }
        if (menus is not null)
            foreach (var (path, menu) in menus.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var url = new Uri(origin, byPath.TryGetValue(path, out var article) ? routes[article.Source].PublicPath : path);
                foreach (var link in menu.Links)
                    VerifyLink(url, link, path);
            }
        foreach (var (path, bytes) in output)
        {
            if (!path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                continue;
            var url = new Uri(origin, path);
            var css = Encoding.UTF8.GetString(bytes);
            foreach (var asset in CssUrlScanner.Read(css, token, includeImports: true))
                VerifyLink(url, new(asset, 0, true), path);
        }

        bool HasAnchor(string file, string id) =>
            (byPath.ContainsKey(file) || file is "index.html" or "404.html" or "search.html") &&
            (id == "docs-main" || (byPath.TryGetValue(file, out var page) && page.Facts.Ids.Contains(id)) ||
                (menus is null ? id == "docs-sidebar" : menus.TryGetValue(file, out var nav) && nav.Ids.Contains(id)));

        void VerifyLink(Uri url, Reference link, string path, GuidePage? page = null)
        {
            if (link.Embedded && link.Value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return;
            if (link.Value.Contains('\\') || link.Value.Any(char.IsControl)
                || !Uri.TryCreate(url, link.Value, out var target) || target.Scheme is not ("http" or "https" or "mailto" or "tel"))
                throw Failure($"LMD005 Invalid URL '{link.Value}'.");
            if (target.Scheme is "http" or "https" && target.UserInfo.Length != 0)
                throw Failure("LMD002 URLs cannot contain credentials.");
            if (target.Authority != origin.Authority || target.Scheme != origin.Scheme)
                return;
            if (!target.AbsolutePath.StartsWith(origin.AbsolutePath, StringComparison.Ordinal))
                throw Failure($"LMD005 URL outside site base '{link.Value}'.");
            var file = Uri.UnescapeDataString(target.AbsolutePath[origin.AbsolutePath.Length..]);
            if (file.Length == 0 || file.EndsWith('/'))
                file += "index.html";
            if (!paths.Contains(file))
                throw Failure($"LMD005 Missing file '{link.Value}'.");
            if (target.Fragment.Length > 1 && file.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                && !HasAnchor(file, Uri.UnescapeDataString(target.Fragment[1..])))
                throw Failure($"LMD005 Missing anchor '{link.Value}'.");

            InvalidDataException Failure(string message) => new(
                $"{link.Position ?? page?.Position(Math.Max(0, link.Offset)) ?? path}: {message}");
        }
    }
}
