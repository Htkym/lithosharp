using LithoSharp.Diagnostics;
using LithoSharp.Testing;

namespace LithoSharp.Tests;

public sealed class SiteTestHostTests
{
    private sealed class Factory : ISiteFactory
    {
        public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DocsSite
            {
                Site = new() { BaseUrl = "https://example.org/book/" },
                UrlStyle = "clean",
                ContentDir = "guide"
            });
    }

    [Test]
    public async Task FactoryIsIsolatedAndCleanupDoesNotTouchSources()
    {
        using var workspace = new TemporaryWorkspace();
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(workspace.Root, "guide")).FullName, "one.md");
        File.WriteAllText(source, "# One\n\n# Details");
        await using var host = await SiteTestHost.CreateAsync(new Factory(), new(workspace.Root));
        host.AssertSucceeded();
        var warning = host.AssertDiagnostic("LMD101", SiteDiagnosticSeverity.Warning);
        await Assert.That(warning.Location?.Line).IsEqualTo(3);
        host.AssertRoute("/book/one/", "one/index.html");
        host.AssertNoRoute("/book/one.html");
        host.AssertArtifact("one/index.md");
        await Assert.That(() => host.OpenPageAsync("/book/one/index.md")).Throws<SiteTestException>();
        using (var page = await host.OpenPageAsync("/book/one/"))
        {
            page.AssertText("h1", "One");
            page.AssertText("h2", "Details");
        }
        await host.DisposeAsync();
        await Assert.That(Directory.Exists(host.OutputDirectory)).IsFalse();
        await Assert.That(File.ReadAllText(source)).IsEqualTo("# One\n\n# Details");
        await Assert.That(Directory.Exists(Path.Combine(workspace.Root, ".lithosharp"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(workspace.Root, "dist"))).IsFalse();
    }

    [Test]
    public async Task FailureProvidesTheOriginalSourcePositionAndNoPublishedOutput()
    {
        var site = new DocsSite
        {
            Pages = [new("chapter(1).md", "---\ntitle: Sample\n---\n\n[bad](missing.md)")]
        };
        await using var host = await SiteTestHost.CreateAsync(site);
        await Assert.That(host.Succeeded).IsFalse();
        var diagnostic = host.AssertDiagnostic("LMD003", SiteDiagnosticSeverity.Error, "missing.md");
        await Assert.That(diagnostic.Location?.FilePath).IsEqualTo("chapter(1).md");
        await Assert.That(diagnostic.Location?.Line).IsEqualTo(5);
        await Assert.That(diagnostic.Location?.Column).IsEqualTo(7);
        await Assert.That(Directory.Exists(host.OutputDirectory)).IsFalse();
        await Assert.That(host.AssertSucceeded).Throws<SiteTestException>();
    }
}
