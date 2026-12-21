using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Diagnostics;
using LithoSharp.HtmlParsing;
using LithoSharp.Quality;
using LithoSharp.Routing;

namespace LithoSharp.Tests;

public sealed class HtmlFactsCacheTests
{
    private const string BaseUrl = "https://example.test/sub/";
    [Test]
    public async Task InspectionBindsRawBytesAndDetectsSameLengthMutationAndCancellationBeforePublish()
    {
        using var workspace = new TemporaryWorkspace();
        var path = Path.Combine(workspace.Root, "index.html");
        const string content = "<!doctype html>\r\n<title>😀 Old</title>";
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(true));
        var inspected = new Dictionary<string, CachedBuildArtifact>();
        var read = await SiteFiles.ReadQualityTextAsync(workspace.Root, "index.html", inspected, default);
        await Assert.That(read).IsEqualTo(content);
        await Assert.That(inspected["index.html"].Sha256).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path))));
        await SiteFiles.VerifyQualityTextAsync(workspace.Root, inspected["index.html"], default);
        var timestamp = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, content.Replace("Old", "New", StringComparison.Ordinal), new UTF8Encoding(true));
        File.SetLastWriteTimeUtc(path, timestamp);
        await Assert.That(async () => await SiteFiles.VerifyQualityTextAsync(workspace.Root, inspected["index.html"], default)).Throws<IOException>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.That(async () => await SiteFiles.VerifyQualityTextAsync(workspace.Root, inspected["index.html"], cancellation.Token)).Throws<OperationCanceledException>();
        File.Delete(path); // Both inspection and verification released their handles, including failure paths.
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    [Arguments("schema")]
    [Arguments("integrity")]
    [Arguments("truncated")]
    [Arguments("oversized")]
    public async Task CorruptFactsSafelyReparseAndRepair(string corruption)
    {
        using var workspace = new TemporaryWorkspace();
        var partition = Path.Combine(workspace.Root, "cache");
        var html = Page("", "Home", "<style>body{color:red}</style>😀");
        using (var first = new SiteHtmlFactsCache(partition))
        {
            await first.GetAsync(html, default);
            await first.PublishAsync();
        }
        var path = Directory.GetFiles(Path.Combine(partition, "html-facts")).Single();
        if (corruption == "truncated")
            await File.WriteAllTextAsync(path, "{");
        else if (corruption == "oversized")
            await File.WriteAllBytesAsync(path, new byte[SiteHtmlFactsCache.MaxRecordBytes + 1]);
        else
        {
            var value = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            value[corruption == "schema" ? "Schema" : "Integrity"] = "foreign";
            await File.WriteAllTextAsync(path, value.ToJsonString());
        }
        using (var repaired = new SiteHtmlFactsCache(partition))
        {
            var facts = await repaired.GetAsync(html, default);
            await Assert.That(facts.Title).IsEqualTo("Home");
            await Assert.That(repaired.ParseCount).IsEqualTo(1);
            await repaired.PublishAsync();
        }
        using var hit = new SiteHtmlFactsCache(partition);
        await hit.GetAsync(html, default);
        await Assert.That(hit.HitCount).IsEqualTo(1);
    }

    [Test]
    public async Task SameLengthSameTimestampUpdateUsesContentHash()
    {
        using var workspace = new TemporaryWorkspace();
        var path = Path.Combine(workspace.Root, "source.html");
        var partition = Path.Combine(workspace.Root, "cache");
        await File.WriteAllTextAsync(path, Page("", "Home", "<h2 id=old>A</h2>"));
        var timestamp = File.GetLastWriteTimeUtc(path);
        using (var first = new SiteHtmlFactsCache(partition))
        {
            await first.GetAsync(await File.ReadAllTextAsync(path), default);
            await first.PublishAsync();
        }
        await File.WriteAllTextAsync(path, Page("", "Home", "<h2 id=new>A</h2>"));
        File.SetLastWriteTimeUtc(path, timestamp);
        using var second = new SiteHtmlFactsCache(partition);
        var facts = await second.GetAsync(await File.ReadAllTextAsync(path), default);
        await Assert.That(second.ParseCount).IsEqualTo(1);
        await Assert.That(facts.Anchors).IsEquivalentTo(["new"]);
    }

    [Test]
    public async Task CancellationAndIncompleteCoverageDiscardPendingFactsAndReleaseOwner()
    {
        using var workspace = new TemporaryWorkspace();
        var cache = new SiteHtmlFactsCache(Path.Combine(workspace.Root, "cache"));
        using var cancellation = new CancellationTokenSource();
        var html = Page("", "Home", "");
        var files = new[] { "index.html", "second.html" };
        Task<string> Read(string path, CancellationToken token)
        {
            if (path == "second.html")
                cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(html);
        }
        await Assert.That(async () => await SiteQualityValidator.ValidateAsync(BaseUrl, files, Read,
            files.ToDictionary(path => path, path => SiteRoute.ForFile(path, BaseUrl)), new HashSet<string>(),
            new Dictionary<string, SiteRoute>(), new(), cancellation.Token, factsCache: cache)).Throws<OperationCanceledException>();
        await Assert.That(cache.PendingBytes > 0).IsTrue();
        cache.Dispose();
        await Assert.That(cache.PendingBytes).IsEqualTo(0);
        await Assert.That(Directory.Exists(Path.Combine(workspace.Root, "cache", "html-facts"))).IsFalse();
        await Assert.That(async () => await cache.GetAsync(html, default)).Throws<ObjectDisposedException>();
        using var fresh = new SiteHtmlFactsCache(Path.Combine(workspace.Root, "cache"));
        await Assert.That(async () => await fresh.GetAsync(Page("", "Home", "<template shadowrootmode=open></template>"), default)).Throws<HtmlFactsIncompleteException>();
        await Assert.That(async () => await fresh.GetAsync(Page("", "Home", string.Concat(Enumerable.Repeat("<div>", 520))), default)).Throws<HtmlFactsIncompleteException>();
        await Assert.That(fresh.PendingBytes).IsEqualTo(0);
        await fresh.GetAsync(html, default);
        await Assert.That(fresh.ParseCount).IsEqualTo(3);
    }

    [Test]
    public async Task BoundedAdmissionEvictionAndLargeRecordFallback()
    {
        using var workspace = new TemporaryWorkspace();
        var partition = Path.Combine(workspace.Root, "cache");
        for (var generation = 0; generation < 2; generation++)
        {
            using var cache = new SiteHtmlFactsCache(partition);
            for (var index = 0; index < SiteHtmlFactsCache.MaxRecords + 1; index++)
                await cache.GetAsync(Page("", $"Home {generation}/{index}", ""), default);
            await Assert.That(cache.PendingBytes <= SiteHtmlFactsCache.MaxBytes).IsTrue();
            await cache.PublishAsync();
            var files = new DirectoryInfo(Path.Combine(partition, "html-facts")).GetFiles();
            await Assert.That(files.Length <= SiteHtmlFactsCache.MaxRecords).IsTrue();
            await Assert.That(files.Sum(file => file.Length) <= SiteHtmlFactsCache.MaxBytes).IsTrue();
            await Assert.That(files.All(file => file.Extension == ".json")).IsTrue();
        }
        using var large = new SiteHtmlFactsCache(partition);
        await large.GetAsync(Page("", new string('x', SiteHtmlFactsCache.MaxRecordBytes), ""), default);
        await Assert.That(large.PendingBytes).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task RawRequiredUsesSharedOriginsWithoutAdmittingDecodedRecords(bool seedDecodedCache, bool alreadyParsed)
    {
        using var workspace = new TemporaryWorkspace();
        var partition = Path.Combine(workspace.Root, "cache");
        var html = Page("", "Home", "😀<a href='target.html?q=a&amp;b'>Link</a>");
        if (seedDecodedCache)
        {
            using var seed = new SiteHtmlFactsCache(partition);
            await seed.GetAsync(html, default);
            await seed.PublishAsync();
        }
        var before = CacheSnapshot(workspace.Root);
        await using var owner = new BuildHtmlFacts(default, rawDemand: HtmlRawFactsDemand.Quality);
        if (alreadyParsed)
            await owner.GetAsync(html, default);
        await owner.BeginQualityAsync();
        using var cache = new SiteHtmlFactsCache(partition, owner);
        var facts = await cache.GetAsync(html, default);
        await Assert.That(facts.Title).IsEqualTo("Home");
        await Assert.That(QualityHtmlFacts.Attribute(facts.Elements.Single(element => element.Name == "a"), "href"))
            .IsEqualTo("target.html?q=a&b");
        await cache.GetAsync(html, default);
        var raw = await owner.GetQualityRawAsync(html, default);
        var href = raw.Elements.Single(element => element.Name == "a").Attributes.Single(attribute => attribute.Name == "href").Value;
        await Assert.That(href.Decoded).IsEqualTo("target.html?q=a&b");
        await Assert.That(href.Raw).IsEqualTo("target.html?q=a&amp;b");
        await Assert.That(html.Substring(href.Source.Start, href.Source.Length)).IsEqualTo(href.Raw);
        await Assert.That(owner.Counters.ParseCount).IsEqualTo(1);
        await Assert.That(cache.ParseCount).IsEqualTo(alreadyParsed ? 0 : 1);
        await Assert.That(cache.HitCount).IsEqualTo(0);
        await Assert.That(cache.PendingBytes).IsEqualTo(0);
        await cache.PublishAsync();
        await Assert.That(CacheSnapshot(workspace.Root)).IsEquivalentTo(before);
        // A decoded-only consumer can still reuse an existing record after the raw build.
        if (seedDecodedCache)
        {
            using var decoded = new SiteHtmlFactsCache(partition);
            await Assert.That((await decoded.GetAsync(html, default)).Title).IsEqualTo("Home");
            await Assert.That(decoded.HitCount).IsEqualTo(1);
            await Assert.That(decoded.ParseCount).IsEqualTo(0);
        }
    }

    [Test]
    public async Task RawRequiredCancellationDoesNotAdmitRecordsOrStartCanceledParse()
    {
        using var workspace = new TemporaryWorkspace();
        using var buildCancellation = new CancellationTokenSource();
        using var consumerCancellation = new CancellationTokenSource();
        await using var owner = new BuildHtmlFacts(buildCancellation.Token, rawDemand: HtmlRawFactsDemand.Quality);
        using var cache = new SiteHtmlFactsCache(Path.Combine(workspace.Root, "cache"), owner);
        consumerCancellation.Cancel();
        await Assert.That(async () => await cache.GetAsync("<title>Home</title>", consumerCancellation.Token))
            .Throws<OperationCanceledException>();
        await Assert.That(owner.Counters.ParseCount).IsEqualTo(0);
        await cache.GetAsync("<title>Home</title>", default);
        buildCancellation.Cancel();
        await Assert.That(async () => await cache.GetAsync("<title>Home</title>", default))
            .Throws<OperationCanceledException>();
        await Assert.That(cache.ParseCount).IsEqualTo(1);
        await Assert.That(cache.PendingBytes).IsEqualTo(0);
        await cache.PublishAsync();
        await Assert.That(CacheSnapshot(workspace.Root)).IsEmpty();
    }

    private static string Page(string path, string title, string body) =>
        $"<!doctype html><html><head><title>{title}</title><link rel='canonical' href='{BaseUrl}{path}'><meta name='description' content='Description'><meta property='og:title' content='{title}'><meta property='og:description' content='Description'><meta property='og:url' content='{BaseUrl}{path}'></head><body>{body}</body></html>";
    private static string[] Snapshot(string output) => Directory.GetFiles(output, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => Path.GetRelativePath(output, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
    private static string[] CacheSnapshot(string root) => Directory.GetFiles(root, "*.json", SearchOption.AllDirectories)
        .Where(path => Path.GetFileName(Path.GetDirectoryName(path)) == "html-facts")
        .Order(StringComparer.Ordinal).Select(path => path + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
}
