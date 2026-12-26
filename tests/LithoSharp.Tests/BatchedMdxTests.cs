using LithoSharp.Mdx;

namespace LithoSharp.Tests;

[NotInParallel("MdxToolchain")]
public sealed class BatchedMdxTests
{
    [Test]
    public async Task DiskBuildReusesMdxUntilAnImportedPartialChanges()
    {
        using var workspace = new TemporaryWorkspace();
        var config = Path.Combine(workspace.Root, "lithosharp.json");
        File.WriteAllText(config, "{}");
        var content = Directory.CreateDirectory(Path.Combine(workspace.Root, "content")).FullName;
        var partial = Path.Combine(content, "_Part.mdx");
        var guide = Path.Combine(content, "guide.md");
        File.WriteAllText(partial, "Original");
        File.WriteAllText(guide, "# Guide");
        File.WriteAllText(Path.Combine(content, "example.mdx"), "import Part from './_Part.mdx'\n\n<Part />");
        var calls = 0;
        await using var renderer = new MdxRenderer(Worker()) { ObserveWorker = (_, _) => calls++ };
        Task<BuildOutput> Build() => new SiteBuild(mdx: renderer).RunAsync(new(config), default);
        var build = await Build();
        await Assert.That((await Build()).Cached).IsTrue();
        File.AppendAllText(guide, "\n\nText only.");
        await Assert.That((await Build()).Cached).IsFalse();
        await Assert.That(calls).IsEqualTo(1);
        var path = Path.Combine(build.Directory, "example.html");
        await Assert.That(File.ReadAllText(path)).Contains("Original");
        File.WriteAllText(partial, "Updated content");
        await Assert.That((await Build()).Cached).IsFalse();
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(File.ReadAllText(path)).Contains("Updated content");
    }

    [Test]
    public async Task MixedGuideKeepsPerPageRoutesAndHeadingsInOneWorker()
    {
        using var workspace = new TemporaryWorkspace();
        var content = Directory.CreateDirectory(Path.Combine(workspace.Root, "content")).FullName;
        var responses = new List<int>();
        await using var renderer = new MdxRenderer(Worker())
        {
            ObserveWorker = (response, _) => responses.Add(response.GetProperty("pages").GetArrayLength())
        };
        var pages = new[]
        {
            new GuideSource("intro.mdx", "# Intro\n\n[Next](./next.mdx#details)\n") { Route = "start/" },
            new GuideSource("next.mdx", "# Next\n\n## More {#details}\n\n[End](./end.md)\n") { Route = "advanced/" },
            new GuideSource("end.md", "# End\n")
        };
        foreach (var page in pages)
            await File.WriteAllTextAsync(Path.Combine(content, page.Path), page.Markdown);
        var site = new DocsSite
        {
            Site = new() { Title = "Guide", BaseUrl = "https://example.org/help/" },
            Pages = pages,
            Renderer = renderer
        };
        await site.BuildAsync(workspace.Root);
        var first = await File.ReadAllTextAsync(Path.Combine(workspace.Root, "dist/start/index.html"));
        var next = await File.ReadAllTextAsync(Path.Combine(workspace.Root, "dist/advanced/index.html"));
        await Assert.That(responses.Single()).IsEqualTo(2);
        await Assert.That(first).Contains("href=\"/help/advanced/#details\"");
        await Assert.That(next).Contains("href=\"/help/end.html\"");
        await Assert.That(next).Contains("id=\"details\"");
        await Assert.That(first).DoesNotContain("id=\"details\"");
        await Assert.That(first.Split("<h1").Length).IsEqualTo(2);
    }

    [Test]
    [Arguments("import Other from './other.mdx'\n\n<Other />", "LSMDX006")]
    [Arguments("<script>alert(1)</script>", "intro.mdx")]
    [Arguments("[Broken](./missing.md)", "intro.mdx")]
    public async Task InvalidSecondEntryRejectsTheWholeBatch(string body, string message)
    {
        using var workspace = new TemporaryWorkspace();
        var intro = Path.Combine(workspace.Root, "intro.mdx");
        var other = Path.Combine(workspace.Root, "other.mdx");
        var inputs = new Dictionary<string, string> { [other] = "Allowed content", [intro] = body };
        foreach (var (file, content) in inputs)
            await File.WriteAllTextAsync(file, content);
        await using IBatchMarkdownRenderer renderer = new MdxRenderer(Worker());
        renderer.Configure("/", new Dictionary<string, NavigationEntry>
        {
            [intro] = new("/intro.html", "Intro", ""),
            [other] = new("/other.html", "Other", "")
        });
        await Assert.That(async () => await renderer.RenderBatchAsync(workspace.Root, inputs, default))
            .Throws<InvalidDataException>().WithMessageContaining(message);
        await Assert.That(renderer.Assets.Count).IsEqualTo(0);
    }

    [Test]
    public async Task SharedPartialsRemainPrivateAndCancellationPublishesNoAssets()
    {
        using var workspace = new TemporaryWorkspace();
        var partial = Path.Combine(workspace.Root, "_Part.mdx");
        await File.WriteAllTextAsync(partial, "---\nprivate: SECRET\n---\n\n**Shared**\n");
        var inputs = new Dictionary<string, string>();
        var routes = new Dictionary<string, NavigationEntry>();
        foreach (var name in new[] { "first", "second" })
        {
            var path = Path.Combine(workspace.Root, name + ".mdx");
            inputs.Add(path, "import Part from './_Part.mdx'\n\n<Part />\n");
            routes.Add(path, new("/" + name, name, ""));
            await File.WriteAllTextAsync(path, inputs[path]);
        }
        await using IBatchMarkdownRenderer renderer = new MdxRenderer(Worker());
        renderer.Configure("/", routes);
        var result = await renderer.RenderBatchAsync(workspace.Root, inputs, default);
        foreach (var page in result.Values)
        {
            await Assert.That(page.ToHtml()).Contains("<strong>Shared</strong>");
            await Assert.That(page.ToHtml()).DoesNotContain("SECRET");
        }

        using var cancel = new CancellationTokenSource();
        await using IBatchMarkdownRenderer canceled = new MdxRenderer(Worker()) { ObserveWorker = (_, _) => cancel.Cancel() };
        canceled.Configure("/", routes);
        await Assert.That(async () => await canceled.RenderBatchAsync(workspace.Root, inputs, cancel.Token))
            .Throws<OperationCanceledException>();
        await Assert.That(canceled.Assets.Count).IsEqualTo(0);
    }

    private static string Worker()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "LithoSharp.slnx")))
                return Path.Combine(path.FullName, "src/LithoSharp.Mdx/worker");
        throw new DirectoryNotFoundException("The MDX test requires the repository worker.");
    }
}
