using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp;

internal static class BrowserDemo
{
    private const string BaseUrl = "https://example.test/sub/";

    internal static async Task BuildAsync(string root)
    {
        var plain = MdxSampleFactory.Create(root);
        await using var plainRenderer = plain.Renderer as IAsyncDisposable;
        plain.Site.BaseUrl = BaseUrl;
        plain.OutputDir = ".artifacts/plain";
        await plain.BuildAsync(root);

        foreach (var name in new[] { "current", "next", "retired" })
        {
            var assets = new Dictionary<string, byte[]>();
            var site = MdxSampleFactory.Create(root, assets, name == "retired" ? null : Navigation);
            await using var renderer = site.Renderer as IAsyncDisposable;
            site.Site.BaseUrl = BaseUrl;
            if (name == "retired")
                assets["sw.js"] = await File.ReadAllBytesAsync(Path.Combine(root, "Browser", "retire.js"));
            else
            {
                if (name == "next")
                    site.Site.Title += " — Next revision";
                assets["demo.js"] = await File.ReadAllBytesAsync(Path.Combine(root, "Browser", "demo.js"));
                site.OutputDir = ".artifacts/stage";
                var files = await site.BuildAsync(root);
                var manifest = JsonSerializer.Serialize(files.Order(StringComparer.Ordinal).Select(path => new
                {
                    url = path == "index.html" || path.EndsWith("/index.html", StringComparison.Ordinal)
                        ? "./" + path[..^"index.html".Length] : "./" + path,
                    integrity = "sha256-" + Convert.ToBase64String(SHA256.HashData(
                        File.ReadAllBytes(Path.Combine(root, site.OutputDir, path))))
                }));
                var worker = await File.ReadAllTextAsync(Path.Combine(root, "Browser", "offline.js"));
                var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest + worker)));
                assets["sw.js"] = Encoding.UTF8.GetBytes($"const manifest = {manifest}, version = '{version}';\n{worker}");
            }
            site.OutputDir = ".artifacts/" + name;
            await site.BuildAsync(root);
        }
    }

    private static HtmlNode Navigation(NavigationContext context) =>
        HtmlNode.Element("nav", [
            .. context.Entries.Select(entry => new HtmlNode("a", entry.Title).With(("href", entry.Url))),
            new HtmlNode("button", "Allow page views").With(("type", "button"), ("data-consent", ""),
                ("aria-pressed", "false"), ("hidden", "")),
            new HtmlNode("button", "Load new version").With(("type", "button"), ("data-ls-update", ""), ("hidden", "")),
            new HtmlNode("script").With(("type", "module"), ("src", new Uri(BaseUrl).AbsolutePath + "demo.js"))
        ]).With(("class", "docs-nav"), ("id", "docs-sidebar"), ("data-docs-sidebar", ""), ("aria-label", "MDX examples"));
}
