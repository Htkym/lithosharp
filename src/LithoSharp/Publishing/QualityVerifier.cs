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
        IReadOnlyDictionary<string, byte[]> output)
    {
        var byPath = articles.ToDictionary(a => routes[a.Source].RelativeOutputPath, StringComparer.Ordinal);
        var origin = site.BaseUri;
        var paths = output.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var path in site.Theme.CssFiles)
            if (!paths.Contains(path))
                throw new InvalidDataException($"Missing stylesheet '{path}'.");
        foreach (var (path, article) in byPath)
        {
            if (!paths.Contains(path))
                throw new InvalidDataException($"Missing rendered page '{path}'.");
            var url = new Uri(origin, routes[article.Source].PublicPath);
            foreach (var link in article.Facts.Links)
            {
                if (!Uri.TryCreate(url, link.Value, out var target) || target.Scheme is not ("http" or "https" or "mailto" or "tel"))
                    throw Failure("Invalid URL");
                if (target.Scheme is "http" or "https" && target.UserInfo.Length != 0)
                    throw new InvalidDataException($"{article.Source.Position(Math.Max(0, link.Offset))}: LMD002 URLs cannot contain credentials.");
                if (target.Authority != origin.Authority || target.Scheme != origin.Scheme)
                    continue;
                if (!target.AbsolutePath.StartsWith(origin.AbsolutePath, StringComparison.Ordinal))
                    throw Failure("URL outside site base");
                var file = Uri.UnescapeDataString(target.AbsolutePath[origin.AbsolutePath.Length..]);
                if (file.Length == 0 || file.EndsWith('/'))
                    file += "index.html";
                if (!paths.Contains(file))
                    throw Failure("Missing file");
                if (target.Fragment.Length > 1 && file.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                    && (!byPath.TryGetValue(file, out var destination)
                        || !destination.Facts.Ids.Contains(Uri.UnescapeDataString(target.Fragment[1..]))))
                    throw Failure("Missing anchor");

                InvalidDataException Failure(string reason) => new(
                    $"{article.Source.Position(Math.Max(0, link.Offset))}: LMD005 {reason} '{link.Value}'.");
            }
        }
    }
}
