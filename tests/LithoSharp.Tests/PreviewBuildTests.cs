using System.Text;
using LithoSharp.Content;
using TUnit.Core.Enums;

namespace LithoSharp.Tests;

public sealed class PreviewBuildTests
{
    private static BuildRequest Create(TemporaryWorkspace work, out string file)
    {
        var config = Path.Combine(work.Root, "lithosharp.json");
        file = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "content")).FullName, "a.md");
        File.WriteAllText(config, "{}");
        File.WriteAllText(file, "# Start\n\n## Scope\n\nSee [the end](b.md#answer).");
        File.WriteAllText(Path.Combine(work.Root, "content", "b.md"), "# End\n\n## Answer\n\nOld");
        return new(config);
    }

    [Test, RunOn(OS.Windows)]
    public async Task RouteDiscoveryAllowsAnEditorToReplaceTheFile()
    {
        using var work = new TemporaryWorkspace();
        Create(work, out var file);
        using var editor = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.DeleteOnClose);
        var discovery = ContentPath.Discover(Path.GetDirectoryName(file)!, ContentInputProfile.Markdown, default);
        await Assert.That(discovery.Diagnostics).IsEmpty();
        await Assert.That(discovery.Files.Select(input => input.FullPath)).Contains(file);
    }

    [Test, RunOn(OS.Windows)]
    [Arguments(FileShare.None, false)]
    [Arguments(FileShare.None, true)]
    [Arguments(FileShare.ReadWrite, false)]
    public async Task SaveWhileLockedYieldsToTheWriterAndHonorsShutdown(FileShare share, bool cancel)
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out var file);
        if (share == FileShare.None)
            for (var i = 0; i < 20; i++)
                File.WriteAllText(Path.Combine(work.Root, "content", $"guide-{i}.md"), $"# Guide {i}");
        var build = new SiteBuild(preview: true);
        await build.RunAsync(request, default);
        using var stop = new CancellationTokenSource();
        using var writer = new FileStream(file, FileMode.Create, FileAccess.Write, share);
        var pending = build.RunAsync(request, stop.Token);
        await Assert.That(pending.IsCompleted).IsFalse();
        if (cancel)
        {
            stop.Cancel();
            await Assert.That(() => pending).Throws<OperationCanceledException>();
        }
        else
        {
            writer.Write("# Changed"u8);
            writer.Dispose();
            var compiled = await pending;
            await Assert.That(compiled.ParsedPages).IsEqualTo(1);
            await Assert.That(Encoding.UTF8.GetString(compiled.Preview!["a.html"])).Contains("Changed");
        }
    }

    [Test]
    public async Task OpenSharedEditorHandlesDoNotBlockNonEmptySnapshots()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out var file);
        using var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var preview = await new SiteBuild(preview: true).RunAsync(request, default);
        await Assert.That(Encoding.UTF8.GetString(preview.Preview!["a.html"])).Contains("Start");
    }

    [Test]
    public async Task ReusedReferrerIsCheckedWhenItsDestinationChangesAndRecovers()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out _);
        var build = new SiteBuild(preview: true);
        var initial = await build.RunAsync(request, default);
        await Assert.That(initial.ParsedPages).IsEqualTo(2);
        var destination = Path.Combine(work.Root, "content", "b.md");
        File.WriteAllText(destination, "# End\n\n## Different\n\nNew");
        var failure = await Assert.That(() => build.RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(failure!.Message).Contains("a.md(5,");
        await Assert.That(failure.Message).Contains("LMD005");
        await Assert.That(Encoding.UTF8.GetString(initial.Preview!["b.html"])).Contains("Old");
        File.WriteAllText(destination, "---\nroute: end\n---\n# End\n\n## Answer\n\nNew");
        var next = await build.RunAsync(request, default);
        await Assert.That(next.ReusedPages).IsEqualTo(1);
        await Assert.That(next.ParsedPages).IsEqualTo(1);
        await Assert.That(Encoding.UTF8.GetString(next.Preview!["a.html"])).Contains("/end.html#answer");
        await Assert.That(next.Preview!.ContainsKey("b.html")).IsFalse();
        await Assert.That(Directory.Exists(next.Directory)).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(work.Root, ".lithosharp"))).IsFalse();
    }

    [Test]
    public async Task DuplicateNotificationsKeepTheSnapshotAndAnUnchangedSiblingKeepsItsBytes()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out var file);
        var build = new SiteBuild(preview: true);
        var before = await build.RunAsync(request, default);
        var duplicate = await build.RunAsync(request, default);
        await Assert.That(duplicate.Cached).IsTrue();
        await Assert.That(duplicate.Preview).IsSameReferenceAs(before.Preview);
        File.AppendAllText(file, "\n\nNew paragraph");
        var after = await build.RunAsync(request, default);
        await Assert.That(after.Cached).IsFalse();
        await Assert.That(after.Preview!["b.html"]).IsSameReferenceAs(before.Preview!["b.html"]);
        await Assert.That(Encoding.UTF8.GetString(after.Preview["a.html"])).Contains("New paragraph");
        await Assert.That(Encoding.UTF8.GetString(after.Preview["llms-full.txt"])).Contains("New paragraph");
        await Assert.That(Encoding.UTF8.GetString(before.Preview["llms-full.txt"])).DoesNotContain("New paragraph");
        File.WriteAllText(file, "# Changed title");
        var changed = await build.RunAsync(request, default);
        await Assert.That(Encoding.UTF8.GetString(changed.Preview!["b.html"])).Contains("Changed title");
    }

    [Test]
    public async Task OpenApiPreviewReusesUntouchedPagesAndRefreshesGuideLinksAndRoutes()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out var guide);
        const string config = """{"api":{"openapi":["api.json"]}}""";
        File.WriteAllText(request.Project, config);
        var api = Path.Combine(work.Root, "api.json");
        const string spec = """
            {"openapi":"3.1.0","paths":{"/items":{"get":{"summary":"List items","description":"Original",
            "responses":{"200":{"description":"OK"}}}}}}
            """;
        File.WriteAllText(api, spec);
        var build = new SiteBuild(preview: true);
        var initial = await build.RunAsync(request, default);
        var operation = initial.Files.Single(f => f.StartsWith("api/", StringComparison.Ordinal) && f.EndsWith(".html", StringComparison.Ordinal));
        File.AppendAllText(guide, "\n\nAn unrelated edit.");
        var edit = await build.RunAsync(request, default);
        await Assert.That(edit.Preview![operation]).IsSameReferenceAs(initial.Preview![operation]);
        await Assert.That(edit.Preview["b.html"]).IsSameReferenceAs(initial.Preview["b.html"]);
        File.WriteAllText(guide, "---\nsharpdeps:\n  symbols: [\"O:GET /items\"]\n---\n# Start");
        var linked = await build.RunAsync(request, default);
        await Assert.That(Encoding.UTF8.GetString(linked.Preview![operation])).Contains("Conceptual Guides");
        File.WriteAllText(guide, "# Start");
        var unlinked = await build.RunAsync(request, default);
        await Assert.That(Encoding.UTF8.GetString(unlinked.Preview![operation])).DoesNotContain("Conceptual Guides");
        File.WriteAllText(api, spec.Replace("Original", "Changed", StringComparison.Ordinal));
        var changed = await build.RunAsync(request, default);
        await Assert.That(Encoding.UTF8.GetString(changed.Preview![operation])).Contains("Changed");
        await Assert.That(Encoding.UTF8.GetString(initial.Preview[operation])).Contains("Original");
        File.WriteAllText(request.Project, """{"routePrefix":"v2","api":{"openapi":["api.json"]}}""");
        var moved = await build.RunAsync(request, default);
        await Assert.That(moved.Preview!.ContainsKey(operation)).IsFalse();
        await Assert.That(Encoding.UTF8.GetString(moved.Preview["v2/" + operation])).Contains("Changed");
    }

    [Test]
    public async Task CssPublicAndConfigEditsReuseAllMarkdownAndKeepLastSnapshotImmutable()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out _);
        File.WriteAllText(request.Project, """{"theme":{"cssFiles":["theme.css"]},"footer":"first"}""");
        var asset = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "public")).FullName, "data.txt");
        var style = Path.Combine(work.Root, "theme.css");
        File.WriteAllText(style, "a{color:navy}");
        File.WriteAllText(asset, "old");
        var build = new SiteBuild(preview: true);
        var before = await build.RunAsync(request, default);
        File.WriteAllText(style, "a{color:green}");
        File.WriteAllText(asset, "new");
        File.WriteAllText(request.Project, """{"theme":{"cssFiles":["theme.css"]},"footer":"second"}""");
        var after = await build.RunAsync(request, default);
        await Assert.That(before.AssetRevision).IsNotEqualTo(after.AssetRevision);
        await Assert.That(after.ReusedPages).IsEqualTo(2);
        await Assert.That(after.ParsedPages).IsEqualTo(0);
        await Assert.That(Encoding.UTF8.GetString(before.Preview!["theme.css"])).Contains("navy");
        await Assert.That(Encoding.UTF8.GetString(after.Preview!["theme.css"])).Contains("green");
        await Assert.That(Encoding.UTF8.GetString(after.Preview["data.txt"])).IsEqualTo("new");
        await Assert.That(Encoding.UTF8.GetString(after.Preview["a.html"])).Contains("<footer class=\"docs-footer\">second</footer>");
    }

    [Test]
    public async Task IdenticalTypedBodyUsesTheCurrentTitleRouteLanguageAndAliases()
    {
        using var work = new TemporaryWorkspace();
        var request = Create(work, out _);
        var build = new SiteBuild(preview: true);
        Task<BuildOutput> Render(string title, string route, string language, string old) =>
            build.RunAsync(request with
            {
                Definition = new DocsSite
                {
                    Pages = [new GuideSource("same.md", "# Same\n\n## Steps.Here\n\n## 結果\n\n## Install {#setup}\n\n[Go](#install-setup)")
                    {
                        Title = title, Route = route, Language = language,
                        AnchorAliases = new Dictionary<string, string>
                        {
                            [old] = "steps.here",
                            ["section"] = "steps.here",
                            ["stepshere"] = "steps.here",
                            ["install-setup"] = "steps.here"
                        }
                    }]
                }
            }, default);
        var first = await Render("Before", "first", "en", "one");
        var changed = await Render("After", "next", "en", "two");
        var latest = await Render("After", "next", "ja", "three");
        await Assert.That(latest.ReusedPages).IsEqualTo(1);
        await Assert.That(Encoding.UTF8.GetString(first.Preview!["first.html"])).Contains("Before");
        await Assert.That(Encoding.UTF8.GetString(changed.Preview!["next.html"])).Contains("After");
        var html = Encoding.UTF8.GetString(latest.Preview!["next.html"]);
        await Assert.That(html).Contains("lang=\"ja\"");
        var steps = html.IndexOf("<h2 id=\"stepshere\"", StringComparison.Ordinal);
        await Assert.That(steps).IsGreaterThan(0);
        await Assert.That(html).Contains("href=\"#stepshere\">Go</a>");
        foreach (var id in new[] { "three", "steps.here", "section", "install-setup" })
        {
            await Assert.That(html[..steps]).Contains($"id=\"{id}\"");
            await Assert.That(html[steps..]).DoesNotContain($"id=\"{id}\"");
        }
        await Assert.That(html).DoesNotContain("id=\"two\"");
    }
}
