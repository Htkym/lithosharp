using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Inspection;
using Syntamark;

namespace LithoSharp.Tests;

public sealed class IncrementalInspectionTests
{
    private const string Original = "\uFEFF---\r\ntitle: Alpha\r\n---\r\nAlpha😀\r\n\r\nBravo\r\n\r\nCharlie\r\n";

    [Test]
    public async Task VersionedEditsMatchFreshInspectionAndKeepTheirOwnSourceVersion()
    {
        await using var workspace = new DocumentWorkspace();
        var first = await workspace.InspectVersionedAsync("guide.md", Original, 1, 1);
        var updated = Original.Replace("Alpha😀", "# Altered😀 [link](sample.md)", StringComparison.Ordinal);
        var current = await workspace.InspectVersionedAsync("guide.md", updated, 2, 1);

        await Assert.That(Snapshot(current)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", updated)));
        await Assert.That(first.MarkdownSyntax!.RawText).Contains("Alpha😀");
        await Assert.That(first.MarkdownSyntax.SourceVersion).IsEqualTo("1");
        await Assert.That(current.MarkdownSyntax!.RawText).IsEqualTo(updated[current.BodyStartOffset..]);
        await Assert.That(current.MarkdownSyntax.SourceVersion).IsEqualTo("2");
        await Assert.That(current.MarkdownSyntax.ScopeId).IsEqualTo(workspace.Id);
        await Assert.That(current.MarkdownSyntax.SourceId).IsEqualTo("guide.md");
        await Assert.That(current.MarkdownSyntax.ProfileId).IsEqualTo(MarkdownProfile.Documentation);
        await Assert.That(current.MarkdownSyntax.Root).IsNotNull();
    }

    [Test]
    public async Task HeaderProfileAndInvalidInputChangesKeepCurrentDiagnostics()
    {
        await using var workspace = new DocumentWorkspace();
        await workspace.InspectVersionedAsync("guide.md", Original, 1, 1);
        var changedHeader = Original.Replace("title: Alpha", "title: Bravo\r\norder: 1", StringComparison.Ordinal);
        var header = await workspace.InspectVersionedAsync("guide.md", changedHeader, 2, 1);
        await Assert.That(header.MarkdownSyntax!.SourceVersion).IsEqualTo("2");
        await Assert.That(Snapshot(header)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", changedHeader)));

        var footnote = changedHeader + "\n# Final\n\nNote[^unknown].\n";
        var common = new DocumentInspectionOptions { Markdown = new() { ProfileId = MarkdownOptions.CommonMarkProfile } };
        var plain = await workspace.InspectVersionedAsync("guide.md", footnote, 3, 1, common);
        await Assert.That(Snapshot(plain)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", footnote, common)));
        await Assert.That(plain.Diagnostics.Any(item => item.Id == "LMD031")).IsFalse();

        var profile = await workspace.InspectVersionedAsync("guide.md", footnote, 3, 2);
        await Assert.That(Snapshot(profile)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", footnote)));
        await Assert.That(profile.MarkdownSyntax!.UnsupportedSyntax).IsNotNull();
        await Assert.That(profile.MarkdownSyntax.Status).IsEqualTo(MarkdownParseStatus.Partial);
        await Assert.That(profile.Diagnostics.Select(diagnostic => diagnostic.Id)).Contains("LMD031");
        var invalid = await workspace.InspectVersionedAsync("guide.md", footnote + "\uD800", 4, 2);
        await Assert.That(invalid.MarkdownSyntax!.Status).IsEqualTo(MarkdownParseStatus.Failed);
        await Assert.That(invalid.Diagnostics.Select(diagnostic => diagnostic.Id)).Contains("LSM013");
    }

    [Test]
    public async Task LiteralFragmentsAndYamlChangesMatchReopeningEachRevision()
    {
        await using var workspace = new DocumentWorkspace();
        const string initial = "\uFEFF---\r\ntitle: Page\r\n---\r\n# Main\r\r\n😀 [go](other.md#info) [next](#main)\r\n\r\n## 次へ\r\n";
        var updated = initial.Replace("#info", "#more", StringComparison.Ordinal);
        var malformed = updated.Replace("title: Page", "title: [age", StringComparison.Ordinal);
        var version = 0;
        foreach (var text in new[] { initial, updated, malformed, updated, updated.Replace("#main", "#page", StringComparison.Ordinal), initial })
        {
            var current = await workspace.InspectVersionedAsync("guide.md", text, ++version, 1);
            await Assert.That(Snapshot(current)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", text)));
            await Assert.That(current.MarkdownSyntax!.SourceVersion).IsEqualTo(version.ToString());
            await Assert.That(current.MarkdownSyntax.RawText).IsEqualTo(text[current.BodyStartOffset..]);
            await Assert.That(current.MarkdownSyntax.Document.ResolveAnchor("#main")?.Text.Text).IsEqualTo("Main");
            await Assert.That(current.Body.HasLeadingH1).IsTrue();
            await Assert.That(current.Links[0].Location is { Line: 6, Column: 4 }).IsTrue();
            await Assert.That(current.Diagnostics.Any(item => item.Id == "LSM004")).IsEqualTo(text == malformed);
        }
    }

    [Test]
    [Arguments("Plain text", "Other text", "長い本文です😀")]
    [Arguments("[go](#one)", "[go](#o)e)", "[go](#日本語)")]
    [Arguments("[go](#one)", "[go](#o%a)", "[go](#new-longer)")]
    [Arguments("[go][ref]\n\n[ref]: #one", "[go][ref]\n\n[ref]: #two", "[go][ref]\n\n[ref]: #new")]
    [Arguments("![a [go](#one)](img)", "![a [go](#two)](img)", "![a [go](#new)](img)")]
    [Arguments("[go](#one) [next](#two)", "[go](#two) [next](#one)", "[go](#two) [next](#次へ)")]
    public async Task UncertainChangesUseFreshSyntaxAndPreserveEveryOccurrence(string initial, string edited, string final)
    {
        await using var workspace = new DocumentWorkspace();
        var version = 0;
        foreach (var body in new[] { initial, edited, final })
        {
            var text = "---\ntitle: Test\n---\n# Guide\n\n" + body + "\n\n## 終わり\n";
            var current = await workspace.InspectVersionedAsync("guide.md", text, ++version, 1);
            await Assert.That(Snapshot(current)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", text)));
            await Assert.That(current.MarkdownSyntax!.Root).IsNotNull();
            await Assert.That(current.MarkdownSyntax.SourceVersion).IsEqualTo(version.ToString());
        }
    }

    [Test]
    [Arguments(8, 1)]
    [Arguments(1, 2)]
    public async Task ObsoletePublicationCannotReplaceNewerHeadingsOrDiagnostics(int version, int generation)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var publications = 0;
        await using var workspace = new DocumentWorkspace(() =>
        {
            if (Interlocked.Increment(ref publications) == 1)
            {
                ready.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The obsolete inspection was not released before publication.");
            }
        });
        var old = Task.Run(() => workspace.InspectVersionedAsync("guide.md", Original + "\n# Old\n\n[^missing]\n", 7, 1));
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var updated = Original + "\n# Current\n";
            var current = await workspace.InspectVersionedAsync("guide.md", updated, version, generation);
            await Assert.That(Snapshot(current)).IsEqualTo(Snapshot(DocumentInspection.Inspect("guide.md", updated)));
            release.Set();
            await Assert.That(async () => await old).Throws<OperationCanceledException>();
            await Assert.That(workspace.TryGet("guide.md", out var latest)).IsTrue();
            await Assert.That(ReferenceEquals(latest, current)).IsTrue();
            await Assert.That(latest!.Headings.Single().Text).IsEqualTo("Current");
            await Assert.That(latest.Diagnostics).IsEmpty();
        }
        finally
        {
            release.Set();
        }
        workspace.Remove("guide.md");
        await Assert.That(workspace.TryGet("guide.md", out _)).IsFalse();
    }

    private static string Snapshot(DocumentInfo info) => JsonSerializer.Serialize(new
    {
        info.Title,
        info.Headings,
        info.Sections,
        info.Links,
        info.Assets,
        info.Components,
        info.Diagnostics,
        info.FrontMatter,
        info.ProjectStatus,
        info.SchemaInspectionScope,
    });
}
