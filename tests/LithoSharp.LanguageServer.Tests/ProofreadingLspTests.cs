using System.Text.Json;

namespace LithoSharp.Tests;

public sealed class ProofreadingLspTests
{
    [Test]
    public async Task OnlyUnambiguousProseYieldsVersionedUtf16QuickFixes()
    {
        var directory = Directory.CreateTempSubdirectory("lsp-yomiyasu-");
        try
        {
            var script = Path.Combine(directory.FullName, "lint.py");
            await File.WriteAllTextAsync(script, """
                import sys,json
                text = sys.stdin.read()
                assert "Hidden" not in text
                findings = [{"rule":"emoji_prohibited","severity":"warn","line":i,"message":"絵文字（😀）が検出されました。","snippet":line}
                    for i,line in enumerate(text.splitlines(),1) if "😀" in line]
                print(json.dumps({"format":"yomiyasu-lint","format_version":2,"tool_version":"3.2.3",
                  "candidate_count":len(findings),"counts":{"warn":len(findings),"info":0,"error":0},"findings":findings}))
                """);
            await using var client = LspTestClient.Start();
            var id = client.NextId();
            client.SendRequest(id, "initialize", new
            {
                initializationOptions = new { pythonExecutable = OperatingSystem.IsWindows() ? "python" : "python3", yomiyasuScript = script },
            });
            await Result(id);
            client.SendNotification("initialized", new { });
            const string uri = "file:///proj/proofread.md";
            const string text = "---\r\ntitle: Hidden\r\n---\r\n> 前𝄞😀後\r\n\r\n😀😀\r\n\r\n&#x1F600;\r\n\r\n" + "\u0060Hidden😀\u0060";
            client.SendNotification("textDocument/didOpen", new { textDocument = new { uri, languageId = "markdown", version = 1, text } });
            id = client.NextId();
            client.SendRequest(id, "lithosharp/proofread", new { textDocument = new { uri, version = 1 } });
            var result = await Result(id);
            await Assert.That(result.GetProperty("count").GetInt32()).IsEqualTo(3);
            var actions = await Actions(1);
            await Assert.That(actions.GetArrayLength()).IsEqualTo(1);
            var fix = actions[0];
            await Assert.That(fix.GetProperty("kind").GetString()).IsEqualTo("quickfix");
            await Assert.That(fix.GetProperty("data").GetProperty("expectedText").GetString()).IsEqualTo("😀");
            var change = fix.GetProperty("edit").GetProperty("documentChanges")[0];
            await Assert.That(change.GetProperty("textDocument").GetProperty("version").GetInt32()).IsEqualTo(1);
            var edit = change.GetProperty("edits")[0];
            await Assert.That(edit.GetProperty("newText").GetString()).IsEqualTo("");
            var range = edit.GetProperty("range");
            await Assert.That(range.GetProperty("start").GetProperty("line").GetInt32()).IsEqualTo(3);
            await Assert.That(range.GetProperty("start").GetProperty("character").GetInt32()).IsEqualTo(5);
            await Assert.That(range.GetProperty("end").GetProperty("character").GetInt32()).IsEqualTo(7);

            client.SendNotification("textDocument/didChange",
                new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text + " changed" } } });
            await Assert.That((await Actions(2)).GetArrayLength()).IsEqualTo(0);

            async Task<JsonElement> Actions(int version)
            {
                var request = client.NextId();
                client.SendRequest(request, "textDocument/codeAction", new
                {
                    textDocument = new { uri, version },
                    range = new { start = new { line = 0, character = 0 }, end = new { line = 9, character = 0 } },
                    context = new { diagnostics = Array.Empty<object>() },
                });
                return await Result(request);
            }

            async Task<JsonElement> Result(string request)
            {
                var message = await client.WaitForAsync(message =>
                    message.TryGetProperty("id", out var value) && value.GetString() == request);
                if (message.TryGetProperty("error", out var error))
                    throw new InvalidOperationException(error.GetRawText());
                return message.GetProperty("result");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
