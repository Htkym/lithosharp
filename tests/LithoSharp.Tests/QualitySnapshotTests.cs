using System.Security.Cryptography;
using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.HtmlParsing;
using LithoSharp.Pages;
using LithoSharp.Quality;
using LithoSharp.Routing;

namespace LithoSharp.Tests;

public sealed class QualitySnapshotTests
{
    [Test]
    public async Task IntegratedSnapshotsPreserveFrozenDiagnosticsAndResourceClosure()
    {
        var index = Document("Home", "/index.html", """
            <a href='guide.html#legacy'>OK</a>
            <a href='guide.html#missing'>Missing</a>
            <a href='guide.html#missing'>Duplicate</a>
            <link rel=stylesheet href='styles/root.css'>
            <img src='images/from-html.png'>
            <div style='background:url(missing-inline.png)'></div>
            """);
        var guide = Document("Guide", "/guide.html", "<p id=x></p><p id=x></p><a name=legacy></a>");
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["index.html"] = index,
            ["guide.html"] = guide,
            ["isolated.html"] = Document("Island", "/isolated.html", string.Empty),
            ["styles/root.css"] = "@import \"nested.css\"; /* url(ignored.png) */",
            ["styles/nested.css"] = """p{background:url('../images/\66rom-css.png')}""",
        };
        string[] assets = ["styles/root.css", "styles/nested.css", "images/from-html.png", "images/from-css.png", "unused.png"];
        var routes = files.Keys.Concat(assets).Distinct(StringComparer.Ordinal).ToDictionary(path => path,
            path => SiteRoute.ForFile(path, "https://example.test/"), StringComparer.Ordinal);
        await using var owner = new BuildHtmlFacts(default, rawDemand: HtmlRawFactsDemand.Quality);
        foreach (var html in files.Where(pair => pair.Key.EndsWith(".html", StringComparison.Ordinal)))
            owner.Get(html.Value, default);
        var before = owner.Counters.ParseCount;
        await owner.BeginQualityAsync();
        var reads = new Dictionary<string, int>(StringComparer.Ordinal);
        var report = await SiteQualityValidator.ValidateAsync("https://example.test/", files.Keys.ToArray(),
            (path, _) =>
            {
                reads[path] = reads.GetValueOrDefault(path) + 1;
                return Task.FromResult(files[path]);
            },
            routes, assets.ToHashSet(StringComparer.Ordinal), new Dictionary<string, SiteRoute>(), new(), default, sharedFacts: owner);
        var expected = new SiteQualityReport([
            new("LSQ001", SiteDiagnosticSeverity.Error, "Internal target 'missing-inline.png' does not exist in this site.", new("index.html", 8, 1)),
            new("LSQ002", SiteDiagnosticSeverity.Error, "Anchor 'missing' does not exist in 'guide.html'.", new("index.html", 4, 1)),
            new("LSQ002", SiteDiagnosticSeverity.Error, "Anchor 'missing' does not exist in 'guide.html'.", new("index.html", 5, 1)),
            new("LSQ007", SiteDiagnosticSeverity.Warning, "Page is not reachable from the site's home page.", new("isolated.html")),
            new("LSQ008", SiteDiagnosticSeverity.Warning, "Registered asset is not reachable through HTML, CSS or declared transitive references.", new("unused.png")),
        ]);
        await Assert.That(report.Format(SiteDiagnosticFormat.Json)).IsEqualTo(expected.Format(SiteDiagnosticFormat.Json));
        await Assert.That(owner.Counters.ParseCount).IsEqualTo(before);
        await Assert.That(before).IsEqualTo(3);
        await Assert.That(reads.Count == files.Count && reads.Values.All(count => count == 1)).IsTrue();
        var guideSnapshot = report.HtmlReferences.Single(page => page.Identity.OutputPath == "guide.html");
        await Assert.That(string.Join(",", guideSnapshot.Anchors.Select(anchor => anchor.Decoded))).IsEqualTo("x,x,legacy");
        await Assert.That(guideSnapshot.Metadata.Count).IsEqualTo(4);
        await Assert.That(report.CssReferences.Single(css => css.OutputPath == "styles/nested.css")
            .References.Single().ResolvedUrl!.AbsoluteUri).IsEqualTo("https://example.test/images/from-css.png");
        await Assert.That(report.HtmlReferences.All(page => page.Coverage.Where(c => c.Projection != HtmlFactsProjection.Search)
            .All(c => c.Status == HtmlFactsCoverageStatus.Complete))).IsTrue();
        var rawIndex = report.HtmlReferences.Single(page => page.Identity.OutputPath == "index.html");
        var decodedFacts = await owner.GetQualityAsync(index, default);
        var decodedIndex = BuildHtmlFacts.BindDecodedQuality(decodedFacts.Facts, rawIndex.Identity, rawIndex.PageUrl, default);
        await Assert.That(rawIndex.CssReferences.Single().Decoded).IsEqualTo("background:url(missing-inline.png)");
        await Assert.That(decodedIndex.CssReferences.Single().Decoded).IsEqualTo(rawIndex.CssReferences.Single().Decoded);
        await Assert.That(decodedIndex.CssReferences.Single().UnresolvedValue).IsEqualTo("missing-inline.png");
        await Assert.That(decodedIndex.CssReferences.Single().Source is null).IsTrue();
        await Assert.That(owner.Counters.ParseCount).IsEqualTo(before);
        await owner.ReleaseAsync();
        await Assert.That(owner.Counters.EntryCount).IsEqualTo(0);
    }

    private static string Document(string title, string canonical, string body) =>
        "<!doctype html><title>" + title + "</title><link rel=canonical href='" + canonical + "'>\n"
        + "<meta name=description content=D><meta property=og:title content=T><meta property=og:description content=D><meta property=og:url content='" + canonical + "'>\n"
        + body;
}
