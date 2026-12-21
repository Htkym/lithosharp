using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;
using LithoSharp.Mdx;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private void DocumentSymbol(string rawId, JsonElement @params)
    {
        if (!TryTextDocument(@params, out var uri))
        {
            ReplyError(rawId, -32602, "A documentSymbol request requires textDocument.uri.");
            return;
        }

        DocumentBuffer buffer;
        ProjectContextEntry? context;
        long generation;
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out buffer!))
            {
                Reply(rawId, EmptySymbols());
                return;
            }

            context = ContextFor(uri);
            generation = clientContextGeneration;
        }

        var source = new CancellationTokenSource();
        requests[rawId] = source;
        var task = Task.Run(() => SymbolsForAsync(buffer, context, source.Token), source.Token);
        background[rawId] = task;
        task.ContinueWith(completed =>
        {
            background.TryRemove(rawId, out _);
            requests.TryRemove(rawId, out _);
            source.Dispose();
            if (completed.IsCanceled)
            {
                ReplyError(rawId, -32800, "Request cancelled.");
            }
            else if (completed.IsFaulted)
            {
                ReplyError(rawId, -32603, "Symbol analysis failed.");
            }
            else
            {
                lock (stateGate)
                {
                    if (!buffers.TryGetValue(uri, out var latest) || !ReferenceEquals(latest, buffer)
                        || !ReferenceEquals(ContextFor(uri), context) || clientContextGeneration != generation)
                        ReplyError(rawId, -32800, "Editor inputs changed before the symbols could be published.");
                    else
                        Reply(rawId, completed.Result);
                }
            }
        }, TaskScheduler.Default);
    }

    private async Task<JsonArray> SymbolsForAsync(DocumentBuffer buffer, ProjectContextEntry? context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (stateGate)
        {
            if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                || !ReferenceEquals(ContextFor(buffer.Uri), context))
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
        if (IsMdx(buffer.LanguageId, buffer.Uri))
        {
            var symbols = await MdxSymbolsAsync(buffer, context, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (stateGate)
            {
                if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                    || !ReferenceEquals(ContextFor(buffer.Uri), context))
                {
                    throw new OperationCanceledException(cancellationToken);
                }
            }

            return symbols;
        }

        if (!IsMarkdown(buffer.LanguageId, buffer.Uri))
        {
            return EmptySymbols();
        }

        return BuildSymbols(await InspectionForAsync(buffer, context, cancellationToken).ConfigureAwait(false));
    }

    private async Task<DocumentInfo> InspectionForAsync(DocumentBuffer buffer, ProjectContextEntry? context, CancellationToken cancellationToken)
    {
        DocumentInfo info;
        for (; ; )
        {
            Task pending;
            lock (stateGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                    || !ReferenceEquals(ContextFor(buffer.Uri), context))
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                if (buffer.Inspection is not null && buffer.InspectionGeneration == clientContextGeneration
                    && ReferenceEquals(buffer.InspectionContext, context))
                {
                    info = buffer.Inspection;
                    break;
                }

                pending = documentAnalyses.TryGetValue(buffer.Uri, out var analysis) && !analysis.Task.IsCompleted
                    ? analysis.Task : TrackDocumentAnalysis(buffer.Uri, buffer.Version);
            }

            try
            {
                await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (stateGate)
        {
            if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                || !ReferenceEquals(ContextFor(buffer.Uri), context))
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (!ReferenceEquals(buffer.Inspection, info) || buffer.InspectionGeneration != clientContextGeneration)
                throw new OperationCanceledException(cancellationToken);
        }

        return info;
    }

    private async Task<JsonArray> MdxSymbolsAsync(DocumentBuffer buffer, ProjectContextEntry? context, CancellationToken cancellationToken)
    {
        MdxAnalysisResult? result;
        for (; ; )
        {
            Task pending;
            lock (stateGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                    || !ReferenceEquals(ContextFor(buffer.Uri), context))
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                if (buffer.MdxInspectionCompleted && buffer.InspectionGeneration == clientContextGeneration
                    && ReferenceEquals(buffer.InspectionContext, context))
                {
                    result = buffer.MdxInspection;
                    break;
                }

                pending = documentAnalyses.TryGetValue(buffer.Uri, out var analysis) && !analysis.Task.IsCompleted
                    ? analysis.Task : TrackDocumentAnalysis(buffer.Uri, buffer.Version);
            }

            try
            {
                await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result is null ? EmptySymbols()
            : BuildMdxSymbols(result.Headings.Select(heading => (heading.Text, heading.RawLevel, heading.Location)).ToArray());
    }

    private static JsonArray EmptySymbols() => [];

    private static JsonArray BuildSymbols(DocumentInfo info)
    {
        var sections = info.Sections
            .Where(section => section.HeadingLocalKey is not null)
            .ToDictionary(section => section.HeadingLocalKey!, StringComparer.Ordinal);
        var nodes = new Dictionary<string, SymbolNode>(StringComparer.Ordinal);
        var symbols = new List<(DocumentSectionInfo? Section, SymbolNode Node)>();
        foreach (var heading in info.Headings)
        {
            var location = heading.Location;
            if (location?.Line is null || location.Column is null)
                continue;

            var section = heading.LocalKey is { } localKey && sections.TryGetValue(localKey, out var found)
                ? found : null;
            if (section?.Location is not { Line: not null, Column: not null })
                section = null;

            var selectionRange = LspRange(location);
            var node = new SymbolNode
            {
                Name = heading.Text,
                Range = section?.Location is { Line: not null, Column: not null } subtree
                    ? LspRange(subtree) : selectionRange,
                SelectionRange = selectionRange,
            };
            symbols.Add((section, node));
            if (section is not null)
                nodes.Add(section.LocalKey, node);
        }

        var roots = new List<SymbolNode>();
        foreach (var (section, node) in symbols)
        {
            if (section?.ParentLocalKey is { } parentKey && nodes.TryGetValue(parentKey, out var parent))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }

        return new JsonArray(roots.Select(node => node.ToJson()).ToArray());
    }

    private static JsonArray BuildMdxSymbols((string Text, int Level, SiteSourceLocation? Location)[] headings)
    {
        var roots = new List<SymbolNode>();
        var stack = new Stack<(int Level, SymbolNode Node)>();
        foreach (var (text, level, location) in headings)
        {
            if (location?.Line is null || location.Column is null)
                continue;

            var range = LspRange(location);
            var node = new SymbolNode { Name = text, Range = range, SelectionRange = range };
            while (stack.Count != 0 && stack.Peek().Level >= level)
                stack.Pop();

            if (stack.Count == 0)
                roots.Add(node);
            else
                stack.Peek().Node.Children.Add(node);

            stack.Push((level, node));
        }

        return new JsonArray(roots.Select(node => node.ToJson()).ToArray());
    }

    private sealed class SymbolNode
    {
        public required string Name;
        public required JsonObject Range;
        public required JsonObject SelectionRange;
        public List<SymbolNode> Children = [];

        public JsonObject ToJson() => new()
        {
            ["name"] = Name,
            ["kind"] = 3,
            ["range"] = Range,
            ["selectionRange"] = ReferenceEquals(Range, SelectionRange) ? SelectionRange.DeepClone() : SelectionRange,
            ["children"] = new JsonArray(Children.Select(child => child.ToJson()).ToArray()),
        };
    }
}
