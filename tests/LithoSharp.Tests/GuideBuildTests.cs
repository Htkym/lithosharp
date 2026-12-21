using System.Text.Json;

namespace LithoSharp.Tests;

public sealed class GuideBuildTests
{
    private static BuildRequest Setup(TemporaryWorkspace work, string config = "{}")
    {
        var path = Path.Combine(work.Root, "lithosharp.json");
        File.WriteAllText(path, config);
        Directory.CreateDirectory(Path.Combine(work.Root, "content", "nested"));
        return new(path);
    }

    [Test]
    public async Task CompilesSourceRelativeUrlsAndPreservesEntryAnchors()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work, """
            {"site":{"title":"Example","baseUrl":"https://example.test/book/"},"routePrefix":"posts","urlStyle":"clean","okf":true}
            """);
        File.WriteAllText(Path.Combine(work.Root, "content", "nested", "a.md"),
            "# タイトル\n\n[用語](../b.md?lang=ja#画面)\n\n# Second\n\n### Panel {#panel}\n");
        File.WriteAllText(Path.Combine(work.Root, "content", "b.md"),
            "---\ntitle: 用語\nroute: glossary\naliases: [legacy]\n---\n# 旧題\n\n## 画面\n\n[Back](nested/a.md#タイトル)");
        var result = await new SiteBuild().RunAsync(request, default);
        var html = File.ReadAllText(Path.Combine(result.Directory, "posts/nested/a/index.html"));
        var glossary = File.ReadAllText(Path.Combine(result.Directory, "posts/glossary/index.html"));
        await Assert.That(html).Contains("""<script src="/book/assets/theme.js"></script>""");
        await Assert.That(html).Contains("""<link rel="stylesheet" href="/book/assets/site.css">""");
        await Assert.That(result.Files).Contains("assets/theme.js");
        await Assert.That(result.Files).Contains("assets/site.css");
        await Assert.That(html).Contains("""<h1 id="タイトル">タイトル</h1>""");
        await Assert.That(html).DoesNotContain(""">タイトル</h2>""");
        await Assert.That(html).Contains("""href="/book/posts/glossary/?lang=ja#画面" """.TrimEnd());
        await Assert.That(html).Contains("""<h3 id="panel">Panel</h3>""");
        await Assert.That(glossary).Contains("""<h1 id="旧題">用語</h1>""");
        await Assert.That(glossary).Contains("""id="legacy" """.TrimEnd());
        await Assert.That(result.Warnings.Single()).Contains("nested/a.md(5,1): LMD101");
        await Assert.That(result.Files).Contains("llms-full.txt");
        await Assert.That(result.Files).Contains("knowledge/posts/glossary/index.md");
    }

    [Test]
    public async Task InvalidEditReportsSourceAndLeavesLastGoodOutputIntact()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var page = Path.Combine(work.Root, "content", "intro.md");
        File.WriteAllText(page, "# Title\n\n## Links\n");
        var result = await new SiteBuild().RunAsync(request, default);
        var target = Path.Combine(result.Directory, "intro.html");
        var original = File.ReadAllText(target);
        await Assert.That(original).Contains("docs-toc");
        File.WriteAllText(page, "---\ntitle: Title\n---\n# Title\n\n[bad](#absent)");
        var error = await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains("intro.md(6,7): LMD005");
        await Assert.That(File.ReadAllText(target)).IsEqualTo(original);
        await Assert.That(Directory.GetDirectories(Path.Combine(work.Root, ".lithosharp"), "staging-*")).IsEmpty();
        File.WriteAllText(page, "# New\n");
        await new SiteBuild().RunAsync(request with { DryRun = true }, default);
        await Assert.That(File.ReadAllText(target)).IsEqualTo(original);
    }

    [Test]
    public async Task DetectsModifiedOutputAndDoesNotReplaceUnownedFiles()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work) with { DeployManifest = Path.Combine(work.Root, "upload.json") };
        File.WriteAllText(Path.Combine(work.Root, "content", "intro.md"), "# Title\n\nRun verify in the editor.");
        var first = await new SiteBuild().RunAsync(request, default);
        var target = Path.Combine(first.Directory, "intro.html");
        var bytes = File.ReadAllBytes(target);
        var manifest = JsonDocument.Parse(File.ReadAllBytes(request.DeployManifest));
        var entry = manifest.RootElement.EnumerateArray().Single(e => e.GetProperty("path").GetString() == "intro.html");
        await Assert.That(entry.GetProperty("size").GetInt64()).IsEqualTo(bytes.LongLength);
        await Assert.That(entry.GetProperty("contentType").GetString()).StartsWith("text/html");
        await Assert.That(entry.GetProperty("sha256").GetString()).IsEqualTo(AtomicPublisher.Hash(bytes));
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsTrue();
        await Assert.That(Directory.EnumerateFiles(first.Directory, ".lithosharp*", SearchOption.AllDirectories)).IsEmpty();
        bytes[1] ^= 1;
        File.WriteAllBytes(target, bytes);
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsFalse();
        await Assert.That(File.ReadAllText(target)).StartsWith("<!doctype");
        var unknown = Path.Combine(first.Directory, "mine.txt");
        File.WriteAllText(unknown, "mine");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<IOException>();
        await Assert.That(File.ReadAllText(unknown)).IsEqualTo("mine");
    }

    [Test]
    public async Task RejectsTraversalAndPrivateFiles()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        File.WriteAllText(Path.Combine(work.Root, "content", "a.md"), "# Safe");
        var assets = Directory.CreateDirectory(Path.Combine(work.Root, "public"));
        File.WriteAllText(Path.Combine(assets.FullName, ".env"), "private");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>();
        File.WriteAllText(request.Project, """{"contentDir":".."}""");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(Directory.Exists(Path.Combine(work.Root, "dist"))).IsFalse();
    }
}
