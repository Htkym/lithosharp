using System.Text.Json;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private void DidOpen(JsonElement @params)
    {
        if (!TryDocument(@params, out var uri, out var languageId, out var version, out var text))
        {
            return;
        }

        if (!TryClientGeneration(@params, "lithosharpOpenGeneration", out var openGeneration))
        {
            return;
        }

        lock (stateGate)
        {
            var path = UriPath(uri);
            workspace.Remove(path);
            foreach (var projectId in contexts.Select(context => context.ProjectId).Distinct(StringComparer.Ordinal))
            {
                workspace.Remove(projectId, path);
            }
            if (!IsMarkdown(languageId, uri))
                RemoveOpenLinks(uri);
            buffers[uri] = new DocumentBuffer { Uri = uri, LanguageId = languageId, Version = version, Text = text, OpenGeneration = openGeneration };
        }

        TrackDocumentAnalysis(uri, version);
    }

    private void DidChange(JsonElement @params)
    {
        if (!TryDocumentId(@params, out var uri, out var version))
        {
            return;
        }

        if (@params.ValueKind != JsonValueKind.Object
            || !@params.TryGetProperty("contentChanges", out var changes)
            || changes.ValueKind != JsonValueKind.Array)
        {
            StdioTransport.Log($"Ignoring a textDocument/didChange without contentChanges for '{uri}'.");
            return;
        }

        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out var buffer))
            {
                StdioTransport.Log($"Ignoring a textDocument/didChange for unknown document '{uri}'.");
                return;
            }

            if (!MatchesOpenGeneration(@params, buffer))
                return;

            if (version <= buffer.Version)
            {
                StdioTransport.Log($"Ignoring a regressed textDocument/didChange version for '{uri}'.");
                return;
            }

            var current = buffer.Text;
            var edits = new List<DocumentTextChange>();
            foreach (var change in changes.EnumerateArray())
            {
                if (!ApplyChange(ref current, change, out var edit))
                {
                    StdioTransport.Log($"Ignoring a textDocument/didChange batch with an invalid range for '{uri}'.");
                    return;
                }
                edits.Add(edit);
            }

            var next = new DocumentBuffer
            {
                Uri = uri,
                LanguageId = buffer.LanguageId,
                Version = version,
                Text = current,
                OpenGeneration = buffer.OpenGeneration,
                Changes = new DocumentChangeSet(buffer.Version, buffer.Text, edits),
            };
            buffers[uri] = next;
            if (buffer.Facts is not null && buffer.InspectionGeneration == clientContextGeneration
                && ReferenceEquals(buffer.InspectionContext, ContextFor(uri))
                && ParagraphInspection.TryApply(buffer.Inspection, buffer.Paragraph, next.Changes, current) is { } paragraph)
            {
                CancelDocumentAnalysis(uri);
                next.Paragraph = paragraph;
                next.InspectionContext = buffer.InspectionContext;
                next.InspectionGeneration = clientContextGeneration;
                next.Changes = null;
                PublishMarkdown(next, clientContextGeneration);
                return;
            }
        }

        TrackDocumentAnalysis(uri, version);
    }

    private void DidSave(JsonElement @params)
    {
        if (!TryTextDocument(@params, out var uri))
        {
            StdioTransport.Log("Ignoring a textDocument/didSave without uri.");
            return;
        }

        long version;
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out var buffer) || !MatchesOpenGeneration(@params, buffer))
            {
                return;
            }

            version = buffer.Version;
            if (IsMarkdown(buffer.LanguageId, uri) && FileName(uri) is { } path && WorkspaceRoot(path) is not null)
                workspaceChanges.Writer.TryWrite(path);
        }

        TrackDocumentAnalysis(uri, version);
    }

    private void DidClose(JsonElement @params)
    {
        if (!TryTextDocument(@params, out var uri))
        {
            StdioTransport.Log("Ignoring a textDocument/didClose without uri.");
            return;
        }

        IReadOnlyList<string> projectIds;
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out var buffer) || !MatchesOpenGeneration(@params, buffer))
                return;
            buffers.Remove(uri);
            RemoveOpenLinks(uri);
            projectIds = contexts.Select(entry => entry.ProjectId).Distinct().ToArray();
        }

        CancelDocumentAnalysis(uri);

        Publish(uri, -1, []);
        workspace.Remove(UriPath(uri));
        foreach (var projectId in projectIds)
        {
            workspace.Remove(projectId, UriPath(uri));
        }
    }

    private void RemoveOpenLinks(string uri)
    {
        if (FileName(uri) is { } path && liveDocuments.TryGetValue(path, out var document) && document.Buffer.Uri == uri)
        {
            ForgetLinks(path, document);
            PublishDependents(path, SetRoute(path, diskPages.GetValueOrDefault(path)).Removed);
        }
    }

    private static bool MatchesOpenGeneration(JsonElement parameters, DocumentBuffer buffer) =>
        TryClientGeneration(parameters, "lithosharpOpenGeneration", out var generation)
        && (generation is null || buffer.OpenGeneration == generation);

    private static bool TryDocument(JsonElement @params, out string uri, out string languageId, out long version, out string text)
    {
        uri = languageId = text = string.Empty;
        version = 0;
        if (@params.ValueKind != JsonValueKind.Object
            || !@params.TryGetProperty("textDocument", out var document)
            || document.ValueKind != JsonValueKind.Object
            || !TryString(document, "uri", out var foundUri)
            || !TryString(document, "languageId", out var foundLanguage)
            || !TryVersion(document, out version)
            || !TryString(document, "text", out var foundText))
        {
            StdioTransport.Log("Ignoring a document notification without uri/languageId/version/text.");
            return false;
        }

        uri = foundUri;
        languageId = foundLanguage;
        text = foundText;
        return true;
    }

    private static bool TryDocumentId(JsonElement @params, out string uri, out long version)
    {
        uri = string.Empty;
        version = 0;
        if (@params.ValueKind != JsonValueKind.Object
            || !@params.TryGetProperty("textDocument", out var document)
            || document.ValueKind != JsonValueKind.Object
            || !TryString(document, "uri", out var foundUri)
            || !TryVersion(document, out version))
        {
            StdioTransport.Log("Ignoring a document notification without uri/version.");
            return false;
        }

        uri = foundUri;
        return true;
    }

    private static bool TryTextDocument(JsonElement @params, out string uri)
    {
        uri = string.Empty;
        if (@params.ValueKind != JsonValueKind.Object
            || !@params.TryGetProperty("textDocument", out var document)
            || document.ValueKind != JsonValueKind.Object
            || !TryString(document, "uri", out var foundUri))
        {
            return false;
        }

        uri = foundUri;
        return true;
    }

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String
            && property.GetString() is { } text)
        {
            value = text;
            return true;
        }

        return false;
    }

    private static bool TryClientGeneration(JsonElement element, string name, out long? generation)
    {
        generation = null;
        if (!element.TryGetProperty(name, out var value))
            return true;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number)
            || number < 0 || number > 9007199254740991)
            return false;
        generation = number;
        return true;
    }

    private static bool TryVersion(JsonElement element, out long version)
    {
        version = 0;
        return element.TryGetProperty("version", out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out version);
    }

    private static string UriPath(string uri)
    {
        if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var path = new Uri(uri).LocalPath.Replace('\\', '/');
                return OperatingSystem.IsWindows() && path.Length >= 4 && path[0] == '/'
                    && char.IsAsciiLetter(path[1]) && path[2] == ':' && path[3] == '/'
                    ? path[1..] : path;
            }
            catch (Exception exception) when (exception is UriFormatException or ArgumentException)
            {
            }
        }

        return uri;
    }

    internal static bool ApplyChange(ref string text, JsonElement change)
        => ApplyChange(ref text, change, out _);

    private static bool ApplyChange(ref string text, JsonElement change, out DocumentTextChange edit)
    {
        edit = default;
        if (change.ValueKind != JsonValueKind.Object
            || !change.TryGetProperty("text", out var textValue)
            || textValue.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var replacement = textValue.GetString()!;
        if (!change.TryGetProperty("range", out var range))
        {
            edit = new DocumentTextChange(0, text.Length, replacement);
            text = replacement;
            return true;
        }

        if (range.ValueKind != JsonValueKind.Object || !TryPosition(range, "start", out var start) || !TryPosition(range, "end", out var end))
        {
            return false;
        }

        if (!TryOffset(text, start, out var startOffset)
            || !TryOffset(text, end, out var endOffset)
            || startOffset > endOffset
            || change.TryGetProperty("rangeLength", out var length) && (length.ValueKind != JsonValueKind.Number
                || !length.TryGetInt32(out var value) || value != endOffset - startOffset))
        {
            return false;
        }

        edit = new DocumentTextChange(startOffset, endOffset - startOffset, replacement);
        text = string.Concat(text.AsSpan(0, startOffset), replacement, text.AsSpan(endOffset));
        return true;
    }

    private static bool TryPosition(JsonElement range, string name, out (int Line, int Character) position)
    {
        position = (0, 0);
        if (!range.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("line", out var line) || line.ValueKind != JsonValueKind.Number || !line.TryGetInt32(out var lineValue)
            || !value.TryGetProperty("character", out var character) || character.ValueKind != JsonValueKind.Number || !character.TryGetInt32(out var characterValue)
            || lineValue < 0 || characterValue < 0)
        {
            return false;
        }

        position = (lineValue, characterValue);
        return true;
    }

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }

                starts.Add(index + 1);
            }
            else if (text[index] == '\n')
            {
                starts.Add(index + 1);
            }
        }

        return starts;
    }

    private static bool TryOffset(string text, (int Line, int Character) position, out int offset)
    {
        offset = 0;
        for (var line = 0; line < position.Line; line++)
        {
            var length = text.AsSpan(offset).IndexOfAny('\r', '\n');
            if (length < 0)
                return false;
            offset += length;
            offset += text.AsSpan(offset).StartsWith("\r\n") ? 2 : 1;
        }
        var rest = text.AsSpan(offset);
        if (position.Character > rest.Length || rest[..position.Character].ContainsAny('\r', '\n'))
            return false;
        offset += position.Character;
        return offset == 0 || offset == text.Length || !char.IsSurrogatePair(text, offset - 1);
    }
}
