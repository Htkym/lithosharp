using System.Text.Json;

namespace LithoSharp.Tests;

public sealed class WorkspaceLinkTests
{
    [Test]
    public async Task ClosedFilesAndOpenBuffersInvalidateOnlyTheirCurrentLinkTargets()
    {
        var root = Directory.CreateTempSubdirectory("lithosharp-editor-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "lithosharp.json"), "{}");
            var source = new Uri(Path.Combine(root.FullName, "intro.md")).AbsoluteUri;
            var target = Path.Combine(root.FullName, "other.md");
            var targetUri = new Uri(target).AbsoluteUri;
            await File.WriteAllTextAsync(target, "---\ntitle: Other\n---\n# Old\n");
            await using var client = LspTestClient.Start();
            var id = client.NextId();
            client.SendRequest(id, "initialize", new { rootUri = new Uri(root.FullName).AbsoluteUri });
            var initialized = await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
            await Assert.That(initialized.GetProperty("result").GetProperty("capabilities").GetProperty("textDocumentSync")
                .GetProperty("change").GetInt32()).IsEqualTo(2);
            client.SendNotification("initialized", new { });
            Open(source, "# Guide\n\n😀 [see](other.md#画面)\n\nTail\n");
            var issue = (await Diagnostics("LMD005")).GetProperty("diagnostics")[0];
            var location = issue.GetProperty("range").GetProperty("start");
            await Assert.That(location.GetProperty("line").GetInt32()).IsEqualTo(2);
            await Assert.That(location.GetProperty("character").GetInt32()).IsEqualTo(3);

            Open(targetUri, "---\ntitle: Other\n---\n# 画面\n");
            await Diagnostics(null);
            client.SendNotification("textDocument/didChange", new
            {
                textDocument = new { uri = targetUri, version = 2 },
                contentChanges = new[] { new { text = "---\ntitle: Other\n---\n# Screen {#display}\n" } },
            });
            await Diagnostics("LMD005");
            client.SendNotification("textDocument/didChange", new
            {
                textDocument = new { uri = targetUri, version = 3 },
                contentChanges = new[] { new { text = "---\ntitle: Other\naliases: ['#画面']\n---\n# Other\n" } },
            });
            await Diagnostics(null);
            client.SendNotification("textDocument/didClose", new { textDocument = new { uri = targetUri } });
            await Diagnostics("LMD005");
            await File.WriteAllTextAsync(target, "---\ntitle: Other\n---\n# 画面\n");
            Changed(2);
            await Diagnostics(null);
            File.Delete(target);
            Changed(3);
            await Diagnostics("LMD003");

            void Open(string uri, string text) => client.SendNotification("textDocument/didOpen", new
            {
                textDocument = new { uri, version = 1, text, languageId = "markdown" },
            });

            void Changed(int type) => client.SendNotification("workspace/didChangeWatchedFiles",
                new { changes = new[] { new { uri = targetUri, type } } });

            async Task<JsonElement> Diagnostics(string? code)
            {
                var response = await client.WaitForAsync(message =>
                    message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics"
                    && message.GetProperty("params").GetProperty("uri").GetString() == source
                    && (code is null ? message.GetProperty("params").GetProperty("diagnostics").GetArrayLength() == 0
                        : message.GetProperty("params").GetProperty("diagnostics").EnumerateArray()
                            .Any(item => item.GetProperty("code").GetString() == code)));
                return response.GetProperty("params");
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Test]
    public async Task RangedChangesRecheckAnchorsAndPreserveUnchangedDiagnostics()
    {
        await using var client = LspTestClient.Start();
        var id = client.NextId();
        client.SendRequest(id, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/index.md";
        const string text = "---\r\ntitle: A\r\n---\r\n# 画面 {#screen}\r\n\r\n[link](#screen)\r\n\r\nSee [^a]\r\n";
        client.SendNotification("textDocument/didOpen", new { textDocument = new { uri, version = 1, text, languageId = "markdown" } });
        await Check(1, false);
        Edit(2, 14, "missing");
        await Check(2, true);
        Edit(3, 15, "screen");
        await Check(3, false);
        client.SendRequest(client.NextId(), "textDocument/documentSymbol", new { textDocument = new { uri } });
        var refreshed = await client.WaitForAsync(message => message.TryGetProperty("result", out var value)
            && value.ValueKind == JsonValueKind.Array);
        await Assert.That(refreshed.GetProperty("result").GetArrayLength()).IsEqualTo(1);

        void Edit(int version, int end, string value) => client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { range = new { start = new { line = 5, character = 8 }, end = new { line = 5, character = end } }, text = value } },
        });

        async Task Check(int version, bool broken)
        {
            var publication = await Message("textDocument/publishDiagnostics", version);
            var codes = publication.GetProperty("params").GetProperty("diagnostics").EnumerateArray()
                .Select(item => item.GetProperty("code").GetString()).ToArray();
            await Assert.That(codes.Contains("LIT001")).IsTrue();
            await Assert.That(codes.Contains("LMD005")).IsEqualTo(broken);
            var status = await Message("lithosharp/analysisStatus", version);
            if (version > 1)
                await Assert.That(status.GetProperty("params").GetProperty("incremental").GetProperty("mode").GetString())
                    .IsEqualTo("ParagraphDelta");
        }

        Task<JsonElement> Message(string name, int version) => client.WaitForAsync(message =>
            message.TryGetProperty("method", out var method) && method.GetString() == name
            && message.GetProperty("params").GetProperty("version").GetInt32() == version);
    }

    [Test]
    public async Task IncrementalChangesKeepOtherOccurrencesAndReverseDependencies()
    {
        await using var client = LspTestClient.Start();
        var id = client.NextId();
        client.SendRequest(id, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
        client.SendNotification("initialized", new { });
        const string source = "file:///proj/index.md";
        const string target = "file:///proj/other.md";
        Open(target, "---\ntitle: Other\n---\n## Screen {#display}\n");
        await Publication(target, 1);
        Open(source, "---\ntitle: Guide\n---\n# Intro\n\n[link](other.md#screen)\n\n[again](other.md#screen) [top](other.md#page-title)\n");
        await Assert.That((await Publication(source, 1)).GetArrayLength()).IsEqualTo(0);
        Edit(2, "failed");
        var broken = await Publication(source, 2);
        await Assert.That(broken.GetArrayLength()).IsEqualTo(1);
        await Assert.That(broken[0].GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()).IsEqualTo(5);
        Edit(3, "screen");
        await Assert.That((await Publication(source, 3)).GetArrayLength()).IsEqualTo(0);
        client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri = target, version = 2 },
            contentChanges = new[] { new { text = "---\ntitle: Other\n---\n## Different\n" } },
        });
        var invalidated = await Publication(source, 3);
        var lines = invalidated.EnumerateArray().Select(item => item.GetProperty("range").GetProperty("start")
            .GetProperty("line").GetInt32()).Order().ToArray();
        await Assert.That(lines).IsEquivalentTo(new[] { 5, 7 });

        void Open(string uri, string text) => client.SendNotification("textDocument/didOpen", new
        {
            textDocument = new { uri, version = 1, text, languageId = "markdown" },
        });

        void Edit(int version, string text) => client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri = source, version },
            contentChanges = new[] { new { range = new { start = new { line = 5, character = 16 }, end = new { line = 5, character = 22 } }, text } },
        });

        async Task<JsonElement> Publication(string uri, int version)
        {
            var message = await client.WaitForAsync(message => message.TryGetProperty("method", out var method)
                && method.GetString() == "textDocument/publishDiagnostics"
                && message.GetProperty("params").GetProperty("uri").GetString() == uri
                && message.GetProperty("params").GetProperty("version").GetInt64() == version);
            return message.GetProperty("params").GetProperty("diagnostics");
        }
    }

    [Test]
    public async Task HeaderEditsRefreshAliasesAndOnlyRebaseUnchangedBodyWhenItsLineMoves()
    {
        await using var client = LspTestClient.Start();
        var id = client.NextId();
        client.SendRequest(id, "initialize", new { capabilities = new { } });
        await client.WaitForAsync(message => message.TryGetProperty("id", out var value) && value.GetString() == id);
        client.SendNotification("initialized", new { });
        const string uri = "file:///proj/header.md";
        const string text = "---\ntitle: Article\naliases: [old]\n---\n# Guide\n\n[link](#old)\n\nSee [^a]\n";
        client.SendNotification("textDocument/didOpen", new { textDocument = new { uri, version = 1, text, languageId = "markdown" } });
        await Verify(1, null, 8);
        Edit(2, 10, 13, "different");
        await Verify(2, 6, 8);
        Edit(3, 0, 20, "title2: Value\naliases: [third]");
        await Verify(3, 7, 9);
        Edit(4, 10, 15, "old", 3);
        await Verify(4, null, 9);

        void Edit(int version, int start, int end, string text, int line = 2) => client.SendNotification("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { range = new { start = new { line, character = start }, end = new { line, character = end } }, text } },
        });

        async Task Verify(int version, int? missing, int footnote)
        {
            var message = await client.WaitForAsync(message => message.TryGetProperty("method", out var method)
                && method.GetString() == "textDocument/publishDiagnostics"
                && message.GetProperty("params").GetProperty("version").GetInt64() == version);
            var diagnostics = message.GetProperty("params").GetProperty("diagnostics").EnumerateArray()
                .ToDictionary(item => item.GetProperty("code").GetString()!,
                    item => item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
            await Assert.That(diagnostics["LIT001"]).IsEqualTo(footnote);
            await Assert.That(diagnostics.GetValueOrDefault("LMD005", -1)).IsEqualTo(missing ?? -1);
        }
    }
}
