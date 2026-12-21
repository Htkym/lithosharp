using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.Inspection;
using LithoSharp.Mdx;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private Task TrackDocumentAnalysis(string uri, long version)
    {
        CancellationTokenSource source;
        Task task;
        var taskId = "analysis:" + Guid.NewGuid().ToString("N");
        lock (stateGate)
        {
            if (documentAnalyses.TryGetValue(uri, out var previous))
            {
                previous.Source.Cancel();
            }
            var mdx = buffers.TryGetValue(uri, out var buffer) && IsMdx(buffer.LanguageId, uri);
            if (mdx && buffer is not null)
            {
                buffer.MdxInspection = null;
                buffer.MdxInspectionCompleted = false;
                buffer.InspectionContext = null;
            }
            source = new CancellationTokenSource();
            async Task Analyze()
            {
                try
                {
                    await AnalyzeAndPublishAsync(uri, version, source.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    StdioTransport.Log($"Discarding a failed analysis: {exception.Message}");
                    throw;
                }
            }
            task = mdx ? Task.Run(Analyze, source.Token) : Analyze();
            documentAnalyses[uri] = new DocumentAnalysis(source, task);
            background[taskId] = task;
        }

        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception;
            background.TryRemove(taskId, out var removed);
            lock (stateGate)
            {
                if (documentAnalyses.TryGetValue(uri, out var current) && ReferenceEquals(current.Source, source))
                {
                    documentAnalyses.Remove(uri);
                }
            }

            source.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private void CancelDocumentAnalysis(string uri)
    {
        lock (stateGate)
        {
            if (documentAnalyses.TryGetValue(uri, out var source))
            {
                source.Source.Cancel();
            }
        }
    }

    private static bool IsMarkdown(string languageId, string uri) =>
        string.Equals(languageId, "markdown", StringComparison.OrdinalIgnoreCase)
        || (string.IsNullOrWhiteSpace(languageId) && uri.EndsWith(".md", StringComparison.OrdinalIgnoreCase));

    private static bool IsMdx(string languageId, string uri) =>
        string.Equals(languageId, "mdx", StringComparison.OrdinalIgnoreCase)
        || (string.IsNullOrWhiteSpace(languageId) && uri.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase));

    private async Task AnalyzeAndPublishAsync(string uri, long version, CancellationToken cancellationToken)
    {
        DocumentBuffer buffer;
        ProjectContextEntry? entry;
        Task<DocumentInfo>? inspection = null;
        long contextGeneration;
        var path = UriPath(uri);
        lock (stateGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!buffers.TryGetValue(uri, out buffer!) || buffer.Version != version)
            {
                return;
            }

            entry = ContextFor(uri);
            contextGeneration = clientContextGeneration;
            if (IsMarkdown(buffer.LanguageId, buffer.Uri))
            {
                var generation = entry?.Snapshot.ProjectGeneration ?? contextGeneration;
                var inspectionOptions = entry is null ? null : new DocumentInspectionOptions
                {
                    Project = entry.Snapshot,
                    Markdown = new MarkdownOptions { ProfileId = entry.Snapshot.MarkdownProfileId },
                };
                inspection = buffer.Changes is { } changes
                    ? workspace.InspectVersionedEditsAsync(path, buffer.Text, version, generation, changes,
                        inspectionOptions, cancellationToken)
                    : workspace.InspectVersionedAsync(path, buffer.Text, version, generation,
                        inspectionOptions, cancellationToken);
            }
        }

        if (IsMdx(buffer.LanguageId, buffer.Uri))
        {
            await PublishMdxAsync(buffer, entry, contextGeneration, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (inspection is null)
        {
            return;
        }

        var info = await inspection.ConfigureAwait(false);
        lock (stateGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!buffers.TryGetValue(uri, out var latest) || !ReferenceEquals(latest, buffer)
                || !ReferenceEquals(ContextFor(uri), entry) || clientContextGeneration != contextGeneration)
            {
                return;
            }

            if (buffer.InspectionGeneration != contextGeneration || !ReferenceEquals(buffer.InspectionContext, entry))
                buffer.Proofreading = null;
            buffer.Inspection = info;
            buffer.Paragraph = null;
            buffer.InspectionGeneration = contextGeneration;
            buffer.InspectionContext = entry;
            buffer.Changes = null;
            PublishMarkdown(buffer, contextGeneration);
        }
    }

    private void PublishMarkdown(DocumentBuffer buffer, long contextGeneration)
    {
        var info = buffer.Facts!;
        var documentDiagnostics = info.Diagnostics.Where(item =>
            item.Location is null || item.Location.FilePath == info.SourcePath).ToArray();
        foreach (var diagnostic in documentDiagnostics.Where(item => item.Location?.Line is null))
            StdioTransport.Log($"Diagnostic {diagnostic.Id} for '{buffer.Uri}' has no reliable source position and was not published to Problems.");
        var incomplete = documentDiagnostics.FirstOrDefault(item => item.Id == MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId);
        UpdateLinks(buffer);
        PublishAnalysisStatus(buffer, contextGeneration, incomplete is null ? "ready" : "unavailable",
            incomplete?.Message ?? "Markdown syntax analysis completed.");
    }

    private async Task PublishMdxAsync(DocumentBuffer buffer, ProjectContextEntry? entry, long contextGeneration, CancellationToken cancellationToken)
    {
        MdxInspectionSession session;
        lock (stateGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!buffers.TryGetValue(buffer.Uri, out var current) || !ReferenceEquals(current, buffer)
                || !ReferenceEquals(ContextFor(buffer.Uri), entry) || clientContextGeneration != contextGeneration)
            {
                return;
            }

            mdxSession ??= new MdxInspectionSession(new MdxOptions(
                serverOptions.MdxProjectDirectory ?? Directory.GetCurrentDirectory(),
                serverOptions.WorkerDirectory)
            {
                NodeExecutable = serverOptions.NodeExecutable ?? "node",
            });
            session = mdxSession;
        }

        MdxAnalysisResult result;
        try
        {
            result = await session.AnalyzeAsync(UriPath(buffer.Uri), buffer.Text,
                new MdxAnalysisOptions(buffer.Version, entry?.Snapshot.ProjectGeneration ?? 0), cancellationToken).ConfigureAwait(false);
        }
        catch (SiteBuildExtensionException exception)
        {
            foreach (var diagnostic in exception.Diagnostics)
            {
                StdioTransport.Log($"MDX analysis unavailable for '{buffer.Uri}': {diagnostic.Message}");
            }

            lock (stateGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                    || !ReferenceEquals(ContextFor(buffer.Uri), entry) || clientContextGeneration != contextGeneration)
                {
                    return;
                }

                buffer.MdxInspection = null;
                buffer.MdxInspectionCompleted = true;
                buffer.InspectionGeneration = contextGeneration;
                buffer.InspectionContext = entry;
                Publish(buffer.Uri, buffer.Version, [], buffer.OpenGeneration, contextGeneration);
                PublishAnalysisStatus(buffer, contextGeneration, "unavailable",
                    "MDX analysis is unavailable. Restore the locked worker or correct the Node/worker setting, then restart the language server. Markdown diagnostics remain available.");
            }
            return;
        }

        foreach (var diagnostic in result.Diagnostics.Where(item => item.Location?.Line is null))
        {
            StdioTransport.Log($"MDX diagnostic {diagnostic.Id} for '{buffer.Uri}' has no reliable source position and was not published to Problems.");
        }

        var diagnostics = result.Diagnostics.Where(diagnostic => diagnostic.Location?.Line is not null)
            .Select(ToLspDiagnostic).ToArray();
        lock (stateGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
                || !ReferenceEquals(ContextFor(buffer.Uri), entry) || clientContextGeneration != contextGeneration)
            {
                return;
            }

            buffer.MdxInspection = result;
            buffer.InspectionGeneration = contextGeneration;
            buffer.MdxInspectionCompleted = true;
            buffer.InspectionContext = entry;
            Publish(buffer.Uri, buffer.Version, diagnostics, buffer.OpenGeneration, contextGeneration);
            var unavailable = result.Stage == "unavailable";
            PublishAnalysisStatus(buffer, contextGeneration, unavailable ? "unavailable" : "ready",
                unavailable ? result.Diagnostics.FirstOrDefault()?.Message
                    ?? "MDX header analysis is incomplete; unavailable facts were not validated."
                    : "MDX syntax analysis completed; modules, plugins and SSR were not executed.");
        }
    }

    private void PublishAnalysisStatus(DocumentBuffer buffer, long contextGeneration, string state, string message)
    {
        var language = IsMdx(buffer.LanguageId, buffer.Uri) ? "mdx" : "markdown";
        var context = buffer.InspectionContext?.Snapshot;
        var inspection = language == "markdown" ? buffer.Facts : null;
        Notify("lithosharp/analysisStatus", writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("uri", buffer.Uri);
            writer.WriteNumber("version", buffer.Version);
            writer.WriteString("language", language);
            writer.WriteString("state", state);
            writer.WriteString("message", message);
            writer.WriteString("projectStatus", inspection?.ProjectStatus.ToString());
            writer.WriteString("schemaName", inspection?.SchemaName ?? context?.SchemaName);
            writer.WriteString("schemaScope", inspection?.SchemaInspectionScope ?? "unknown");
            writer.WriteString("projectId", context?.ProjectId);
            WriteNumber(writer, "projectGeneration", context?.ProjectGeneration);
            writer.WriteString("projectHash", context?.ProjectHash);
            writer.WriteString("schemaVersion", inspection?.StaticSchema?.SchemaVersion);
            writer.WriteString("schemaHash", inspection?.StaticSchema?.SchemaHash);
            writer.WriteString("schemaInputSetHash", inspection?.StaticSchema?.InputSetHash);
            WriteNumber(writer, "semanticDeferred", inspection?.SemanticAssessments.Count(item => item.State == DocumentSemanticState.Deferred));
            if ((buffer.Paragraph?.Metrics ?? inspection?.IncrementalAnalysis) is { } metrics)
            {
                writer.WriteStartObject("incremental");
                writer.WriteString("mode", metrics.Mode);
                writer.WriteString("fallback", metrics.Fallback);
                writer.WriteNumber("reusedBlocks", metrics.ReusedBlocks);
                writer.WriteNumber("rebasedBlocks", metrics.RebasedBlocks);
                writer.WriteNumber("parsedBlocks", metrics.ParsedBlocks);
                writer.WriteNumber("scanUnits", metrics.ScanUnits);
                writer.WriteNumber("outputItems", metrics.OutputItems);
                writer.WriteEndObject();
            }
            else
                writer.WriteNull("incremental");
            if (context is null)
                writer.WriteNull("contextAcquiredAt");
            else
                writer.WriteString("contextAcquiredAt", context.AcquiredAt);
            WriteNumber(writer, "lithosharpOpenGeneration", buffer.OpenGeneration);
            writer.WriteNumber("lithosharpContextGeneration", contextGeneration);
            writer.WriteEndObject();
        });
    }
}
