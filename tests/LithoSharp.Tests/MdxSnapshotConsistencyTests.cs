using System.Security.Cryptography;
using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Mdx;
using LithoSharp.Pages;
using LithoSharp.Routing;

namespace LithoSharp.Tests;

public sealed class MdxSnapshotConsistencyTests
{
    [Test]
    public async Task RealLoaderCapturesOriginalRawHashesBeforeFrontMatterAndRegionTransformations()
    {
        using var workspace = new TemporaryWorkspace();
        var content = Path.Combine(workspace.Root, "content");
        Directory.CreateDirectory(content);
        const string includeFile = "include\u0301d.cs";
        var rawEntry = "---\ntitle: Snapshot\n---\n# Snapshot\n\n```cs source=\"" + includeFile + "\" region=\"Example\"\n```\n";
        var rawInclude = "// Outside selected region\r\n#region Example\r\n// CapturedRegion\r\n#endregion\r\n";
        await File.WriteAllTextAsync(Path.Combine(content, "page.mdx"), rawEntry);
        await File.WriteAllTextAsync(Path.Combine(content, includeFile), rawInclude);
        var loader = new MdxContentCollectionLoader<MdxIntegrationTests.FrontMatter>(new("raw"), content,
            _ => SiteRoute.ForDirectoryIndex("page"), entry => new PageMetadata(entry.FrontMatter.Title));
        var loaded = await loader.LoadAsync();
        await Assert.That(loaded.IsSuccess).IsTrue();
        var entry = loaded.Collection!.Entries.Single();
        await Assert.That(entry.Body.Body).Contains("CapturedRegion");
        await Assert.That(entry.Body.Body).DoesNotContain("Outside selected region");
        await Assert.That(entry.CapturedInputs.Count).IsEqualTo(2);
        await Assert.That(entry.Body.CapturedInputs).IsEquivalentTo(entry.CapturedInputs);
        foreach (var input in entry.CapturedInputs)
            await Assert.That(input.Hash).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(input.File))));
        await Assert.That(entry.SourceFingerprint).IsEqualTo("sha256:" + entry.CapturedInputs.Single(input => Path.GetFileName(input.File) == "page.mdx").Hash);
        await Assert.That(entry.CapturedInputs.Single(input => Path.GetFileName(input.File) == includeFile).Hash)
            .IsNotEqualTo(Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("// CapturedRegion"))));
    }
}
