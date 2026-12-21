using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Inspection;
using LithoSharp.Mdx;
using LithoSharp.Proofreading;

namespace LithoSharp.LanguageServer;

/// <summary>Server options, usually from initialize initializationOptions.</summary>
/// <param name="MdxProjectDirectory">Workspace root for MDX analysis. Defaults to the working directory.</param>
/// <param name="WorkerDirectory">Worker directory with restored dependencies. Defaults to the assembly-adjacent worker.</param>
/// <param name="NodeExecutable">Node executable. Never installed automatically.</param>
public sealed record LspServerOptions(string? MdxProjectDirectory = null, string? WorkerDirectory = null, string? NodeExecutable = null);

/// <summary>Minimal LSP 3.17 server over stdio for unsaved Markdown/MDX buffers.</summary>
public sealed partial class LspServer
{
    private readonly StdioTransport transport = new();
    private readonly DocumentWorkspace workspace = new();
    private readonly ConcurrentDictionary<string, Task> background = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> requests = new();
    private readonly Dictionary<string, DocumentAnalysis> documentAnalyses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DocumentBuffer> buffers = new();
    private readonly List<ProjectContextEntry> contexts = new();
    private readonly Lock stateGate = new();
    private MdxInspectionSession? mdxSession;
    private LspServerOptions serverOptions;
    private bool shutdownRequested;
    private long clientContextGeneration;

    private sealed record DocumentFile(string Path, string? Root);

    private sealed class DocumentBuffer
    {
        public required string Uri;
        public required DocumentFile? File;
        public required string LanguageId;
        public required long Version;
        public long? OpenGeneration;
        public required string Source { get; init; }
        public ActiveLine? Line { get; init; }
        public string Text => Line?.Materialize(Source) ?? Source;
        public DocumentChangeSet? Changes;
        public DocumentInfo? Inspection;
        public ParagraphInspection? Paragraph;
        public ProofreadingResult? Proofreading;
        public long InspectionGeneration;
        public DocumentInfo? Facts => Inspection ?? Paragraph?.Baseline;
        public MdxAnalysisResult? MdxInspection;
        public bool MdxInspectionCompleted;
        public ProjectContextEntry? InspectionContext;
    }

    private sealed record DocumentAnalysis(CancellationTokenSource Source, Task Task);

    private sealed record ProjectContextEntry(string ProjectId, IReadOnlyList<string> Folders, ProjectInspectionSnapshot Snapshot)
    {
        internal HashSet<string> Sources { get; } = Snapshot.Routes.Select(item => item.SourcePath.Replace('\\', '/')).ToHashSet(FileNames);
        internal Dictionary<string, string?> Targets { get; } = Snapshot.Routes.GroupBy(item => item.PublicPath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                var sources = group.SelectMany(route => Path.IsPathFullyQualified(route.SourcePath) ? [Path.GetFullPath(route.SourcePath)]
                    : Folders.Select(FileName).OfType<string>().Select(root => Path.GetFullPath(route.SourcePath, root)))
                    .Distinct(FileNames).Take(2).ToArray();
                return sources.Length == 1 ? sources[0] : null;
            }, StringComparer.Ordinal);
    }

    /// <summary>Creates a server with optional startup options.</summary>
    public LspServer(LspServerOptions? options = null)
    {
        serverOptions = options ?? new LspServerOptions();
    }

    /// <summary>Runs the stdio loop until exit or client disconnect.</summary>
    /// <returns>Process exit code: 0 for shutdown/exit or disconnect, 1 otherwise.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            JsonDocument? message;
            try
            {
                message = await transport.ReadMessageAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (message is null)
            {
                break;
            }

            using (message)
            {
                try
                {
                    if (await DispatchAsync(message.RootElement).ConfigureAwait(false))
                    {
                        return shutdownRequested ? 0 : 1;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    StdioTransport.Log($"Discarding a failed LSP message: {exception.Message}");
                }
            }
        }

        await ShutdownOwnedAsync().ConfigureAwait(false);
        return 0;
    }

    /// <summary>Dispatches one message. Returns true when the server must exit.</summary>
    private async Task<bool> DispatchAsync(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("method", out var methodValue)
            || methodValue.ValueKind != JsonValueKind.String)
        {
            if (TryRawId(root, out var badId))
            {
                ReplyError(badId, -32600, "Invalid request.");
            }

            return false;
        }

        var method = methodValue.GetString()!;
        var hasId = TryRawId(root, out var id);
        root.TryGetProperty("params", out var @params);

        switch (method)
        {
            case "initialize":
                if (hasId)
                    Reply(id!, Initialize(@params));
                return false;
            case "initialized":
                if (workspaceRoots.Count != 0)
                    indexing ??= Task.Run(IndexWorkspaceAsync);
                return false;
            case "workspace/didChangeWatchedFiles":
                WatchedFilesChanged(@params);
                return false;
            case "shutdown":
                shutdownRequested = true;
                await ShutdownOwnedAsync().ConfigureAwait(false);
                if (hasId)
                {
                    ReplyNull(id!);
                }

                return false;
            case "exit":
                await ShutdownOwnedAsync().ConfigureAwait(false);
                return true;
            case "textDocument/didOpen":
                DidOpen(@params);
                return false;
            case "textDocument/didChange":
                DidChange(@params);
                return false;
            case "textDocument/didSave":
                DidSave(@params);
                return false;
            case "textDocument/didClose":
                DidClose(@params);
                return false;
            case "lithosharp/proofread":
                if (hasId)
                    Proofread(id!, @params);
                return false;
            case "textDocument/codeAction":
                if (hasId)
                    CodeActions(id!, @params);
                return false;
            case "textDocument/documentSymbol":
                if (hasId)
                {
                    DocumentSymbol(id!, @params);
                }

                return false;
            case "textDocument/completion":
            case "textDocument/hover":
                if (hasId)
                    SchemaRequest(id!, @params, method == "textDocument/hover");
                return false;
            case "textDocument/definition":
            case "textDocument/references":
            case "textDocument/prepareRename":
            case "textDocument/rename":
            case "workspace/willRenameFiles":
            case "lithosharp/previewRename":
            case "lithosharp/referenceScopes":
                if (hasId)
                    ReferenceRequest(id!, @params, method);
                return false;
            case "$/cancelRequest":
                CancelRequest(@params);
                return false;
            case "lithosharp/projectContext":
                SetProjectContext(@params);
                return false;
            default:
                if (hasId)
                {
                    ReplyError(id!, -32601, $"Unknown method '{method}'.");
                }
                else
                {
                    StdioTransport.Log($"Ignoring unknown LSP notification '{method}'.");
                }

                return false;
        }
    }

    private static bool TryRawId(JsonElement root, out string id)
    {
        // Keep the raw JSON text so numeric ids are not quoted on the wire.
        id = string.Empty;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var value))
        {
            return false;
        }

        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
        {
            return false;
        }

        id = value.GetRawText();
        return !string.IsNullOrEmpty(id);
    }

    private JsonObject Initialize(JsonElement @params)
    {
        ConfigureWorkspace(@params);
        InitializeReferenceCapabilities(@params);
        if (@params.ValueKind == JsonValueKind.Object
            && @params.TryGetProperty("initializationOptions", out var options)
            && options.ValueKind == JsonValueKind.Object)
        {
            if (TryString(options, "yomiyasuScript", out var script) && Path.IsPathFullyQualified(script)
                && TryString(options, "pythonExecutable", out var python) && !string.IsNullOrWhiteSpace(python))
                proofreader = (python, script);
            var mdxRoot = options.TryGetProperty("mdxProjectDirectory", out var root)
                && root.ValueKind == JsonValueKind.String ? root.GetString() : null;
            var workerRoot = options.TryGetProperty("workerDirectory", out var worker)
                && worker.ValueKind == JsonValueKind.String ? worker.GetString() : null;
            var node = options.TryGetProperty("nodeExecutable", out var nodeValue)
                && nodeValue.ValueKind == JsonValueKind.String ? nodeValue.GetString() : null;
            if (mdxRoot is not null || workerRoot is not null || node is not null)
            {
                lock (stateGate)
                {
                    serverOptions = serverOptions with
                    {
                        MdxProjectDirectory = mdxRoot ?? serverOptions.MdxProjectDirectory,
                        WorkerDirectory = workerRoot ?? serverOptions.WorkerDirectory,
                        NodeExecutable = node ?? serverOptions.NodeExecutable,
                    };
                }
            }
        }

        var coreVersion = typeof(DocumentWorkspace).Assembly.GetName().Version?.ToString() ?? "unknown";
        var project = ToolingCapabilities.NotEvaluatedProject;
        var capabilities = new JsonObject
        {
            ["positionEncoding"] = "utf-16",
            ["textDocumentSync"] = new JsonObject
            {
                ["openClose"] = true,
                ["change"] = 2,
                ["save"] = new JsonObject { ["includeText"] = false },
            },
            ["documentSymbolProvider"] = true,
            ["codeActionProvider"] = new JsonObject { ["codeActionKinds"] = new JsonArray("quickfix") },
            ["completionProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray(":", " ", "[", "(", "#", "/") },
            ["hoverProvider"] = true,
            ["experimental"] = new JsonObject
            {
                ["lithosharp"] = new JsonObject
                {
                    ["schemaVersion"] = "1.0",
                    ["coreVersion"] = coreVersion,
                    ["markdownInspection"] = true,
                    ["syntamarkVersion"] = typeof(Syntamark.MarkdownParser).Assembly.GetName().Version?.ToString(),
                    ["proofreading"] = proofreader is not null,
                    ["mdxInspection"] = "on-demand-worker",
                    ["preflightStaticInputs"] = false,
                    ["preflightTrustedCatalog"] = false,
                    ["project"] = new JsonObject
                    {
                        ["resolved"] = project.Resolved,
                        ["coreVersion"] = project.CoreVersion,
                        ["reason"] = project.Reason,
                    },
                },
            },
        };
        AddReferenceCapabilities(capabilities);
        return new JsonObject
        {
            ["capabilities"] = capabilities,
            ["serverInfo"] = new JsonObject { ["name"] = "lithosharp", ["version"] = coreVersion },
        };
    }

    private async Task ShutdownOwnedAsync()
    {
        indexLifetime.Cancel();
        workspaceChanges.Writer.TryComplete();
        if (indexing is not null)
            await indexing.ConfigureAwait(false);
        List<Task> pending;
        lock (stateGate)
        {
            pending = background.Values.ToList();
            foreach (var analysis in documentAnalyses.Values)
            {
                analysis.Source.Cancel();
            }

            foreach (var source in requests.Values)
            {
                try
                {
                    source.Cancel();
                }
                catch (ObjectDisposedException) { }
            }
        }

        if (pending.Count != 0)
        {
            await Task.WhenAny(Task.WhenAll(pending), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        await workspace.DisposeAsync().ConfigureAwait(false);
        MdxInspectionSession? session;
        lock (stateGate)
        {
            session = mdxSession;
            mdxSession = null;
        }

        if (session is not null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
