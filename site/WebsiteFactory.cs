using System.Reflection;
using LithoSharp;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Pages;

public sealed class WebsiteFactory : ISiteFactory
{
    public async Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        var root = context.ProjectDirectory;
        var baseUrl = (Environment.GetEnvironmentVariable("LITHOSHARP_WEBSITE_URL") ?? "https://example.invalid/").TrimEnd('/') + "/";
        var material = Environment.GetEnvironmentVariable("LITHOSHARP_WEBSITE_MATERIAL");
        var output = typeof(WebsiteFactory).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "WebsiteOutput").Value!;
        var pages = new List<GuideSource>
        {
            new("index.md", File.ReadAllText(Path.Combine(root, "index.md"))) { Route = "index.html", Language = "en" }
        };
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var folder in new[] { "content", "knowledge" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.GetRelativePath(root, file).Replace('\\', '/');
                var route = folder == "knowledge" ? Path.ChangeExtension(path, ".html")
                    : Path.ChangeExtension(path["content/".Length..], null) + "/";
                pages.Add(new(path, File.ReadAllText(file))
                {
                    Route = route, Language = path.Contains("/ja/") ? "ja" : "en",
                    AnchorAliases = path == "content/en/features.md" ? new Dictionary<string, string>
                    {
                        ["add-components-when-plain-markdown-is-not-enough"] = "components-in-markdown",
                        ["check-the-output-not-just-the-source"] = "verify-the-published-files"
                    } : new Dictionary<string, string>()
                });
            }
        }
        var loaded = await MarkdownContentCollectionLoader<ExampleFrontMatter>.FromCatalog(
            GeneratedExamples.Catalog, root, entry => new PageMetadata(entry.FrontMatter.Title,
                draft: entry.FrontMatter.Status == ExampleStatus.Draft) { Language = entry.FrontMatter.Locale },
            GeneratedExamples.Binder).LoadAsync(cancellationToken);
        if (!loaded.IsSuccess || loaded.Collection is null)
            throw new InvalidDataException(string.Join("\n", loaded.Diagnostics.Select(d => d.Message)));
        pages.AddRange(loaded.Collection.ToPages(entry => entry.Body, DateTimeOffset.UnixEpoch));
        var archive = PublicDocumentation.Register(root, baseUrl, pages, assets, cancellationToken);
        var api = PublicApiDocumentation.Register(root, Path.Combine(root, "bin", output), material, pages, cancellationToken);
        var menu = new WebsiteMenu(new Uri(baseUrl).AbsolutePath, api, archive);
        return new DocsSite
        {
            Site = new SiteSettings
            {
                Title = "LithoSharp",
                Description = "Publish searchable documentation from Markdown and C#. Markdown と C# から検索できるサイトを作成します。",
                BaseUrl = baseUrl,
                Language = "en",
                TimeZone = "UTC"
            },
            Template = new() { EnableHeaderSearch = true, ShowStartLink = false },
            Footer = "LithoSharp " + WebsiteVersion.Display + " · MIT",
            Theme = new() { CssFiles = ["website.css"] },
            Pages = pages,
            Assets = assets,
            Component = WebsiteComponents.Render,
            Navigation = menu.Render
        };
    }
}
