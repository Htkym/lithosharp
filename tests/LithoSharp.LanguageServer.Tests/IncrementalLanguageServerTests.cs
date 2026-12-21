using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.Inspection;

namespace LithoSharp.Tests;

public sealed class IncrementalLanguageServerTests
{
    [Test]
    public async Task SequentialUtf16EditsReuseBlocksAndKeepDiagnosticPositionsAcrossContextAndReopen()
    {
        await using var client = LspTestClient.Start();
        var initialize = client.NextId();
        client.SendRequest(initialize, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == initialize);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/incremental.md";
        const string original = "---\ntitle: T\n---\nAlpha😀\n\nBravo\n\nCharlie\n\n# Finish\n";
        const string expected = "---\ntitle: T\n---\nAltered[^x]\n\nBravo\n\nCharlie\n\n# Finish\n";
        Open(1, original, 11);
        await Status(1, 11, 0);

        client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[]
            {
                new
                {
                    range = new { start = new { line = 3, character = 0 }, end = new { line = 3, character = 5 } },
                    text = "Altered",
                },
                new
                {
                    // These UTF-16 columns address the intermediate text, after the first change.
                    range = new { start = new { line = 3, character = 7 }, end = new { line = 3, character = 9 } },
                    text = "[^x]",
                },
            },
        });
        var changed = await Diagnostics(2, 11, 0);
        var warning = changed.GetProperty("diagnostics").EnumerateArray().Single(item => item.GetProperty("code").GetString() == "LIT001");
        await Assert.That(warning.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()).IsEqualTo(3);
        await Assert.That(warning.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32()).IsEqualTo(7);
        var reused = (await Status(2, 11, 0)).GetProperty("incremental");
        await Assert.That(reused.GetProperty("mode").GetString()).IsEqualTo("Delta");
        await Assert.That(reused.GetProperty("reusedBlocks").GetInt32()).IsGreaterThan(0);

        client.SendNotification("lithosharp/projectContext", new
        {
            projectId = "unselected",
            folders = Array.Empty<string>(),
            snapshot = (object?)null,
            lithosharpContextGeneration = 1,
        });
        var contextDiagnostics = await Diagnostics(2, 11, 1);
        await Assert.That(contextDiagnostics.GetProperty("diagnostics").GetRawText()).IsEqualTo(changed.GetProperty("diagnostics").GetRawText());
        await Assert.That((await Status(2, 11, 1)).GetProperty("incremental").GetProperty("mode").GetString()).IsEqualTo("Full");

        // A new open boundary permits a reset version, even without a preceding close notification.
        Open(1, expected, 12);
        var reopened = await Diagnostics(1, 12, 1);
        await Assert.That(reopened.GetProperty("diagnostics").GetRawText()).IsEqualTo(changed.GetProperty("diagnostics").GetRawText());
        await Assert.That((await Status(1, 12, 1)).GetProperty("incremental").GetProperty("mode").GetString()).IsEqualTo("Full");

        client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version = 99 },
            contentChanges = new[] { new { text = "stale" } },
            lithosharpOpenGeneration = 11,
        });
        client.SendNotification("textDocument/didClose", new { textDocument = new { uri }, lithosharpOpenGeneration = 11 });
        client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { range = new { start = new { line = 3, character = 7 }, end = new { line = 3, character = 11 } }, text = "" } },
            lithosharpOpenGeneration = 12,
        });
        await Assert.That((await Diagnostics(2, 12, 1)).GetProperty("diagnostics").GetArrayLength()).IsEqualTo(0);

        void Open(long version, string text, long generation) => client.SendNotification("textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "markdown", version, text },
            lithosharpOpenGeneration = generation,
        });

        Task<JsonElement> Status(long version, long open, long context) => Notification("lithosharp/analysisStatus", version, open, context);
        Task<JsonElement> Diagnostics(long version, long open, long context) => Notification("textDocument/publishDiagnostics", version, open, context);

        async Task<JsonElement> Notification(string name, long version, long open, long context)
        {
            var message = await client.WaitForAsync(message => message.TryGetProperty("method", out var method) && method.GetString() == name
                && message.GetProperty("params").GetProperty("uri").GetString() == uri
                && message.GetProperty("params").GetProperty("version").GetInt64() == version
                && message.GetProperty("params").GetProperty("lithosharpOpenGeneration").GetInt64() == open
                && message.GetProperty("params").GetProperty("lithosharpContextGeneration").GetInt64() == context);
            return message.GetProperty("params");
        }
    }

    [Test]
    public async Task RejectedChangeBatchLeavesTheEntireUtf16SnapshotUntouched()
    {
        await using var client = LspTestClient.Start();
        var initialize = client.NextId();
        client.SendRequest(initialize, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == initialize);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/atomic.md";
        const string text = "---\ntitle: Atomic\n---\n# Before\n\n😀[^a]\n";
        client.SendNotification("textDocument/didOpen", new { textDocument = new { uri, version = 1, text, languageId = "markdown" } });
        await Diagnostics(1);
        foreach (var (start, length) in new[] { (1, 5), (2, 3) })
        {
            client.SendNotification("textDocument/didChange", new
            {
                textDocument = new { uri, version = 2 },
                contentChanges = new[] { Edit(3, 2, 8, 6, "Changed"), Edit(5, start, 6, length, "") },
            });
        }
        client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { Edit(5, 2, 6, 4, "") },
        });
        var result = await Diagnostics(2);
        await Assert.That(result.GetProperty("params").GetProperty("diagnostics").GetArrayLength()).IsEqualTo(0);
        var id = client.NextId();
        client.SendRequest(id, "textDocument/documentSymbol", new { textDocument = new { uri } });
        var symbols = await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
        await Assert.That(symbols.GetProperty("result")[0].GetProperty("name").GetString()).IsEqualTo("Before");

        static object Edit(int line, int start, int end, int rangeLength, string text) =>
            new { range = new { start = new { line, character = start }, end = new { line, character = end } }, rangeLength, text };

        Task<JsonElement> Diagnostics(int version) => client.WaitForAsync(message =>
            message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics"
            && message.GetProperty("params").GetProperty("version").GetInt64() == version);
    }

    [Test]
    public async Task RepeatedLineEditsSurviveFullSnapshotRequestsAndLineSwitches()
    {
        await using var client = LspTestClient.Start();
        var initialize = client.NextId();
        client.SendRequest(initialize, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == initialize);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/overlay.md";
        const string text = "---\r\naliases: [old]\r\n---\r\n# Before\r\n\r\n[go](#old)\r\n\r\n## Tail\r\n";
        client.SendNotification("textDocument/didOpen", new { textDocument = new { uri, version = 1, text, languageId = "markdown" } });
        await Verify(1, false);
        Edit(2, 1, 10, 13, "longer-alias");
        await Verify(2, true, "HeaderDelta");
        Edit(3, 1, 10, 22, "updated");
        await Verify(3, true, "HeaderDelta");
        Edit(4, 5, 6, 9, "updated");
        await Verify(4, false, "ParagraphDelta");
        Edit(5, 5, 13, 13, "-this-makes-the-line-much-longer");
        await Verify(5, true, "ParagraphDelta");
        await Heading("Before");
        Edit(6, 5, 13, 45, "");
        await Verify(6, false, "ParagraphDelta");
        Edit(7, 3, 2, 8, "After");
        await Verify(7, false);
        await Heading("After");

        void Edit(int version, int line, int start, int end, string value) => client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { range = new { start = new { line, character = start }, end = new { line, character = end } }, text = value } },
        });

        async Task Verify(int version, bool broken, string? mode = null)
        {
            var publication = await Message("textDocument/publishDiagnostics");
            var diagnostics = publication.GetProperty("params").GetProperty("diagnostics");
            await Assert.That(diagnostics.GetArrayLength()).IsEqualTo(broken ? 1 : 0);
            if (broken)
                await Assert.That(diagnostics[0].GetProperty("code").GetString()).IsEqualTo("LMD005");
            var status = await Message("lithosharp/analysisStatus");
            if (mode is not null)
                await Assert.That(status.GetProperty("params").GetProperty("incremental").GetProperty("mode").GetString()).IsEqualTo(mode);

            Task<JsonElement> Message(string method) => client.WaitForAsync(message => message.TryGetProperty("method", out var value)
                && value.GetString() == method && message.GetProperty("params").GetProperty("version").GetInt32() == version);
        }

        async Task Heading(string expected)
        {
            var id = client.NextId();
            client.SendRequest(id, "textDocument/documentSymbol", new { textDocument = new { uri } });
            var response = await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
            var heading = response.GetProperty("result")[0];
            await Assert.That(heading.GetProperty("name").GetString()).IsEqualTo(expected);
            await Assert.That(heading.GetProperty("children")[0].GetProperty("name").GetString()).IsEqualTo("Tail");
        }
    }

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task AdjacentUnicodeLinesRetainEachLinkRangeAcrossPendingEdits(string newline)
    {
        await using var client = LspTestClient.Start();
        var initialize = client.NextId();
        client.SendRequest(initialize, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == initialize);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/unicode.md";
        const string first = "日本😀 ";
        const string second = "🍵e\u0301 ";
        const string tail = "次📖 ";
        const string addition = "👩‍💻";
        string[] lines = ["---", "aliases: [案内]", "---", "# 最初", "",
            first + "[一](#案内)", second + "[二](#欠落)", "", tail + "[三](#案内)", ""];
        client.SendNotification("textDocument/didOpen", new
        {
            textDocument = new { uri, version = 1, text = string.Join(newline, lines), languageId = "markdown" },
        });
        await Verify(1, (6, second.Length));
        Apply(2, Edit(5, first.Length + 5, 2, "欠落"));
        await Verify(2, (5, first.Length), (6, second.Length));
        Apply(3, Edit(6, 0, 0, addition), Edit(6, addition.Length + second.Length + 5, 2, "案内"));
        await Verify(3, (5, first.Length));
        Apply(4, Edit(1, 10, 2, "欠落"));
        await Verify(4, (6, addition.Length + second.Length), (8, tail.Length));
        Apply(5, Edit(8, tail.Length + 5, 2, "欠落"));
        await Verify(5, (6, addition.Length + second.Length));
        Apply(6, Edit(6, 0, addition.Length, ""));
        Apply(7, Edit(5, 0, first.Length, "🍵"));
        Apply(8, Edit(1, 10, 2, "案内"));
        await Verify(8, (5, "🍵".Length), (8, tail.Length));

        static object Edit(int line, int index, int length, string text) => new
        {
            range = new { start = new { line, character = index }, end = new { line, character = index + length } },
            rangeLength = length,
            text,
        };

        void Apply(int version, params object[] contentChanges) => client.SendNotification("textDocument/didChange",
            new { textDocument = new { uri, version }, contentChanges });

        async Task Verify(int version, params (int Line, int Character)[] expected)
        {
            var publication = await client.WaitForAsync(message =>
                message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics"
                && message.GetProperty("params").GetProperty("version").GetInt32() == version);
            var diagnostics = publication.GetProperty("params").GetProperty("diagnostics").EnumerateArray()
                .OrderBy(item => item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()).ToArray();
            await Assert.That(diagnostics.Length).IsEqualTo(expected.Length);
            for (var i = 0; i < diagnostics.Length; i++)
            {
                await Assert.That(diagnostics[i].GetProperty("code").GetString()).IsEqualTo("LMD005");
                var range = diagnostics[i].GetProperty("range");
                await Assert.That(range.GetProperty("start").GetProperty("line").GetInt32()).IsEqualTo(expected[i].Line);
                await Assert.That(range.GetProperty("start").GetProperty("character").GetInt32()).IsEqualTo(expected[i].Character);
                await Assert.That(range.GetProperty("end").GetProperty("line").GetInt32()).IsEqualTo(expected[i].Line);
                await Assert.That(range.GetProperty("end").GetProperty("character").GetInt32()).IsEqualTo(expected[i].Character + 8);
            }
        }
    }

    [Test]
    public async Task ConcurrentProjectsKeepTheirOwnMetadataRoutesAndMarkdownProfiles()
    {
        await using var workspace = new DocumentWorkspace();
        const string path = "shared.md";
        var profiles = new[] { MarkdownOptions.LegacyProfile, MarkdownOptions.DocumentationProfile, MarkdownOptions.CommonMarkProfile };
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(async index =>
        {
            var name = $"project-{index}";
            var project = ProjectInspectionSnapshot.Create(name, 1, "docs", "markdown", "document", "v1", "ja",
                [new ProjectRouteCandidate(path, $"/{name}/", name, "docs", "v1", "ja", DocumentPublicationState.Published)])
                .WithMarkdownProfile(profiles[index % profiles.Length]);
            var text = $"---\ntitle: {name}\n---\n# {name}\n\nSee [^a] and ![図]({name}.png).\n\n[^a]: Text\n";
            var options = new DocumentInspectionOptions { Project = project };
            await workspace.InspectVersionedAsync(path, text, 1, 1, options);
            return await workspace.InspectVersionedEditsAsync(path, text.Replace("title: ", "title: 最新-"), 2, 1,
                new DocumentChangeSet(1, text, [new(11, 0, "最新-")]), options);
        }));
        for (var index = 0; index < results.Length; index++)
        {
            var name = $"project-{index}";
            var profile = profiles[index % profiles.Length];
            var result = results[index];
            await Assert.That(result.Route).IsEqualTo($"/{name}/");
            await Assert.That(result.Title).IsEqualTo(name);
            await Assert.That(result.FrontMatter["title"]?.ToString()).IsEqualTo("最新-" + name);
            await Assert.That(result.Assets.Single().Url).IsEqualTo(name + ".png");
            await Assert.That(result.Links.Any(item => item.Url == "#fn-1")).IsEqualTo(profile == MarkdownOptions.DocumentationProfile);
            if (profile == MarkdownOptions.LegacyProfile)
                await Assert.That(result.Diagnostics.Any(item => item.Id == "LIT001")).IsTrue();
        }
    }

    [Test]
    public async Task BrowserAssetDiagnosticMovesBetweenNestedInlineMathAndDiagram()
    {
        await using var client = LspTestClient.Start();
        var initialize = client.NextId();
        client.SendRequest(initialize, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == initialize);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/math.md";
        const string prefix = "> 😀 ";
        const string literal = @"\(a\)";
        const string text = "---\ntitle: Guide\n---\n# 案内\n\n" + prefix + literal + "\n\n```nomnoml\n[A]\n```\n";
        client.SendNotification("textDocument/didOpen", new
        {
            textDocument = new { uri, version = 1, text, languageId = "markdown" },
        });
        await Verify(1, 7, 0);
        Edit(2, literal, "$a$");
        await Verify(2, 5, prefix.Length);
        Edit(3, "$a$", "$$a$$");
        await Verify(3, 5, prefix.Length);
        Edit(4, "$$a$$", literal);
        await Verify(4, 7, 0);

        void Edit(int version, string before, string replacement)
        {
            var range = new { start = new { line = 5, character = prefix.Length }, end = new { line = 5, character = prefix.Length + before.Length } };
            client.SendNotification("textDocument/didChange", new
            {
                textDocument = new { uri, version },
                contentChanges = new[] { new { range, text = replacement } },
            });
        }

        async Task Verify(int version, int line, int column)
        {
            var publication = await client.WaitForAsync(message => message.TryGetProperty("method", out var method)
                && method.GetString() == "textDocument/publishDiagnostics"
                && message.GetProperty("params").GetProperty("version").GetInt32() == version);
            var diagnostic = publication.GetProperty("params").GetProperty("diagnostics").EnumerateArray().Single();
            await Assert.That(diagnostic.GetProperty("code").GetString()).IsEqualTo("LIT002");
            var start = diagnostic.GetProperty("range").GetProperty("start");
            await Assert.That(start.GetProperty("line").GetInt32()).IsEqualTo(line);
            await Assert.That(start.GetProperty("character").GetInt32()).IsEqualTo(column);
        }
    }
}
