using LithoSharp;
using LithoSharp.Mdx;

public sealed class MdxSampleFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DocsSite
        {
            Site = new() { Title = "LithoSharp MDX" },
            RoutePrefix = "guide",
            UrlStyle = "clean",
            Renderer = new MdxRenderer(Path.GetFullPath("../../src/LithoSharp.Mdx/worker", context.ProjectDirectory))
        });
}
