using System.Text.Json;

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
}
