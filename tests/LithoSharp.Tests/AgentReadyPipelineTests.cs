using LithoSharp.AgentReady;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Quality;

namespace LithoSharp.Tests;

[NotInParallel]
public sealed class AgentReadyPipelineTests
{
    [Test]
    public async Task RepeatedQualityReadKeepsFirstHashAndRejectsChangedBytes()
    {
        using var workspace = new TemporaryWorkspace();
        var file = Path.Combine(workspace.Root, "page.html");
        await File.WriteAllTextAsync(file, "first");
        var inspected = new Dictionary<string, LithoSharp.Build.CachedBuildArtifact>();
        await SiteFiles.ReadQualityTextAsync(workspace.Root, "page.html", inspected, default);
        var first = inspected["page.html"];
        await SiteFiles.ReadQualityTextAsync(workspace.Root, "page.html", inspected, default);
        await File.WriteAllTextAsync(file, "other");
        await Assert.That(async () => await SiteFiles.ReadQualityTextAsync(workspace.Root, "page.html", inspected, default)).Throws<IOException>();
        await Assert.That(inspected["page.html"]).IsEqualTo(first);
    }
}
