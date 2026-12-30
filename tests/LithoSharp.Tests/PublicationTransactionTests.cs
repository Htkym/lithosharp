using System.Security.Cryptography;
using System.Text.Json;
using TUnit.Core.Enums;

namespace LithoSharp.Tests;

public sealed class PublicationTransactionTests
{
    private static BuildRequest Setup(TemporaryWorkspace work)
    {
        var project = Path.Combine(work.Root, "lithosharp.json");
        File.WriteAllText(project, "{}");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "content")).FullName, "a.md"), "# Original");
        return new(project, Path.Combine(work.Root, "dist"), Path.Combine(work.Root, "state"));
    }

    private static string Source(TemporaryWorkspace work) => Path.Combine(work.Root, "content", "a.md");
    private static string Manifest(BuildRequest request) => Directory.GetFiles(request.StateDir!, "*.json")
        .Single(path => !path.EndsWith(".meta.json", StringComparison.Ordinal));

    [Test]
    public async Task NewLinkedCompileItemsInvalidateProjectReferences()
    {
        using var work = new TemporaryWorkspace();
        var project = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "lib")).FullName, "Lib.csproj");
        File.WriteAllText(project, """<Project><ItemGroup><Compile Include="../shared/**/*.cs" /></ItemGroup></Project>""");
        var shared = Directory.CreateDirectory(Path.Combine(work.Root, "shared", "nested"));
        string Stamp() => CompilerBridge.ProjectStamp(work.Root, [project], false, true);
        var before = Stamp();
        File.WriteAllText(Path.Combine(shared.FullName, "New.cs"), "public class NewType {}");
        await Assert.That(Stamp()).IsNotEqualTo(before);
    }

    [Test]
    public async Task SharedStateKeepsResolvedLinksSeparateForEachOutput()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var target = Path.Combine(work.Root, "content", "target.md");
        var third = Path.Combine(work.Root, "content", "other.md");
        File.WriteAllText(Source(work), "# Guide\n\n[Open](target.md)");
        File.WriteAllText(third, "# Other");
        const string original = "---\nroute: original\n---\n# Target";
        File.WriteAllText(target, original);
        await new SiteBuild().RunAsync(request, default);
        File.WriteAllText(target, "---\nroute: replacement\n---\n# Target");
        await new SiteBuild().RunAsync(request with { Output = Path.Combine(work.Root, "another") }, default);
        File.WriteAllText(target, original);
        File.AppendAllText(third, "\n\nMore");
        var result = await new SiteBuild().RunAsync(request, default);
        await Assert.That(File.ReadAllText(Path.Combine(result.Directory, "a.html"))).Contains("href=\"/original.html\"");
    }

    [Test]
    public async Task NavigationChangesReuseBodiesAndRebindOnlyLinksToMovedSources()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var target = Path.Combine(work.Root, "content", "target.md");
        File.WriteAllText(Source(work), "# Guide\n\n[Open](target.md?view=full#topic)");
        File.WriteAllText(target, "# Topic");
        await new SiteBuild().RunAsync(request, default);
        File.WriteAllText(Path.Combine(work.Root, "content", "new.md"), "# New guide");
        var added = await new SiteBuild().RunAsync(request, default);
        await Assert.That(added.ParsedPages).IsEqualTo(1);
        var first = Path.Combine(added.Directory, "a.html");
        await Assert.That(File.ReadAllText(first)).Contains("New guide");
        File.WriteAllText(target, "---\nroute: moved\n---\n# Topic");
        var moved = await new SiteBuild().RunAsync(request, default);
        await Assert.That(moved.ParsedPages).IsEqualTo(2);
        await Assert.That(File.ReadAllText(first)).Contains("href=\"/moved.html?view=full#topic\"");
        File.Delete(target);
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>().WithMessageContaining("LMD003");
        await Assert.That(File.Exists(Path.Combine(added.Directory, "moved.html"))).IsTrue();
    }

    [Test]
    public async Task IdenticalSourcesRetainTheirOwnRelativeLinksInTheCache()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        foreach (var name in new[] { "first", "second" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(work.Root, "content", name)).FullName;
            File.WriteAllText(Path.Combine(folder, "intro.md"), "# Intro\n\n[Next](next.md)");
            File.WriteAllText(Path.Combine(folder, "next.md"), "# Next");
        }
        await new SiteBuild().RunAsync(request, default);
        File.AppendAllText(Source(work), "\n\nOne edit");
        var changed = await new SiteBuild().RunAsync(request, default);
        await Assert.That(changed.ParsedPages).IsEqualTo(1);
        foreach (var name in new[] { "first", "second" })
            await Assert.That(File.ReadAllText(Path.Combine(changed.Directory, name, "intro.html"))).Contains($"href=\"/{name}/next.html\"");
    }

    [Test]
    public async Task LayoutEditsReuseBodiesButUrlChangesRebuildRelativeLinks()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        File.WriteAllText(Source(work), "# Guide\n\n[More](next.md)");
        File.WriteAllText(Path.Combine(work.Root, "content", "next.md"), "# Next");
        await new SiteBuild().RunAsync(request, default);
        File.WriteAllText(request.Project, """{"footer":"New footer"}""");
        var layout = await new SiteBuild().RunAsync(request, default);
        await Assert.That(layout.ParsedPages).IsEqualTo(0);
        await Assert.That(File.ReadAllText(Path.Combine(layout.Directory, "a.html"))).Contains("New footer");
        File.WriteAllText(request.Project, """{"routePrefix":"guide","site":{"baseUrl":"https://docs.example.org/v2/"}}""");
        var routed = await new SiteBuild().RunAsync(request, default);
        await Assert.That(File.ReadAllText(Path.Combine(routed.Directory, "guide", "a.html"))).Contains("href=\"/v2/guide/next.html\"");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task EditingALinkedFileDuringValidationCannotCommitAnIncorrectHash(bool unlink, bool verify)
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var target = Path.Combine(request.Output!, "a.html");
        var files = AtomicPublisher.Files(request.Output!).ToDictionary(
            f => Path.GetRelativePath(request.Output!, f.FullName).Replace('\\', '/'), f => File.ReadAllBytes(f.FullName));
        using (var publisher = new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null))
        {
            var index = BuildCacheStore.Read(publisher.MetadataPath, SiteJson.Default.StageCacheIndex)!;
            publisher.Inspect(index, verify);
            void Change()
            {
                var edited = files["a.html"].ToArray();
                edited[^1] ^= 1;
                File.WriteAllBytes(target, edited);
                File.SetLastWriteTimeUtc(target, verify
                    ? new DateTime(index.Outputs.Single(x => x.Path == "a.html").LastWriteUtcTicks, DateTimeKind.Utc)
                    : DateTime.UtcNow.AddMinutes(-5));
                if (unlink)
                    File.Delete(target);
            }
            try
            {
                publisher.Publish(index.Fingerprint, files, [], Change, false, default);
                await Assert.That(File.ReadAllBytes(target).SequenceEqual(files["a.html"])).IsTrue();
            }
            catch (IOException error)
            {
                await Assert.That(error.Message).Contains("changed during publication");
            }
        }
        await new SiteBuild().RunAsync(request, default);
        await Assert.That(File.ReadAllBytes(target).SequenceEqual(files["a.html"])).IsTrue();
    }

    [Test]
    [Arguments(false, true)]
    [Arguments(true, true)]
    [Arguments(true, false)]
    public async Task ALinkIntroducedDuringValidationCannotReplaceOrEscapeThePublishedTree(bool staging, bool reuse)
    {
        using var work = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var sentinel = Path.Combine(outside.Root, "private.txt");
        File.WriteAllText(sentinel, "Private");
        var link = Path.Combine(work.Root, "link");
        await GeneratedSiteInspectorTests.CreateDirectoryLink(link, outside.Root);
        using var publisher = new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null);
        var index = BuildCacheStore.Read(publisher.MetadataPath, SiteJson.Default.StageCacheIndex)!;
        publisher.Inspect(index, true);
        var files = reuse ? index.Outputs.ToDictionary(f => f.Path, f => publisher.Reuse(f.Path)!)
            : new Dictionary<string, byte[]> { ["a.html"] = "Changed"u8.ToArray() };
        void Inject()
        {
            var directory = staging ? Directory.GetDirectories(request.StateDir!, "staging-*").Single() : request.Output!;
            Directory.Move(link, Path.Combine(directory, ".unexpected"));
        }
        try
        {
            await Assert.That(() => publisher.Publish("new", files, [], Inject, false, default))
                .Throws<IOException>().WithMessageContaining("link");
            await Assert.That(File.ReadAllText(sentinel)).IsEqualTo("Private");
            await Assert.That(File.ReadAllText(Path.Combine(request.Output!, "a.html"))).Contains("Original");
            await Assert.That(Directory.GetDirectories(request.StateDir!, "staging-*")).IsEmpty();
        }
        finally
        {
            if (!staging)
                Directory.Delete(Path.Combine(request.Output!, ".unexpected"));
        }
    }

    [Test]
    public async Task AnIncompleteFirstPublicationCannotBecomeTheCurrentSite()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        using var publisher = new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null);
        var files = new Dictionary<string, byte[]> { ["a.html"] = "Page"u8.ToArray() };
        void RemovePage()
        {
            var staging = Directory.GetDirectories(request.StateDir!, "staging-*").Single();
            File.Delete(Path.Combine(staging, "a.html"));
        }
        await Assert.That(() => publisher.Publish("first", files, [], RemovePage, false, default))
            .Throws<IOException>().WithMessageContaining("staged files");
        await Assert.That(Directory.Exists(request.Output!)).IsFalse();
    }

    [Test]
    public async Task ReplacingTheStateDirectoryAfterPreparationCannotRedirectPageWrites()
    {
        using var work = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var state = Path.Combine(work.Root, "state");
        var root = Path.Combine(state, "pages", "key");
        await Assert.That(BuildCacheStore.PreparePages(root)).IsTrue();
        var target = Directory.CreateDirectory(Path.Combine(outside.Root, "pages", "key")).FullName;
        var sentinel = Path.Combine(target, "00.pack");
        File.WriteAllText(sentinel, "Private");
        Directory.Move(state, Path.Combine(work.Root, "saved"));
        await GeneratedSiteInspectorTests.CreateDirectoryLink(state, outside.Root);
        try
        {
            await Assert.That(() => BuildCacheStore.WritePages(root, 0, [], new())).Throws<InvalidOperationException>();
            await Assert.That(File.ReadAllText(sentinel)).IsEqualTo("Private");
        }
        finally
        {
            Directory.Delete(state);
        }
    }

    [Test]
    public async Task RedirectedPagePacksCannotReadOrWriteThroughADirectoryLink()
    {
        using var work = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var root = Directory.GetDirectories(Path.Combine(request.StateDir!, "pages")).Single();
        var target = Path.Combine(outside.Root, "private");
        Directory.Move(root, target);
        var pack = Directory.GetFiles(target, "*.pack").Single();
        var original = File.ReadAllBytes(pack);
        await GeneratedSiteInspectorTests.CreateDirectoryLink(root, target);
        try
        {
            File.AppendAllText(Source(work), "\n\nModified");
            var error = await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<Exception>();
            await Assert.That(error!.GetBaseException().Message).Contains("reparse point");
            await Assert.That(File.ReadAllBytes(pack).SequenceEqual(original)).IsTrue();
            await Assert.That(File.ReadAllText(Path.Combine(request.Output!, "a.html"))).DoesNotContain("Modified");
        }
        finally
        {
            Directory.Delete(root);
        }
    }

    [Test]
    public async Task ActiveMdxRequiresARenderer()
    {
        using var work = new TemporaryWorkspace();
        var site = new DocsSite { Pages = [new("a.mdx", "# Demo\n\n<Counter />")] };
        await Assert.That(() => site.BuildAsync(work.Root)).Throws<InvalidDataException>().WithMessageContaining("Configure the MDX renderer");
    }

    [Test, RunOn(OS.Linux)]
    public async Task AFileLinkCannotSupplyTheCachedOutputStamp()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        using var publisher = new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null);
        var index = BuildCacheStore.Read(publisher.MetadataPath, SiteJson.Default.StageCacheIndex)!;
        var target = Path.Combine(request.Output!, "a.html");
        var saved = Path.Combine(work.Root, "saved.html");
        File.Move(target, saved);
        File.CreateSymbolicLink(target, saved);
        await Assert.That(() => publisher.Inspect(index, verifyHashes: false))
            .Throws<IOException>().WithMessageContaining("link");
    }

    [Test]
    public async Task ReusesUnchangedPagesAndRecoversFromDamagedCacheData()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var second = Path.Combine(work.Root, "content", "b.md");
        File.WriteAllText(second, "# B\n\n[See A](a.md#original)");
        var initial = await new SiteBuild().RunAsync(request, default);
        await Assert.That(initial.ParsedPages).IsEqualTo(2);
        File.AppendAllText(Source(work), "\n\nEdited.");
        var changed = await new SiteBuild().RunAsync(request, default);
        await Assert.That(changed.ParsedPages).IsEqualTo(1);
        var clean = await new SiteBuild().RunAsync(request with
        {
            Output = Path.Combine(work.Root, "clean"),
            StateDir = Path.Combine(work.Root, "clean-state")
        }, default);
        await Assert.That(changed.Files.SequenceEqual(clean.Files)).IsTrue();
        foreach (var name in clean.Files)
            await Assert.That(File.ReadAllBytes(Path.Combine(changed.Directory, name))
                .SequenceEqual(File.ReadAllBytes(Path.Combine(clean.Directory, name)))).IsTrue();

        foreach (var pack in Directory.GetFiles(Path.Combine(request.StateDir!, "pages"), "*.pack", SearchOption.AllDirectories))
            File.WriteAllText(pack, "{");
        File.AppendAllText(Source(work), "\n\nAgain.");
        await Assert.That((await new SiteBuild().RunAsync(request, default)).ParsedPages).IsEqualTo(2);
        File.WriteAllText(Directory.GetFiles(request.StateDir!, "*.meta.json").Single(), "null");
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsFalse();
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsTrue();
        File.WriteAllText(Source(work), "# Moved");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>()
            .WithMessageContaining("b.md(3,9): LMD005");
    }

    [Test]
    public async Task EditingOneSourceReplacesOnlyItsPackAndKeepsNeighboursCoherent()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var body = string.Concat(Enumerable.Repeat("See [original](a.md#original). 日本語 & < > / \"text\".\n\n", 8));
        var directory = Path.GetDirectoryName(Source(work))!;
        for (var i = 0; i < 150; i++)
            File.WriteAllText(Path.Combine(directory, $"p{i}.md"), $"# Page {i}\n\n{body}");
        var initial = await new SiteBuild().RunAsync(request, default);
        var packs = Directory.GetFiles(Path.Combine(request.StateDir!, "pages"), "*.pack", SearchOption.AllDirectories);
        await Assert.That(packs.Length).IsGreaterThan(1);
        await Assert.That(packs.Length).IsLessThan(initial.ParsedPages);
        var saved = DateTime.UtcNow.AddDays(-1);
        foreach (var path in packs)
            File.SetLastWriteTimeUtc(path, saved);
        var first = Path.Combine(directory, "p0.md");
        File.AppendAllText(first, "Changed");
        var updated = await new SiteBuild().RunAsync(request, default);
        await Assert.That(updated.ParsedPages).IsEqualTo(1);
        var replaced = packs.Single(path => File.GetLastWriteTimeUtc(path) > saved.AddHours(1));
        File.WriteAllBytes(replaced, [1, 2, 3]);
        File.AppendAllText(Source(work), "\n\nEdit");
        var repaired = await new SiteBuild().RunAsync(request, default);
        await Assert.That(repaired.ParsedPages).IsGreaterThan(1);
        await Assert.That(repaired.ParsedPages).IsLessThan(initial.ParsedPages);
        File.AppendAllText(Source(work), "\n\nMore");
        var next = await new SiteBuild().RunAsync(request, default);
        await Assert.That(next.ParsedPages).IsEqualTo(1);
        await Assert.That(File.ReadAllText(Path.Combine(next.Directory, "llms-full.txt"))).Contains("Changed");
    }

    [Test]
    public async Task ABodyEditCanReuseAPublicAssetWithoutReadingItAgain()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var asset = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "public")).FullName, "cover.bin");
        File.WriteAllText(asset, "first");
        var output = Path.Combine(request.Output!, "cover.bin");
        await new SiteBuild().RunAsync(request, default);
        File.AppendAllText(Source(work), "\n\nMore.");
        using (File.Open(asset, FileMode.Open, FileAccess.Read, FileShare.None))
            await new SiteBuild().RunAsync(request, default);
        await Assert.That(File.ReadAllText(output)).IsEqualTo("first");
        File.WriteAllText(asset, "other");
        File.SetLastWriteTimeUtc(asset, DateTime.UtcNow.AddMinutes(-2));
        await new SiteBuild().RunAsync(request, default);
        await Assert.That(File.ReadAllText(output)).IsEqualTo("other");
    }

    [Test]
    public async Task UnchangedLengthAndTimestampStillInvalidateTheSnapshot()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work) with { VerifyHashes = true };
        var first = await new SiteBuild().RunAsync(request, default);
        var html = Path.Combine(first.Directory, "a.html");
        var script = File.ReadAllBytes(Path.Combine(first.Directory, "assets/search.js"));
        var input = Source(work);
        var timestamp = File.GetLastWriteTimeUtc(input);
        File.WriteAllText(input, "# Modified");
        File.SetLastWriteTimeUtc(input, timestamp);
        var next = await new SiteBuild().RunAsync(request, default);
        await Assert.That(next.Cached).IsFalse();
        await Assert.That(File.ReadAllText(html)).Contains("Modified");
        await Assert.That(File.ReadAllBytes(Path.Combine(first.Directory, "assets/search.js")).SequenceEqual(script)).IsTrue();
        var published = File.ReadAllBytes(html);
        timestamp = File.GetLastWriteTimeUtc(html);
        var modified = published.ToArray();
        modified[^1] ^= 1;
        File.WriteAllBytes(html, modified);
        File.SetLastWriteTimeUtc(html, timestamp);
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsFalse();
        await Assert.That(File.ReadAllBytes(html).SequenceEqual(published)).IsTrue();
        File.Delete(html);
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsFalse();
        await Assert.That(File.ReadAllText(html)).Contains("Modified");
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsTrue();
    }

    [Test]
    [Arguments("a.html/log.txt")]
    [Arguments("A.HTML/log.txt")]
    [Arguments("ASSETS")]
    public async Task FileDirectoryConflictCannotBePublishedOrPreviewed(string asset)
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var first = await new SiteBuild().RunAsync(request, default);
        var path = Path.Combine(first.Directory, "a.html");
        var original = File.ReadAllBytes(path);
        var conflicting = request with
        {
            Definition = new DocsSite { Assets = new Dictionary<string, byte[]> { [asset] = [42] } }
        };
        foreach (var preview in new[] { true, false })
        {
            var error = await Assert.That(() => new SiteBuild(preview).RunAsync(conflicting, default)).Throws<InvalidDataException>();
            await Assert.That(error!.Message).Contains("directory");
        }
        await Assert.That(File.ReadAllBytes(path).SequenceEqual(original)).IsTrue();
    }

    [Test]
    public async Task RenameRemovesTheOldRouteAndMirrorOnlyWhenTheyAreStillOwned()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var first = await new SiteBuild().RunAsync(request, default);
        var old = Path.Combine(first.Directory, "a.html");
        var mirror = Path.Combine(first.Directory, "a.md");
        var captured = File.ReadAllBytes(mirror);
        File.WriteAllText(mirror, "Manual edit");
        File.WriteAllText(Source(work), "---\nroute: new-view\n---\n# New");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<IOException>();
        await Assert.That(File.ReadAllText(old)).Contains("Original");
        await Assert.That(File.ReadAllText(mirror)).IsEqualTo("Manual edit");
        File.WriteAllBytes(mirror, captured);
        var moved = await new SiteBuild().RunAsync(request, default);
        await Assert.That(moved.Files).Contains("new-view.html");
        await Assert.That(moved.Files).Contains("new-view.md");
        await Assert.That(File.Exists(old) || File.Exists(mirror)).IsFalse();
        await Assert.That(File.ReadAllText(Path.Combine(moved.Directory, "llms.txt"))).Contains("new-view.md");
    }

    [Test]
    [Arguments("lithosharp.json")]
    [Arguments("content/a.md")]
    [Arguments("public/upload.json")]
    [Arguments("dist/upload.json")]
    [Arguments("state/upload.json")]
    [Arguments("assets/theme.css")]
    public async Task DeploymentCannotOverwriteAnInputOrPublishAdministrativeFiles(string name)
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work) with { DeployManifest = Path.Combine(work.Root, name) };
        File.WriteAllText(request.Project, """{"theme":{"cssFiles":["assets/theme.css"]}}""");
        var style = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Root, "assets")).FullName, "theme.css");
        File.WriteAllText(style, "body{color:navy}");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(Source(work))).IsEqualTo("# Original");
        await Assert.That(File.ReadAllText(style)).IsEqualTo("body{color:navy}");
        await Assert.That(File.ReadAllText(request.Project)).Contains("cssFiles");
        await Assert.That(Directory.Exists(request.Output)).IsFalse();
    }

    [Test]
    public async Task UnrelatedManifestSurvivesAndGeneratedManifestCanBeRefreshed()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work) with { DeployManifest = Path.Combine(work.Root, "artifacts.json") };
        File.WriteAllText(request.DeployManifest, "private");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<IOException>();
        await Assert.That(File.ReadAllText(request.DeployManifest)).IsEqualTo("private");
        File.Delete(request.DeployManifest);
        await new SiteBuild().RunAsync(request, default);
        var first = File.ReadAllBytes(request.DeployManifest);
        File.Delete(request.DeployManifest);
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsTrue();
        await Assert.That(File.ReadAllBytes(request.DeployManifest).SequenceEqual(first)).IsTrue();
        File.WriteAllText(Source(work), "# Edited");
        var result = await new SiteBuild().RunAsync(request, default);
        using var report = JsonDocument.Parse(File.ReadAllBytes(request.DeployManifest));
        var rows = report.RootElement.EnumerateArray().ToArray();
        await Assert.That(rows.Select(x => x.GetProperty("path").GetString()).SequenceEqual(result.Files)).IsTrue();
        foreach (var row in rows)
        {
            var bytes = File.ReadAllBytes(Path.Combine(result.Directory, row.GetProperty("path").GetString()!));
            await Assert.That(row.GetProperty("sha256").GetString()).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(bytes)));
            await Assert.That(row.GetProperty("size").GetInt64()).IsEqualTo(bytes.LongLength);
        }
    }

    [Test]
    public async Task CancellationOrLateFileCannotDestroyExistingOutput()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var old = Path.Combine(request.Output!, "a.html");
        var other = Path.Combine(request.Output!, "work-in-progress");
        var artifacts = new Dictionary<string, byte[]> { ["a.html"] = "candidate"u8.ToArray() };
        using (var publisher = new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null))
        {
            using var cancel = new CancellationTokenSource();
            await Assert.That(() => publisher.Publish("new", artifacts, [], cancel.Cancel, false, cancel.Token))
                .Throws<OperationCanceledException>();
            await Assert.That(() => publisher.Publish("new", artifacts, [], () => File.WriteAllText(other, "mine"), false, default))
                .Throws<IOException>();
        }
        await Assert.That(File.ReadAllText(other)).IsEqualTo("mine");
        await Assert.That(File.ReadAllText(old)).Contains("Original");
        await Assert.That(Directory.GetDirectories(request.StateDir!, "staging-*")).IsEmpty();
    }

    [Test, RunOn(OS.Windows)]
    public async Task BrieflyOpenPageDoesNotLoseTheNextPublication()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var pending = Manifest(request) + ".pending";
        var html = Path.Combine(request.Output!, "a.html");
        File.WriteAllText(Source(work), "# New version");
        Task<BuildOutput> publishing;
        using (File.OpenRead(html))
        {
            await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<IOException>();
            await Assert.That(File.ReadAllText(html)).Contains("Original");
            await Assert.That(File.Exists(pending)).IsFalse();
            publishing = Task.Run(() => new SiteBuild().RunAsync(request, default));
            await Assert.That(SpinWait.SpinUntil(() => File.Exists(pending) || publishing.IsCompleted, TimeSpan.FromSeconds(10))).IsTrue();
        }
        await publishing;
        await Assert.That(File.ReadAllText(html)).Contains("New version");
        await Assert.That(File.Exists(pending)).IsFalse();
        await Assert.That((await new SiteBuild().RunAsync(request, default)).Cached).IsTrue();
    }

    [Test]
    public async Task InterruptedDirectorySwapRestoresTheLastPublishedSiteBeforeValidation()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var state = Manifest(request);
        File.Copy(state, state + ".pending");
        Directory.Move(request.Output!, state + ".previous");
        File.WriteAllText(Source(work), "# Wrong\n\n[missing](#missing)");
        await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(Path.Combine(request.Output!, "a.html"))).Contains("Original");
        await Assert.That(File.Exists(state + ".pending")).IsFalse();
        await Assert.That(Directory.Exists(state + ".previous")).IsFalse();
    }

    [Test]
    public async Task ACompletedSwapRecoversItsVerifiedManifest()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        await new SiteBuild().RunAsync(request, default);
        var state = Manifest(request);
        File.Move(state, state + ".pending");
        var recovered = await new SiteBuild().RunAsync(request, default);
        await Assert.That(recovered.Cached).IsTrue();
        await Assert.That(File.Exists(state)).IsTrue();
        await Assert.That(File.Exists(state + ".pending")).IsFalse();
    }

    [Test]
    [Arguments("{\"files\":null}")]
    [Arguments("null")]
    [Arguments("{\"fingerprint\":\"fake\",\"warnings\":[],\"files\":[]}")]
    public async Task MalformedOrEmptyOwnershipNeverDeletesFiles(string state)
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        var site = await new SiteBuild().RunAsync(request, default);
        File.WriteAllText(Manifest(request), state);
        var error = await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<Exception>();
        await Assert.That(error is IOException or InvalidDataException).IsTrue();
        await Assert.That(File.ReadAllText(Path.Combine(site.Directory, "a.html"))).Contains("Original");
    }

    [Test]
    public async Task OnlyOneWriterCanLeaseAnOutputAndFailureReleasesTheLease()
    {
        using var work = new TemporaryWorkspace();
        var request = Setup(work);
        using (new AtomicPublisher(work.Root, request.Output!, request.StateDir!, null))
            await Assert.That(() => new SiteBuild().RunAsync(request, default)).Throws<IOException>();
        await new SiteBuild().RunAsync(request, default);
        await Assert.That(Directory.GetFiles(request.StateDir!, "*.lock").Length).IsEqualTo(1);
    }
}
