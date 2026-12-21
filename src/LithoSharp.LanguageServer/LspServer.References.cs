using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private bool referenceDocumentChanges;
    private bool referenceAtomicTextEdits;
    private bool referenceAnnotations;
    private bool referencePrepareSupport;
    private bool referenceWillRename;

    private void InitializeReferenceCapabilities(JsonElement parameters)
    {
        lock (stateGate)
        {
            referenceDocumentChanges = Capability(parameters, "capabilities", "workspace", "workspaceEdit", "documentChanges").ValueKind == JsonValueKind.True;
            var failure = Capability(parameters, "capabilities", "workspace", "workspaceEdit", "failureHandling");
            referenceAtomicTextEdits = failure.ValueKind == JsonValueKind.String
                && failure.GetString() is "transactional" or "textOnlyTransactional";
            referenceAnnotations = Capability(parameters, "capabilities", "workspace", "workspaceEdit", "changeAnnotationSupport").ValueKind == JsonValueKind.Object
                && Capability(parameters, "capabilities", "textDocument", "rename", "honorsChangeAnnotations").ValueKind == JsonValueKind.True;
            referencePrepareSupport = Capability(parameters, "capabilities", "textDocument", "rename", "prepareSupport").ValueKind == JsonValueKind.True;
            referenceWillRename = Capability(parameters, "capabilities", "workspace", "fileOperations", "willRename").ValueKind == JsonValueKind.True;
        }
    }

    private void AddReferenceCapabilities(JsonObject capabilities)
    {
        capabilities["definitionProvider"] = true;
        capabilities["referencesProvider"] = true;
        var renameEnabled = referenceDocumentChanges && referenceAnnotations;
        capabilities["renameProvider"] = renameEnabled && referencePrepareSupport
            ? new JsonObject { ["prepareProvider"] = true } : JsonValue.Create(renameEnabled);
        capabilities["experimental"]!["lithosharp"]!["referenceEditing"] = new JsonObject
        {
            ["scope"] = "captured-static-markdown",
            ["previewMethod"] = "lithosharp/previewRename",
            ["statusNotification"] = "lithosharp/referenceStatus",
            ["scopeMethod"] = "lithosharp/referenceScopes",
            ["versionedDocumentChangesRequired"] = true,
            ["closedFilesAndCSharpRequireSeparateEvidence"] = true,
            ["csharpPreviewCommand"] = "lithosharp preview-csharp-rename",
        };
        if (renameEnabled && referenceWillRename)
            capabilities["workspace"] = new JsonObject
            {
                ["fileOperations"] = new JsonObject
                {
                    ["willRename"] = new JsonObject
                    {
                        ["filters"] = new JsonArray(new JsonObject
                        {
                            ["scheme"] = "file",
                            ["pattern"] = new JsonObject
                            {
                                ["glob"] = "**/*.md",
                                ["matches"] = "file",
                                ["options"] = new JsonObject { ["ignoreCase"] = true },
                            },
                        }),
                    },
                },
            };
    }

    private static JsonElement Capability(JsonElement value, params string[] path)
    {
        foreach (var key in path)
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out value))
                return default;
        return value;
    }

    private sealed record ReferenceBuffer(string Uri, DocumentBuffer Buffer, string ProjectPath, bool IsDynamic);
    private sealed record ReferenceCapture(DocumentBuffer Source, ProjectContextEntry Context, long Generation,
        IReadOnlyList<ReferenceBuffer> Buffers, bool CatalogComplete, ProjectInspectionSnapshot Snapshot);
    private union ReferenceResponse(ImmediateReferenceResponse, CapturedReferenceResponse);
    private sealed record ImmediateReferenceResponse(JsonNode? Result);
    private sealed record CapturedReferenceResponse(JsonNode? Result, ReferenceCapture Capture);
    private sealed class ReferenceRequestException(int code, string message) : Exception(message)
    {
        internal int Code { get; } = code;
    }

    private ReferenceCapture CaptureReferences(string uri, string? collection = null, string? version = null, string? locale = null)
    {
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out var source) || !IsMarkdown(source.LanguageId, uri))
                throw new ReferenceRequestException(-32602, "Reference inspection requires an open Markdown document.");
            var context = ContextFor(uri)
                ?? throw new ReferenceRequestException(-32002, "Acquire project context before resolving project references.");
            var captured = buffers.Values.Where(buffer => ReferenceEquals(ContextFor(buffer.Uri), context)
                    && (IsMarkdown(buffer.LanguageId, buffer.Uri) || IsMdx(buffer.LanguageId, buffer.Uri)))
                .Select(buffer => TryReferenceProjectPath(context, UriPath(buffer.Uri), out var projectPath)
                    ? new ReferenceBuffer(buffer.Uri, buffer, projectPath, IsMdx(buffer.LanguageId, buffer.Uri)) : null)
                .Where(static item => item is not null).Select(static item => item!).ToArray();
            if (!captured.Any(item => ReferenceEquals(item.Buffer, source)))
                throw new ReferenceRequestException(-32002, "The document does not have an unambiguous acquired input path.");
            var sourcePath = captured.Single(item => ReferenceEquals(item.Buffer, source)).ProjectPath;
            var scopes = context.Snapshot.Routes.Where(route => route.SourcePath.Replace('\\', '/').Normalize() == sourcePath.Replace('\\', '/').Normalize()
                    || OperatingSystem.IsWindows() && string.Equals(route.SourcePath.Replace('\\', '/').Normalize(), sourcePath.Replace('\\', '/').Normalize(), StringComparison.OrdinalIgnoreCase))
                .Where(route => collection is null || route.Collection == collection && route.Version == version && route.Locale == locale)
                .Select(static route => (route.Collection, route.Version, route.Locale)).Distinct().ToArray();
            if (scopes.Length != 1)
                throw new ReferenceRequestException(-32602, "Choose one acquired source scope using referenceScope {collection, version, locale}: "
                    + string.Join(", ", scopes.Select(static scope => scope.Collection + "/" + scope.Version + "/" + scope.Locale)));
            var selected = context.Snapshot.ForScope(scopes[0].Collection, scopes[0].Version, scopes[0].Locale);
            captured = captured.Where(item => InReferenceScope(selected, item.ProjectPath)).ToArray();
            var semantics = selected.Semantics;
            var scope = new DocumentSemanticScope(selected.Collection, selected.Version, selected.Locale);
            var complete = semantics?.IsComplete == true && (semantics.CompleteScopes is null || semantics.CompleteScopes.Contains(scope));
            return new ReferenceCapture(source, context, clientContextGeneration, captured, complete, selected);
        }
    }

    private static bool InReferenceScope(ProjectInspectionSnapshot snapshot, string path) => snapshot.Routes.Any(route =>
        route.Collection == snapshot.Collection && route.Version == snapshot.Version && route.Locale == snapshot.Locale
        && string.Equals(route.SourcePath.Replace('\\', '/').Normalize(), path.Replace('\\', '/').Normalize(),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private static bool TryReferenceProjectPath(ProjectContextEntry context, string sourcePath, out string projectPath)
    {
        projectPath = string.Empty;
        if (!Path.IsPathRooted(sourcePath))
            return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normalizedSource = Path.GetFullPath(sourcePath).Replace('\\', '/').Normalize();
        var matches = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in context.Snapshot.Routes)
        {
            if (Path.IsPathRooted(route.SourcePath))
            {
                if (string.Equals(Path.GetFullPath(route.SourcePath).Replace('\\', '/').Normalize(), normalizedSource, comparison))
                    matches.Add(route.SourcePath.Replace('\\', '/').Normalize());
                continue;
            }
            string relative;
            try
            {
                relative = ContentInputPolicy.NormalizePath(route.SourcePath);
            }
            catch (ArgumentException)
            {
                continue;
            }
            foreach (var folder in context.Folders)
            {
                var root = UriPath(folder);
                if (!Path.IsPathRooted(root))
                    continue;
                if (string.Equals(Path.GetFullPath(relative, root).Replace('\\', '/').Normalize(), normalizedSource, comparison))
                    matches.Add(relative);
            }
        }
        if (matches.Count != 1)
            return false;
        projectPath = matches.Single();
        return true;
    }

    private void ValidateReferences(ReferenceCapture capture, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (clientContextGeneration != capture.Generation || !ReferenceEquals(ContextFor(capture.Source.Uri), capture.Context)
            || capture.Buffers.Any(item => !buffers.TryGetValue(item.Uri, out var current)
                || !ReferenceEquals(current, item.Buffer) || !ReferenceEquals(ContextFor(item.Uri), capture.Context))
            || buffers.Values.Count(buffer => ReferenceEquals(ContextFor(buffer.Uri), capture.Context)
                && (IsMarkdown(buffer.LanguageId, buffer.Uri) || IsMdx(buffer.LanguageId, buffer.Uri))
                && TryReferenceProjectPath(capture.Context, UriPath(buffer.Uri), out var path)
                && InReferenceScope(capture.Snapshot, path)) != capture.Buffers.Count)
            throw new OperationCanceledException(cancellationToken);
    }

    private static DocumentReferenceSnapshot ReferenceSnapshot(ReferenceCapture capture, CancellationToken cancellationToken) =>
        new(capture.Snapshot, capture.Buffers.Select(item =>
            new DocumentReferenceDocument(UriPath(item.Uri), item.Buffer.Text, item.Buffer.Version, item.ProjectPath, item.IsDynamic)),
            capture.CatalogComplete, cancellationToken);

    private ReferenceResponse ReferenceFallback(DocumentBuffer buffer, ProjectContextEntry? context, long generation, int offset,
        bool hover, CancellationToken cancellationToken)
    {
        if (context is null)
            return new ImmediateReferenceResponse(hover ? null : EmptySymbols());
        ReferenceCapture capture;
        try
        {
            capture = CaptureReferences(buffer.Uri);
        }
        catch (ReferenceRequestException)
        {
            return new ImmediateReferenceResponse(hover ? null : EmptySymbols());
        }
        if (!ReferenceEquals(capture.Source, buffer) || !ReferenceEquals(capture.Context, context) || capture.Generation != generation)
            throw new OperationCanceledException(cancellationToken);
        var snapshot = ReferenceSnapshot(capture, cancellationToken);
        var resolution = snapshot.ResolveAt(UriPath(buffer.Uri), offset, cancellationToken);
        JsonNode? result;
        if (hover)
        {
            result = resolution.Reference is null ? null
                : new JsonObject
                {
                    ["contents"] = new JsonObject
                    {
                        ["kind"] = "plaintext",
                        ["value"] = resolution.State + (resolution.RelationKind is { } kind ? " (" + kind + ")" : "")
                            + string.Concat(resolution.Candidates.Select(candidate =>
                            "\n" + candidate.Route.Collection + "/" + candidate.Route.Version + "/" + candidate.Route.Locale + ": "
                            + candidate.InputKind + " " + candidate.Route.PublicPath + (candidate.Anchor is null ? "" : "#" + candidate.Anchor))),
                    },
                    ["range"] = OffsetRange(buffer.Text, resolution.Reference.Range.Start, resolution.Reference.Range.Length),
                };
        }
        else if (resolution.Reference?.TargetSpan is { } span && offset >= span.Start && offset <= span.End)
        {
            var prefix = buffer.Text.Substring(span.Start, offset - span.Start);
            result = new JsonArray(snapshot.Complete(UriPath(buffer.Uri), prefix, cancellationToken).Select(candidate => new JsonObject
            {
                ["label"] = candidate.Label,
                ["kind"] = 18,
                ["detail"] = candidate.Target.Route.Collection + "/" + candidate.Target.Route.Version + "/" + candidate.Target.Route.Locale
                    + ": " + candidate.Target.InputKind + " " + candidate.Target.Route.PublicPath + (candidate.Target.Anchor is null ? "" : "#" + candidate.Target.Anchor),
                ["textEdit"] = new JsonObject { ["range"] = OffsetRange(buffer.Text, span.Start, span.Length), ["newText"] = candidate.InsertText },
            }).ToArray());
        }
        else
            result = EmptySymbols();
        lock (stateGate)
        {
            ValidateReferences(capture, cancellationToken);
            PublishReferenceStatus(capture, resolution.State.ToString(), snapshot.ManualScopes, resolution.RelationKind?.ToString());
            return new CapturedReferenceResponse(result, capture);
        }
    }

    private void PublishReferenceStatus(ReferenceCapture capture, string state, IEnumerable<string> manualScopes, string? relationKind = null)
    {
        var remaining = manualScopes.Distinct(StringComparer.Ordinal).ToArray();
        Notify("lithosharp/referenceStatus", new JsonObject
        {
            ["uri"] = capture.Source.Uri,
            ["version"] = capture.Source.Version,
            ["state"] = state,
            ["relationKind"] = relationKind,
            ["scope"] = "captured-static-markdown",
            ["collection"] = capture.Snapshot.Collection,
            ["selectedVersion"] = capture.Snapshot.Version,
            ["locale"] = capture.Snapshot.Locale,
            ["isComplete"] = remaining.Length == 0,
            ["manualScopes"] = Strings(remaining),
            ["unsupportedScopes"] = new JsonArray("C# references", "dynamic MDX expressions"),
            ["csharpPreviewCommand"] = "lithosharp preview-csharp-rename --source <file.cs> --reference <assembly.dll> --type <metadata-name> --member <name> --new-name <identifier> --format json",
            ["projectId"] = capture.Context.ProjectId,
            ["projectGeneration"] = capture.Context.Snapshot.ProjectGeneration,
            ["lithosharpOpenGeneration"] = capture.Source.OpenGeneration,
            ["lithosharpContextGeneration"] = capture.Generation,
        });
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)value).ToArray());

    private static JsonArray ReferenceLocations(ReferenceCapture capture, IEnumerable<DocumentReferenceLocation> locations)
    {
        var result = new JsonArray();
        foreach (var location in locations)
        {
            var buffer = capture.Buffers.FirstOrDefault(item => UriPath(item.Uri) == location.SourcePath);
            if (buffer is not null)
                result.Add((JsonNode)new JsonObject
                {
                    ["uri"] = buffer.Uri,
                    ["range"] = OffsetRange(buffer.Buffer.Text, location.Start, location.Length),
                });
        }
        return result;
    }
}
