using System.Text.Json;
using LithoSharp;
using LithoSharp.Configuration;
using AngleSharp.Html.Parser;

namespace LithoSharp.Tests;

public sealed class MarkdigBaselineTests
{
    private static string FixturePath(string fileName) =>
        Path.Combine(RepoRoot(), "tests", "LithoSharp.Tests", "Fixtures", "MarkdigBaseline", fileName);

    private static string RepoRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
        {
            if (File.Exists(Path.Combine(path.FullName, "LithoSharp.slnx")))
            {
                return path.FullName;
            }
        }

        throw new DirectoryNotFoundException("The baseline fixtures require the repository root.");
    }

    private static async Task<string> ReadFixtureAsync(string fileName) =>
        await File.ReadAllTextAsync(FixturePath(fileName));

    private static SiteSettings TestSite() => new()
    {
        Title = "Baseline Site",
        Description = "Markdig baseline.",
        BaseUrl = "https://example.test/",
        Language = "en",
        TimeZone = "UTC",
    };

    private static async Task<BuildOutput> GeneratePostAsync(string body)
    {
        using var workspace = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Site = TestSite(),
            Blog = true,
            RoutePrefix = "posts",
            Pages = [new GuideSource("post.md", body)],
            Assets = new Dictionary<string, byte[]> { ["posts/assets/image.png"] = [1] }
        };
        return await new SiteBuild(preview: true).RunAsync(
            new(Path.Combine(workspace.Root, "lithosharp.json"), Definition: site), default);
    }

    [Test]
    public async Task RenderMarkdown_PreservesCurrentPipelineContract()
    {
        var compiler = new ReferenceMarkdigCompiler();
        var body = await ReadFixtureAsync("body-basics.md");
        var html = compiler.Compile(body).Html;

        await Assert.That(html).Contains("<h1");

        await Assert.That(html).Contains("id=\"");

        await Assert.That(html).Contains("language-csharp");

        await Assert.That(html).Contains("<img");
        await Assert.That(html).Contains("assets/image.png");

        await Assert.That(html).Contains("<code>");
    }

    [Test]
    public async Task BlogOutputUsesTheLeadingHeadingOnceAndKeepsUniqueSectionLinks()
    {
        var built = await GeneratePostAsync(await ReadFixtureAsync("body-basics.md"));
        var html = System.Text.Encoding.UTF8.GetString(built.Preview!["posts/post.html"]);
        using var document = new HtmlParser().ParseDocument(html);
        var title = document.QuerySelectorAll("h1").Single();
        await Assert.That(title.TextContent).IsEqualTo("Body Title Becomes H2");
        await Assert.That(title.Id).IsEqualTo("body-title-becomes-h2");
        var sections = document.QuerySelectorAll("h2").Where(element => element.TextContent == "Section").ToArray();
        await Assert.That(sections).Count().IsEqualTo(2);
        await Assert.That(sections.Select(section => section.Id).Distinct()).Count().IsEqualTo(2);
        var links = document.QuerySelectorAll("a").Where(a => a.TextContent is "External" or "Internal" or "Anchor")
            .ToDictionary(a => a.TextContent);
        await Assert.That(links["External"].GetAttribute("href")).IsEqualTo("https://example.org/docs");
        await Assert.That(links["External"].GetAttribute("target")).IsEqualTo("_blank");
        await Assert.That(links["External"].GetAttribute("rel")).IsEqualTo("noopener noreferrer");
        await Assert.That(links["Internal"].GetAttribute("href")).IsEqualTo("/posts/post.html");
        await Assert.That(links["Internal"].HasAttribute("target") || links["Anchor"].HasAttribute("target")).IsFalse();
    }

    [Test]
    public async Task RenderMarkdown_DisablesRawHtml()
    {
        var compiler = new ReferenceMarkdigCompiler();
        var html = compiler.Compile(await ReadFixtureAsync("advanced-extensions.md")).Html;

        await Assert.That(html).DoesNotContain("<div class=\"raw\">");
        await Assert.That(html).Contains("&lt;div");
        await Assert.That(html).DoesNotContain("<script>alert");
    }

    [Test]
    public async Task RenderMarkdown_SupportsAdvancedExtensionsBeyondCommonMarkGfm()
    {
        var compiler = new ReferenceMarkdigCompiler();
        var html = compiler.Compile(await ReadFixtureAsync("gfm-extensions.md")).Html;

        await Assert.That(html).Contains("<table");

        await Assert.That(html.ToLowerInvariant()).Contains("checkbox");

        await Assert.That(html).Contains("<del>");

        await Assert.That(html).Contains("https://example.org/auto");

        await Assert.That(html).Contains("footnote");

        await Assert.That(html).Contains("<dl");
    }

    [Test]
    public async Task RenderMarkdown_SupportsAlertContainerMathDiagramExtensions()
    {
        var compiler = new ReferenceMarkdigCompiler();
        var html = compiler.Compile(await ReadFixtureAsync("advanced-extensions.md")).Html;

        await Assert.That(html).Contains("Alert body text.");
        await Assert.That(html).Contains("Container body text.");
        await Assert.That(html.ToLowerInvariant()).Contains("mermaid");
    }

    [Test]
    public async Task SearchIndexIncludesTheSectionAndPlainTextWithoutRequiringFrontMatter()
    {
        var built = await GeneratePostAsync("## Searchable\n\nSearchable body text with `code` and [link](https://example.org/docs).");
        using var document = JsonDocument.Parse(built.Preview!["search-index.json"]);
        var section = document.RootElement.GetProperty("entries").EnumerateArray()
            .Single(row => row[0].GetString() == "/posts/post.html#searchable");
        await Assert.That(section[3].GetString()).Contains("Searchable body text");
    }
}
