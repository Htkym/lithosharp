using LithoSharp.Diagnostics;
using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Pages;
using LithoSharp.Routing;

namespace LithoSharp.Tests;

public sealed class Phase2ASafetyTests
{
    [Test]
    public async Task HtmlValuesEncodeAndRawRequiresExplicitFactory()
    {
        await Assert.That(new HtmlText("<b>&").ToHtmlString()).IsEqualTo("&lt;b&gt;&amp;");
        await Assert.That(new HtmlAttributeValue("\" onclick=\"x").ToHtmlString()).IsEqualTo("&quot; onclick=&quot;x");
        await Assert.That(Html.UnsafeRaw("<b>x</b>").ToHtmlString()).IsEqualTo("<b>x</b>");
        await Assert.That(() => new HtmlAttributeValue("a\0b")).Throws<ArgumentException>();
    }

    [Test]
    public async Task SiteUrlRejectsUnsafeAbsoluteUrlsAndPreservesBasePath()
    {
        await Assert.That(SiteUrl.ForFile("assets/app.js", "https://example.test/docs/").Value)
            .IsEqualTo("/docs/assets/app.js");
        await Assert.That(() => SiteUrl.FromAbsolute("javascript:alert(1)")).Throws<UriFormatException>();
        await Assert.That(() => SiteUrl.FromAbsolute("https://example.test/a b")).Throws<UriFormatException>();
        await Assert.That(() => SiteUrl.ForFile("../secret.js")).Throws<ArgumentException>();
        await Assert.That(() => SiteUrl.ForFile("app.js", "https://example.test/../docs/")).Throws<UriFormatException>();
    }

    [Test]
    public async Task AssetRegistrySnapshotsBytesAndReportsUnregisteredAsset()
    {
        using var workspace = new TemporaryWorkspace();
        var root = workspace.Root;
        var source = Path.Combine(root, "app#1.js");
        await File.WriteAllTextAsync(source, "first");
        var asset = new SiteAsset("app", root, "app#1.js", "assets/app#1.js");
        var registry = await AssetRegistry.CreateAsync([asset], "https://example.test/docs/", CancellationToken.None);
        await File.WriteAllTextAsync(source, "second");

        await Assert.That(registry.Files.Single().Bytes).IsEquivalentTo(System.Text.Encoding.UTF8.GetBytes("first"));
        await Assert.That(registry.GetUrl(asset).Value).Contains("/docs/assets/app%231.");
        await Assert.That(registry.GetUrl(asset).Value).EndsWith(".js");
        var other = new SiteAsset("other", root, "app#1.js", "assets/other.js");
        var exception = await Assert.That(() => registry.GetUrl(other)).Throws<AssetRegistryException>();
        await Assert.That(exception!.Diagnostic.Id).IsEqualTo("LSA001");
        await Assert.That(exception.Diagnostic.Severity).IsEqualTo(SiteDiagnosticSeverity.Error);
    }

    [Test]
    [Arguments("100%.js", "100%25.")]
    [Arguments("%41.js", "%2541.")]
    [Arguments("a#b.js", "a%23b.")]
    public async Task AssetNamesPreserveLiteralFileCharacters(string name, string escapedStem)
    {
        using var workspace = new TemporaryWorkspace();
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, name), "source");
        var asset = new SiteAsset("asset", workspace.Root, name, name);
        var registry = await AssetRegistry.CreateAsync([asset], null, CancellationToken.None);
        await Assert.That(registry.GetUrl(asset).Value).StartsWith("/" + escapedStem);
        await Assert.That(registry.Files.Single().RelativePath).StartsWith(Path.GetFileNameWithoutExtension(name) + ".");
    }
}
