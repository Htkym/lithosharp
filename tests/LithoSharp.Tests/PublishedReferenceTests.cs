using static LithoSharp.HtmlNode;

namespace LithoSharp.Tests;

public sealed class PublishedReferenceTests
{
    [Test]
    [Arguments("url('../icons/missing.svg')")]
    [Arguments("""@import "missing.css";""")]
    public async Task StylesheetReferencesUseTheStylesheetDirectory(string reference)
    {
        using var workspace = new TemporaryWorkspace();
        var css = reference.StartsWith('@') ? reference : "body { background: " + reference + " }";
        var site = new DocsSite
        {
            Site = new() { BaseUrl = "https://example.test/sub/" },
            Pages = [new("index.md", "# Introduction")],
            Theme = new() { CssFiles = ["css/page.css"] },
            Assets = new Dictionary<string, byte[]> { ["css/page.css"] = System.Text.Encoding.UTF8.GetBytes(css) }
        };
        var error = await Assert.That(() => site.BuildAsync(workspace.Root)).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains("css/page.css");
        await Assert.That(error!.Message).Contains("missing.");
        await Assert.That(Directory.Exists(Path.Combine(workspace.Root, "dist"))).IsFalse();
    }

    [Test]
    public async Task PresentSiblingStylesAndEmbeddedImagesAreAcceptedUnderASubpath()
    {
        using var workspace = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Site = new() { BaseUrl = "https://example.test/sub/" },
            Pages = [new("index.md", "# Introduction")],
            Theme = new() { CssFiles = ["css/main.css"] },
            Assets = new Dictionary<string, byte[]>
            {
                ["css/main.css"] = "@import 'extra.css'; a{background:url('../img/icon.svg#title')}"u8.ToArray(),
                ["css/extra.css"] = "p{background:url(data:image/png;base64,YQ==)}"u8.ToArray(),
                ["img/icon.svg"] = "<svg><title id='title'>Page</title></svg>"u8.ToArray()
            }
        };
        var files = await site.BuildAsync(workspace.Root);
        await Assert.That(files).Contains("css/main.css");
    }

    [Test]
    [Arguments("srcset", "ok.png 1x, missing.png 2x")]
    [Arguments("style", "background:url('missing.png')")]
    [Arguments("href", "missing.html")]
    [Arguments("HREF", "missing.html")]
    [Arguments("id", "docs-main")]
    [Arguments("id", "topic")]
    public async Task CustomNavigationParticipatesInAssetAndIdValidation(string attribute, string value)
    {
        using var workspace = new TemporaryWorkspace();
        var site = new DocsSite
        {
            Pages = [new("page.md", "# Title\n\n## Topic")],
            Assets = new Dictionary<string, byte[]> { ["ok.png"] = [42] },
            Navigation = _ => Element("nav", new HtmlNode(attribute == "srcset" ? "img" : "a").With((attribute, value)))
        };
        var error = await Assert.That(() => site.BuildAsync(workspace.Root)).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains(attribute == "id" ? value : "missing.");
    }

    [Test]
    public async Task FragmentLinksUseTheActualMenuAndArticleIds()
    {
        using var workspace = new TemporaryWorkspace();
        var files = await new DocsSite
        {
            Pages = [new("page.md", "# Guide\n\n[Menu](#site-menu)")],
            Navigation = _ => Element("nav", new HtmlNode("a", "Start").With(("href", "page.html#guide")))
                .With(("id", "site-menu"))
        }.BuildAsync(workspace.Root);
        await Assert.That(files).Contains("page.html");
    }
}
