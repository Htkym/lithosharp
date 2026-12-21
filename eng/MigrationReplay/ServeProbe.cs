using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AngleSharp.Html.Parser;
using LithoSharp;

internal static class ServeProbe
{
    internal static async Task<object> RunAsync(
        string outputRoot,
        IReadOnlyList<ServedRoute> routes,
        IReadOnlyList<ServedPage> selectedRoutes)
    {
        var routeFiles = routes.ToDictionary(route => route.PublicPath, route => route.RelativeOutputPath, StringComparer.Ordinal);
        foreach (var route in routes)
        {
            RouteGraph.ValidatePath(route.RelativeOutputPath);
            if (route.RelativeOutputPath == "index.html")
                routeFiles.Add(route.PublicPath[..^"index.html".Length], route.RelativeOutputPath);
            else if (route.PublicPath.EndsWith('/'))
                routeFiles.Add(route.PublicPath + "index.html", route.RelativeOutputPath);
        }
        using var listener = new HttpListener();
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        var origin = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(origin);
        listener.Start();
        using var stop = new CancellationTokenSource();
        var serving = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                var requestPath = context.Request.Url?.AbsolutePath ?? "/";
                if (routeFiles.TryGetValue(requestPath, out var relative))
                {
                    var filePath = Path.GetFullPath(Path.Combine(outputRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                    var prefix = Path.GetFullPath(outputRoot) + Path.DirectorySeparatorChar;
                    if (filePath.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && File.Exists(filePath))
                    {
                        var bytes = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);
                        context.Response.StatusCode = 200;
                        context.Response.ContentType = ContentType(filePath);
                        context.Response.ContentLength64 = bytes.Length;
                        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                    }
                    else
                        context.Response.StatusCode = 404;
                }
                else
                    context.Response.StatusCode = 404;
                context.Response.Close();
            }
        }, stop.Token);
        try
        {
            var originUri = new Uri(origin);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            async Task<byte[]> GetAsync(string path)
            {
                var uri = new Uri(originUri, path);
                if (uri.GetLeftPart(UriPartial.Authority) != originUri.GetLeftPart(UriPartial.Authority)
                    || path != uri.AbsolutePath || !routeFiles.ContainsKey(path))
                    throw new InvalidDataException($"Unmapped candidate route '{path}'.");
                using var response = await client.GetAsync(uri);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"Serve smoke returned {(int)response.StatusCode} for '{path}'.");
                return await response.Content.ReadAsByteArrayAsync();
            }

            var parser = new HtmlParser();
            var pages = new List<object>();
            var anchors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var navigationLinks = new HashSet<string>(StringComparer.Ordinal);
            var articleLinks = new HashSet<Uri>();
            foreach (var page in selectedRoutes)
            {
                var route = page.Route;
                var uri = new Uri(originUri, route);
                var html = System.Text.Encoding.UTF8.GetString(await GetAsync(route));
                using var document = parser.ParseDocument(html);
                var article = document.QuerySelector("article#docs-main");
                if (article is null || string.IsNullOrWhiteSpace(article.QuerySelector("h1")?.TextContent))
                    throw new InvalidDataException($"Served route '{route}' has no titled article.");
                anchors.Add(route, document.QuerySelectorAll("[id]").Select(node => node.Id!).ToHashSet(StringComparer.Ordinal));
                var navigation = document.QuerySelectorAll("#docs-sidebar a[href]");
                if (navigation.Length == 0)
                    throw new InvalidDataException($"Served route '{route}' has no navigation.");
                foreach (var link in navigation)
                {
                    var target = new Uri(uri, link.GetAttribute("href")!);
                    if (target.GetLeftPart(UriPartial.Authority) != originUri.GetLeftPart(UriPartial.Authority))
                        throw new InvalidDataException($"Unexpected external sidebar link '{target}'.");
                    navigationLinks.Add(target.AbsolutePath);
                }
                foreach (var link in article.QuerySelectorAll("a[href]"))
                {
                    var target = new Uri(uri, link.GetAttribute("href")!);
                    if (target.GetLeftPart(UriPartial.Authority) == originUri.GetLeftPart(UriPartial.Authority))
                        articleLinks.Add(target);
                }

                if (page.Kind == "blog")
                {
                    if (!DateOnly.TryParseExact(article.QuerySelector("time")?.GetAttribute("datetime"), "yyyy-MM-dd", out _))
                        throw new InvalidDataException($"Blog route '{route}' is missing a publication date.");
                    pages.Add(new { route, kind = "blog", statusCode = 200, hasArticleBody = true, hasTitleHeading = true, hasPublishDate = true });
                }
                else
                    pages.Add(new { route, kind = "doc", statusCode = 200, hasNavigation = true });
            }

            foreach (var link in navigationLinks.Concat(articleLinks.Select(link => link.AbsolutePath)).Distinct(StringComparer.Ordinal))
                await GetAsync(link);
            foreach (var link in articleLinks)
                if (link.Fragment.Length > 1 && anchors.TryGetValue(link.AbsolutePath, out var ids) &&
                    !ids.Contains(Uri.UnescapeDataString(link.Fragment[1..])))
                    throw new InvalidDataException($"Missing article anchor '{link.PathAndQuery}{link.Fragment}'.");

            var css = routes.Single(route => route.RelativeOutputPath == "assets/site.css");
            if ((await GetAsync(css.PublicPath)).Length == 0)
                throw new InvalidDataException("The shared site stylesheet was empty.");
            var asset = new { status = "passed", route = css.PublicPath, statusCode = 200 };

            var index = routes.Single(route => route.RelativeOutputPath == "search-index.json");
            using var searchJson = JsonDocument.Parse(await GetAsync(index.PublicPath));
            var mapped = new HashSet<string>(StringComparer.Ordinal);
            void VerifyEntries(JsonElement rows)
            {
                foreach (var row in rows.EnumerateArray())
                {
                    var parts = row[0].GetString()!.Split('#', 2);
                    if (parts.Length != 2 || !anchors.TryGetValue(parts[0], out var ids) ||
                        !ids.Contains(Uri.UnescapeDataString(parts[1])))
                        throw new InvalidDataException($"Broken search result '{row[0]}'.");
                    mapped.Add(parts[0]);
                }
            }
            if (searchJson.RootElement.TryGetProperty("entries", out var entries))
                VerifyEntries(entries);
            else
            {
                foreach (var section in routes.Where(route => route.RelativeOutputPath.StartsWith("search/s", StringComparison.Ordinal)
                    && route.RelativeOutputPath.EndsWith(".bin", StringComparison.Ordinal)))
                {
                    using var gzip = new GZipStream(new MemoryStream(await GetAsync(section.PublicPath)), CompressionMode.Decompress);
                    using var rows = await JsonDocument.ParseAsync(gzip);
                    VerifyEntries(rows.RootElement);
                }
            }
            if (!mapped.SetEquals(anchors.Keys))
                throw new InvalidDataException("The served search index does not cover all selected candidate pages.");
            var search = new { status = "passed", route = index.PublicPath, statusCode = 200, mappedSelectedPages = mapped.Count };

            return new { status = "passed", origin, pages, navigation = new { checkedLinks = navigationLinks.Count,
                checkedArticleLinks = articleLinks.Count, status = "passed" }, asset, search };
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            try
            {
                await serving.ConfigureAwait(false);
            }
            catch (HttpListenerException) { }
        }
    }

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".bin" => "application/octet-stream",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        _ => "text/html; charset=utf-8",
    };
}
