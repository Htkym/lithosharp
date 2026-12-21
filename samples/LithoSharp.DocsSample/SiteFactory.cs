using LithoSharp;
using LithoSharp.Content;
using LithoSharp.Pages;

public sealed class DocsSampleFactory : ISiteFactory
{
    public async Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        var root = context.ProjectDirectory;
        var loader = MarkdownContentCollectionLoader<ArticleFrontMatter>.FromCatalog(
            GeneratedArticles.Catalog, root,
            entry => new PageMetadata(entry.FrontMatter.Title, entry.FrontMatter.Summary,
                entry.FrontMatter.Draft, entry.FrontMatter.PublishedFrom, environments: entry.FrontMatter.Environments),
            GeneratedArticles.Binder);
        var result = await loader.LoadAsync(cancellationToken);
        if (!result.IsSuccess || result.Collection is null)
            throw new InvalidDataException(string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var content = Path.Combine(root, "content");
        var pages = new List<GuideSource>();
        foreach (var file in Directory.EnumerateFiles(content, "*.md", SearchOption.AllDirectories))
            pages.Add(new(Path.GetRelativePath(content, file).Replace('\\', '/'), await File.ReadAllTextAsync(file, cancellationToken)));
        pages.AddRange(result.Collection.ToPages(entry => entry.Body, DateTimeOffset.Parse("2026-09-08T00:00:00Z")));
        return new DocsSite
        {
            Site = new() { Title = "LithoSharp Docs Sample" },
            Template = new() { EnableHeaderSearch = true, ShowTopicCards = true },
            Pages = pages,
            Component = DocsSampleComponents.Render
        };
    }
}
