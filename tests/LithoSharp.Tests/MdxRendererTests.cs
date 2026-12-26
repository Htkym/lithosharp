using LithoSharp.Mdx;

namespace LithoSharp.Tests;

[NotInParallel("MdxToolchain")]
public sealed class MdxRendererTests
{
    [Test]
    public async Task TrustedMdxSharesHeadingLinkAndTextNodesWithTheSitePipeline()
    {
        using var workspace = new TemporaryWorkspace();
        var path = Path.Combine(workspace.Root, "intro.mdx");
        const string body = """
            import Part from './_Part.mdx'

            ## 手順 {#steps}

            [次へ](./next.md#first)

            <Callout title="注意">A &amp; B</Callout>

            <Tabs>
              <TabItem value="linux" label="Linux">Shell</TabItem>
              <TabItem value="windows" label="Windows">PowerShell</TabItem>
            </Tabs>

            | 項目 | 値 |
            | --- | --- |
            | 動作 | 保存 |

            <Part />
            """;
        await File.WriteAllTextAsync(path, body);
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "_Part.mdx"), "---\nprivate: SECRET\n---\n\n**Partial**\n");
        await using var renderer = new MdxRenderer(Worker());
        var routes = new Dictionary<string, NavigationEntry>
        {
            [path] = new("/docs/intro.html", "Intro", ""),
            [Path.Combine(workspace.Root, "next.md")] = new("/docs/start/", "Start", "")
        };
        renderer.Configure("/docs/", routes);
        var tree = await renderer.RenderAsync(workspace.Root, path, body, CancellationToken.None);
        var nodes = Walk(tree).ToArray();
        var anchor = nodes.Single(node => node.Tag == "a");
        await Assert.That(anchor.Attribute("href")).IsEqualTo("/docs/start/#first");
        await Assert.That(anchor.Offset).IsEqualTo(body.IndexOf("./next.md", StringComparison.Ordinal));
        await Assert.That(nodes.Single(node => node.Tag == "h2").Attribute("id")).IsEqualTo("steps");
        await Assert.That(nodes.Single(node => node.Tag == "aside").Attribute("role")).IsEqualTo("note");
        await Assert.That(nodes.Count(node => node.Attribute("role") == "tabpanel")).IsEqualTo(2);
        await Assert.That(nodes.Single(node => node.Tag == "table").ToHtml()).Contains("<td>保存</td>");
        var html = tree.ToHtml();
        await Assert.That(html).Contains("A &amp; B");
        await Assert.That(html).Contains("<strong>Partial</strong>");
        await Assert.That(html).DoesNotContain("SECRET");
        var entry = nodes.Single(node => node.Tag == "script").Attribute("src")!;
        await Assert.That(renderer.Assets.ContainsKey(entry["/docs/".Length..])).IsTrue();
        renderer.Configure("/", routes);
        await Assert.That(renderer.Assets.Count).IsEqualTo(0);
    }

    [Test]
    public async Task RepeatedSavesCaptureNestedPartialsInOneRequestAndOneWorker()
    {
        using var workspace = new TemporaryWorkspace();
        var path = Path.Combine(workspace.Root, "intro.mdx");
        var nested = Path.Combine(workspace.Root, "_Note.md");
        const string body = "import Part from './_Part.mdx'\n\n<Part />\n";
        await File.WriteAllTextAsync(path, body);
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "_Part.mdx"), "import Note from './_Note.md'\n\n<Note />\n");
        await using var renderer = new MdxRenderer(Worker());
        var routes = new Dictionary<string, NavigationEntry> { [path] = new("/intro.html", "Intro", "") };
        foreach (var revision in new[] { "Before", "Updated" })
        {
            await File.WriteAllTextAsync(nested, revision);
            renderer.Configure("/", routes);
            var result = await renderer.RenderAsync(workspace.Root, path, body, default);
            await Assert.That(result.ToHtml()).Contains(revision);
            await Assert.That(((IBatchMarkdownRenderer)renderer).Inputs.ContainsKey(nested)).IsTrue();
        }
        await Assert.That(renderer.WorkerStarts).IsEqualTo(1);
        await Assert.That(renderer.WorkerRequests).IsEqualTo(2);
    }

    [Test]
    [Arguments("[next](./unknown.md)", "unknown.md")]
    [Arguments("import Part from './_Part.mdx'\n\n<Part />", "_Part.mdx")]
    [Arguments("<script>alert(1)</script>", "script")]
    public async Task RejectsInvalidInputBeforeHydrationIsPublished(string body, string diagnostic)
    {
        using var workspace = new TemporaryWorkspace();
        var path = Path.Combine(workspace.Root, "intro.mdx");
        await File.WriteAllTextAsync(path, body);
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "_Part.mdx"), "---\ninvalid: [\n---\n\nText");
        await using var renderer = new MdxRenderer(Worker());
        renderer.Configure("/", new Dictionary<string, NavigationEntry> { [path] = new("/intro.html", "Intro", "") });
        await Assert.That(async () => await renderer.RenderAsync(workspace.Root, path, body, CancellationToken.None))
            .Throws<InvalidDataException>().WithMessageContaining(diagnostic);
        await Assert.That(renderer.Assets.Count).IsEqualTo(0);
    }

    private static IEnumerable<HtmlNode> Walk(HtmlNode node) =>
        new[] { node }.Concat((node.Children ?? []).SelectMany(Walk));

    private static string Worker()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "LithoSharp.slnx")))
                return Path.Combine(path.FullName, "src/LithoSharp.Mdx/worker");
        throw new DirectoryNotFoundException("The MDX test requires the repository worker.");
    }
}
