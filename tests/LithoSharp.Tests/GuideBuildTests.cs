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
        await Assert.That(result.Files).Contains("posts/glossary/index.md");
        await Assert.That(result.Files).Contains("knowledge/b.md");
        await Assert.That(result.Files).DoesNotContain("knowledge/posts/glossary/index.md");
    }

    [Test]
    public async Task PublishedAnchorsMatchTheTocAndKeepExistingFragmentsReachable()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        File.WriteAllText(Path.Combine(work.Root, "content", "guide.md"), """
            # Guide

            ## 日本語

            ## 日本語-1

            ## 日本語

            ## A & B

            ## Café

            ## 公開 {#pinned}

            ## fn-1

            [同名](#%E6%97%A5%E6%9C%AC%E8%AA%9E-2) [旧](#section) [旧英](#a-b) [固定](#pinned) [別名](#公開-pinned)

            See[^one]. Missing[^unknown].

            [Self *link[^one]*](#guide).

            [^one]: First

            [^unused]: Unused
            """);
        var result = await new SiteBuild().RunAsync(request, default);
        var html = System.Net.WebUtility.HtmlDecode(File.ReadAllText(Path.Combine(result.Directory, "guide.html")));
        foreach (var id in new[] { "日本語", "日本語-1", "日本語-2", "a--b", "café", "pinned", "fn-1" })
        {
            await Assert.That(html).Contains($"<h2 id=\"{id}\">");
            await Assert.That(html).Contains($"href=\"#{id}\" class=\"level-2\"");
        }
        foreach (var alias in new[] { "section", "a-b", "cafe" })
            await Assert.That(html).Contains($"id=\"{alias}\" aria-hidden=\"true\"");
        await Assert.That(html).Contains("href=\"#fn-1-2\"");
        await Assert.That(html).Contains("id=\"fn-1-2\"");
        await Assert.That(html).Contains("Missing[^unknown]");
        await Assert.That(html).Contains("""<a href="#guide">Self <em>link</em></a><a href="#fn-1-2">one</a>""");
        await Assert.That(result.Warnings.Single()).Contains("guide.md(19,21): LMD031");
        await Assert.That(html).DoesNotContain("Unused");
    }

    [Test]
    public async Task LimitedMarkdownDoesNotReplaceTheLastSuccessfulBuild()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var source = Path.Combine(work.Root, "content", "guide.md");
        var build = new SiteBuild();
        File.WriteAllText(source, "# Stable\n\n本文");
        var result = await build.RunAsync(request, default);
        var target = Path.Combine(result.Directory, "guide.html");
        var saved = File.ReadAllBytes(target);
        File.WriteAllText(source, "---\ntitle: Limit\n---\n" + new string('字', 1024 * 1024 + 1));
        var error = await Assert.That(() => build.RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(error!.Message).Contains("guide.md(4,1): LSM013");
        await Assert.That(File.ReadAllBytes(target).AsSpan().SequenceEqual(saved)).IsTrue();
        File.WriteAllText(source, "---\ntitle: " + new string('字', 1024 * 1024) + "\n---\nBody");
        var header = await Assert.That(() => build.RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(header!.Message).Contains("LSM013");
        await Assert.That(File.ReadAllBytes(target).AsSpan().SequenceEqual(saved)).IsTrue();
        File.WriteAllText(source, "---\rtitle: Title\r---\r# Title\r\r[bad](#absent)");
        var position = await Assert.That(() => build.RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(position!.Message).Contains("guide.md(6,7): LMD005");
        await Assert.That(File.ReadAllBytes(target).AsSpan().SequenceEqual(saved)).IsTrue();
        File.WriteAllText(source, "\uFEFF[bad](#absent)");
        var bom = await Assert.That(() => build.RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(bom!.Message).Contains("guide.md(1,8): LMD005");
        File.WriteAllText(source, "# Updated\n\n本文");
        await build.RunAsync(request, default);
        await Assert.That(File.ReadAllText(target)).Contains("Updated");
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
