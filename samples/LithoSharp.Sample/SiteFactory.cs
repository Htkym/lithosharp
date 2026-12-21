using LithoSharp;

public sealed class BlogSampleFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DocsSite
        {
            Site = new() { Title = "LithoSharp Blog Sample" },
            Template = new BlogSiteTemplate { EnableHeaderSearch = true }
        });
}
