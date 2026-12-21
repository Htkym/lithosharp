using LithoSharp;
using LithoSharp.Mdx;

public sealed class MdxSampleFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Create(context.ProjectDirectory));

    internal static DocsSite Create(string root, Dictionary<string, byte[]>? assets = null,
        Func<NavigationContext, HtmlNode>? navigation = null) => new()
        {
            Site = new() { Title = "LithoSharp MDX" },
            RoutePrefix = "guide",
            UrlStyle = "clean",
            Theme = new() { CssFiles = ["sample.css"] },
            Assets = assets ?? [],
            Navigation = navigation,
            Renderer = new MdxRenderer(Path.GetFullPath("../../src/LithoSharp.Mdx/worker", root))
        };
}
