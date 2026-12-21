using LithoSharp.Configuration;
using LithoSharp.Documentation;
using LithoSharp.Mdx;
using LithoSharp.Routing;
using LithoSharp.Search;

namespace LithoSharp.Tests;

public sealed class DocumentationTests
{
    [Test]
    public async Task SnapshotsPreserveRelativeDependenciesAndTranslationsRequireExplicitFallback()
    {
        using var workspace = new TemporaryWorkspace();
        var source = Path.Combine(workspace.Root, "source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "page.mdx"), "import Counter from './Counter.jsx'\n\n<Counter />");
        await File.WriteAllTextAsync(Path.Combine(source, "Counter.jsx"), "export default () => 'counter';");
        var snapshot = Path.Combine(workspace.Root, "v1");
        await DocumentSnapshot.CreateAsync(source, snapshot, "v1");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(snapshot, "Counter.jsx"))).Contains("counter");
        await Assert.That(async () => await DocumentSnapshot.CreateAsync(source, snapshot, "v1")).Throws<IOException>();
        await File.WriteAllTextAsync(Path.Combine(source, "page.mdx"), "import Outside from '../outside.jsx'");
        await Assert.That(async () => await DocumentSnapshot.CreateAsync(source, Path.Combine(workspace.Root, "v2"), "v2")).Throws<IOException>();
        var translations = new TranslationCatalog("en", new Dictionary<string, IReadOnlyDictionary<string, string>>
        { ["en"] = new Dictionary<string, string> { ["copy"] = "Copy", ["next"] = "Next" }, ["ja"] = new Dictionary<string, string> { ["copy"] = "コピー" } });
        await Assert.That(translations.Get("ja", "copy")).IsEqualTo("コピー");
        await Assert.That(translations.Get("ja", "next", MissingTranslationPolicy.Source)).IsEqualTo("Next");
        await Assert.That(() => translations.Get("ja", "next")).Throws<KeyNotFoundException>();
        await Assert.That(TranslationCatalog.ExtractKeys("t('copy'); Translate(\"next\"); t(dynamicKey)")).IsEquivalentTo(new[] { "copy", "next" });
    }

    [Test]
    public async Task CategoryNavigationAndJapaneseApiSearchResolveTheRequestedContext()
    {
        var intro = new DocumentPage(new("guide", "v1", "ja", "intro"), "01-basics/01-intro.md", new() { Title = "初期化", SidebarPosition = 2 }, SiteRoute.ForDirectoryIndex("guide/v1/ja/intro"));
        var api = new DocumentPage(new("guide", "v1", "ja", "api"), "01-basics/02-api.md", new() { Title = "API", SidebarPosition = 1 }, SiteRoute.ForDirectoryIndex("guide/v1/ja/api"));
        var catalog = new DocumentCatalog([intro, api]);
        var tree = catalog.Sidebar("guide", "v1", "ja", categories: new Dictionary<string, DocumentCategory> { ["01-basics"] = new() { Label = "基本操作", Collapsed = false } });
        await Assert.That(tree[0].Label).IsEqualTo("基本操作");
        await Assert.That(tree[0].Children[0].Document).IsEqualTo(api.Key);
        var document = new SearchDocument("非同期 API", "ジェネリック型", [], "/guide/v1/ja/api/", "", "Task<T>.ConfigureAwait(false) で非同期処理を設定します。")
        { Collection = "guide", Version = "v1", Locale = "ja", Sections = [new("ConfigureAwait", "configure-await", "Task<T>.ConfigureAwait(false) で非同期処理を設定します。")] };
        var other = document with { Version = "v2", Url = "/guide/v2/ja/api/" };
        foreach (var query in new[] { "非同期", "Task<T>", "ConfigureAwait(false)", "Task 非同期" })
        {
            var results = LocalSearch.Query([document, other], query, "guide", "v1", "ja");
            await Assert.That(results.Count).IsEqualTo(1);
            await Assert.That(results[0].Url).IsEqualTo("/guide/v1/ja/api/#configure-await");
        }
    }
}
