using System.Text.Json;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private void SetProjectContext(JsonElement @params)
    {
        if (@params.ValueKind != JsonValueKind.Object)
        {
            StdioTransport.Log("Ignoring a non-object lithosharp/projectContext.");
            return;
        }

        if (!TryClientGeneration(@params, "lithosharpContextGeneration", out var contextGeneration))
        {
            return;
        }

        if (!@params.TryGetProperty("projectId", out var projectIdValue)
            || projectIdValue.ValueKind != JsonValueKind.String)
        {
            StdioTransport.Log("Ignoring a lithosharp/projectContext without a projectId.");
            AdvanceRejectedContextGeneration(contextGeneration);
            return;
        }

        var projectId = projectIdValue.GetString()!;
        if (string.IsNullOrWhiteSpace(projectId))
        {
            StdioTransport.Log("Ignoring an empty lithosharp/projectContext projectId.");
            AdvanceRejectedContextGeneration(contextGeneration);
            return;
        }

        ProjectInspectionSnapshot? snapshot = null;
        if (@params.TryGetProperty("snapshot", out var snapshotValue)
            && snapshotValue.ValueKind != JsonValueKind.Null)
        {
            if (snapshotValue.ValueKind != JsonValueKind.Object)
            {
                StdioTransport.Log($"Ignoring a non-object project snapshot for '{projectId}'.");
                AdvanceRejectedContextGeneration(contextGeneration);
                return;
            }

            try
            {
                snapshot = ProjectInspectionSnapshot.ParseJson(snapshotValue.GetRawText());
            }
            catch (ArgumentException exception)
            {
                StdioTransport.Log($"Ignoring an unreadable project snapshot for '{projectId}': {exception.Message}");
                AdvanceRejectedContextGeneration(contextGeneration);
                return;
            }

            if (!string.Equals(snapshot.ProjectId, projectId, StringComparison.Ordinal))
            {
                StdioTransport.Log($"Ignoring project context '{projectId}' whose snapshot has a different projectId.");
                AdvanceRejectedContextGeneration(contextGeneration);
                return;
            }

            if (!CoreCompatible(snapshot.CoreVersion))
            {
                StdioTransport.Log($"Ignoring project context '{projectId}' with an incompatible core version.");
                AdvanceRejectedContextGeneration(contextGeneration);
                return;
            }
        }

        var folders = new List<string>();
        if (@params.TryGetProperty("folders", out var foldersValue) && foldersValue.ValueKind == JsonValueKind.Array)
        {
            foreach (var folder in foldersValue.EnumerateArray())
            {
                if (folder.ValueKind == JsonValueKind.String && folder.GetString() is { } uri)
                {
                    folders.Add(uri);
                }
            }
        }

        List<(string Uri, long Version)> affected;
        lock (stateGate)
        {
            if (contextGeneration is { } receivedGeneration &&
                (receivedGeneration < clientContextGeneration ||
                 (receivedGeneration == clientContextGeneration && buffers.Count != 0)))
            {
                return;
            }
            var generationChanged = contextGeneration is { } nextGeneration && nextGeneration != clientContextGeneration;
            if (contextGeneration is { } generation)
                clientContextGeneration = generation;
            var previousOwners = buffers.Values.ToDictionary(buffer => buffer.Uri, buffer => ContextFor(buffer.Uri));
            contexts.RemoveAll(entry => entry.ProjectId == projectId);
            if (snapshot is not null)
            {
                contexts.Add(new ProjectContextEntry(projectId, folders, snapshot));
            }

            affected = buffers.Values
                .Where(buffer => generationChanged || !ReferenceEquals(previousOwners[buffer.Uri], ContextFor(buffer.Uri)))
                .Select(buffer => (buffer.Uri, buffer.Version)).ToList();
            foreach (var (uri, _) in affected)
            {
                var path = UriPath(uri);
                workspace.Remove(path);
                workspace.Remove(projectId, path);
                if (previousOwners[uri] is { } previous)
                    workspace.Remove(previous.ProjectId, path);
                if (ContextFor(uri) is { } current)
                    workspace.Remove(current.ProjectId, path);
            }
            foreach (var (uri, version) in affected)
            {
                TrackDocumentAnalysis(uri, version);
            }
        }
    }

    private void AdvanceRejectedContextGeneration(long? generation)
    {
        lock (stateGate)
        {
            if (generation is not { } next || next <= clientContextGeneration)
                return;
            clientContextGeneration = next;
            for (var index = 0; index < contexts.Count; index++)
                contexts[index] = contexts[index] with { Snapshot = contexts[index].Snapshot.WithoutStaticMetadata() };
            foreach (var buffer in buffers.Values)
            {
                var path = UriPath(buffer.Uri);
                workspace.Remove(path);
                if (ContextFor(buffer.Uri) is { } owner)
                    workspace.Remove(owner.ProjectId, path);
            }
            foreach (var buffer in buffers.Values)
                TrackDocumentAnalysis(buffer.Uri, buffer.Version);
        }
    }

    private static bool CoreCompatible(string coreVersion)
    {
        var ownMajor = typeof(DocumentWorkspace).Assembly.GetName().Version?.Major;
        if (ownMajor is null)
        {
            return true;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(coreVersion) && new Version(coreVersion).Major == ownMajor;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static bool ClaimsSource(ProjectContextEntry entry, string uri)
    {
        var path = UriPath(uri).Replace('\\', '/');
        if (entry.Snapshot.Schemas.Any(schema => schema.Contains(path)))
            return true;
        if (entry.Sources.Contains(path))
            return true;
        foreach (var folder in entry.Folders)
        {
            var prefix = UriPath(folder).TrimEnd('/') + "/";
            if (path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && entry.Sources.Contains(path[prefix.Length..]))
                return true;
        }
        return false;
    }

    private ProjectContextEntry? ContextFor(string uri)
    {
        lock (stateGate)
        {
            ProjectContextEntry? sourceOwner = null;
            foreach (var entry in contexts)
            {
                if (!ClaimsSource(entry, uri))
                    continue;
                if (sourceOwner is not null)
                    return null;
                sourceOwner = entry;
            }
            if (sourceOwner is not null)
                return sourceOwner;

            ProjectContextEntry? best = null;
            var bestFolderLength = -1;
            var ambiguous = false;
            foreach (var entry in contexts)
            {
                foreach (var folder in entry.Folders)
                {
                    if (uri.Equals(folder, StringComparison.Ordinal)
                        || uri.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal))
                    {
                        if (folder.Length > bestFolderLength)
                        {
                            best = entry;
                            bestFolderLength = folder.Length;
                            ambiguous = false;
                        }
                        else if (folder.Length == bestFolderLength && !ReferenceEquals(best, entry))
                        {
                            ambiguous = true;
                        }
                    }
                }
            }
            return ambiguous ? null : best;
        }
    }
}
