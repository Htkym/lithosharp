using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Content;
using LithoSharp.Proofreading;
using Syntamark;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private (string Python, string Script)? proofreader;

    private void Proofread(string id, JsonElement parameters)
    {
        if (proofreader is not { } executable)
        {
            ReplyError(id, -32002, "Configure an explicit Yomiyasu script and Python executable, then restart the language server.");
            return;
        }
        if (!TryDocumentId(parameters, out var uri, out var version))
        {
            ReplyError(id, -32602, "Proofreading requires the version of an open Markdown document.");
            return;
        }
        DocumentBuffer buffer;
        ProjectContextEntry? context;
        long generation;
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out buffer!) || buffer.Version != version || !IsMarkdown(buffer.LanguageId, uri))
            {
                ReplyError(id, -32801, "The Markdown document changed before proofreading.");
                return;
            }
            context = ContextFor(uri);
            generation = clientContextGeneration;
        }
        var source = new CancellationTokenSource();
        requests[id] = source;
        var task = Task.Run(async () =>
        {
            try
            {
                var token = source.Token;
                var info = await InspectionForAsync(buffer, context, token).ConfigureAwait(false);
                var snapshot = new SourceSnapshot(info.SourcePath, version.ToString(CultureInfo.InvariantCulture), buffer.Text);
                var selection = MarkdownProofreading.Select(snapshot, context?.Snapshot.MarkdownProfileId ?? MarkdownOptions.DocumentationProfile,
                    cancellationToken: token);
                var result = await YomiyasuProofreader.CheckAsync(selection, executable.Python, executable.Script, token).ConfigureAwait(false);
                lock (stateGate)
                {
                    token.ThrowIfCancellationRequested();
                    if (!buffers.TryGetValue(uri, out var current) || !ReferenceEquals(current, buffer)
                        || !ReferenceEquals(context, ContextFor(uri)) || generation != clientContextGeneration)
                    {
                        ReplyError(id, -32801, "The proofreading result no longer matches the editor.");
                        return;
                    }
                    buffer.Proofreading = result;
                    UpdateLinks(buffer);
                    Reply(id, new JsonObject { ["state"] = result.State, ["version"] = version, ["count"] = result.Findings.Count });
                }
            }
            catch (OperationCanceledException)
            {
                ReplyError(id, -32800, "Proofreading was cancelled.");
            }
            catch (Exception error)
            {
                ReplyError(id, -32603, $"Proofreading failed: {error.Message}");
            }
        });
        background[id] = task;
        _ = task.ContinueWith(completed =>
        {
            background.TryRemove(id, out _);
            requests.TryRemove(id, out _);
            source.Dispose();
        }, TaskScheduler.Default);
    }

    private void CodeActions(string id, JsonElement parameters)
    {
        if (!TryTextDocument(parameters, out var uri) || Capability(parameters, "range") is not { ValueKind: JsonValueKind.Object } range
            || !TryPosition(range, "start", out var start) || !TryPosition(range, "end", out var end))
        {
            ReplyError(id, -32602, "Code actions require a document and a UTF-16 range.");
            return;
        }
        var actions = new JsonArray();
        lock (stateGate)
        {
            var suppliedVersion = Capability(parameters, "textDocument", "version");
            if (buffers.TryGetValue(uri, out var buffer) && buffer.Proofreading is { } result
                && (suppliedVersion.ValueKind == JsonValueKind.Undefined
                    || suppliedVersion.ValueKind == JsonValueKind.Number && suppliedVersion.TryGetInt64(out var version) && version == buffer.Version)
                && buffer.InspectionGeneration == clientContextGeneration && ReferenceEquals(buffer.InspectionContext, ContextFor(uri))
                && TryOffset(buffer.Text, start, out var first) && TryOffset(buffer.Text, end, out var last) && first <= last)
            {
                foreach (var finding in result.Findings)
                {
                    if (finding.SuggestedEdit is not { } edit || !edit.IsApplicable(result.Selection.Source)
                        || edit.Fragments[0].Span.Start > last || edit.Fragments[0].Span.End < first)
                        continue;
                    var location = finding.Diagnostic.Location!;
                    var title = edit.Replacement.Length == 0 ? $"Remove “{edit.OriginalText}”" : $"Replace “{edit.OriginalText}” with “{edit.Replacement}”";
                    actions.Add((JsonNode)new JsonObject
                    {
                        ["kind"] = "quickfix",
                        ["title"] = title,
                        ["diagnostics"] = new JsonArray(JsonValue.Create(ProtocolDiagnostic.From(finding.Diagnostic),
                            DiagnosticJson.Default.ProtocolDiagnostic)),
                        ["data"] = new JsonObject { ["expectedText"] = edit.OriginalText },
                        ["edit"] = new JsonObject
                        {
                            ["documentChanges"] = new JsonArray(new JsonObject
                            {
                                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = buffer.Version },
                                ["edits"] = new JsonArray(new JsonObject { ["range"] = LspRange(location), ["newText"] = edit.Replacement }),
                            }),
                        },
                    });
                }
            }
            Reply(id, actions);
        }
    }
}
