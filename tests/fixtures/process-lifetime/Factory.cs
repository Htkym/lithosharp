using System.Globalization;
using LithoSharp;
using LithoSharp.Mdx;

public sealed class Factory : ISiteFactory
{
    private readonly string instance = Guid.NewGuid().ToString("N");

    public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = Environment.GetEnvironmentVariable("LITHOSHARP_PROCESS_FIXTURE")!;
        var marker = Path.Combine(root, "host.pid");
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker + ".tmp", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            File.Move(marker + ".tmp", marker);
        }
        Console.WriteLine("fixture stdout");
        Console.Error.WriteLine("fixture stderr");
        return Task.FromResult(new DocsSite
        {
            Site = new() { Title = "Process fixture", BaseUrl = "https://example.test/" },
            Pages = [new("fixture.mdx", "# Fixture")],
            Renderer = new MdxRenderer(root),
            Footer = instance
        });
    }
}
