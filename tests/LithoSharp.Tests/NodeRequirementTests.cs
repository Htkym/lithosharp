using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.Mdx;
using LithoSharp.Routing;

namespace LithoSharp.Tests;

/// <summary>
/// R23: installation media varies, so Markdown-only sites must build with no
/// Node.js on PATH, while MDX sites must fail with a missing-dependency
/// diagnostic instead of an execution crash.
/// </summary>
[NotInParallel]
public sealed class NodeRequirementTests
{
    [Test]
    public async Task MarkdownOnlySiteBuildsWithoutNodeOnPath()
    {
        using var workspace = new TemporaryWorkspace();
        var source = Path.Combine(workspace.Root, "content");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "intro.md"), "---\ntitle: Intro\n---\n# Intro\n");
        var emptyBin = Path.Combine(workspace.Root, "empty-bin");
        Directory.CreateDirectory(emptyBin);
        var previous = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", emptyBin);
        try
        {
            await new DocsSite { RoutePrefix = "guide", UrlStyle = "clean" }.BuildAsync(workspace.Root);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(workspace.Root, "dist", "guide/intro/index.html"))).Contains("Intro");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previous);
        }
    }

    [Test]
    public async Task MdxSiteWithoutNodeReportsMissingDependency()
    {
        using var workspace = new TemporaryWorkspace();
        var content = Directory.CreateDirectory(Path.Combine(workspace.Root, "content"));
        await File.WriteAllTextAsync(Path.Combine(content.FullName, "hello.mdx"), "# Hello");
        await using var renderer = new MdxRenderer(WorkerDirectory(), Path.Combine(workspace.Root, "no-such-node"));
        var site = new DocsSite { Renderer = renderer };
        var exception = await Assert.That(() => site.BuildAsync(workspace.Root)).Throws<IOException>();
        await Assert.That(exception!.Message).Contains("LSMDX002");
    }

    private static string WorkerDirectory()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "LithoSharp.slnx")))
                return Path.Combine(path.FullName, "src", "LithoSharp.Mdx", "worker");
        throw new DirectoryNotFoundException("The MDX integration fixture requires the repository's restored worker.");
    }
}
