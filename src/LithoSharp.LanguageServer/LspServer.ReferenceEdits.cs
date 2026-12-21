using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Content;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private void ReferenceRequest(string rawId, JsonElement parameters, string method)
    {
        try
        {
            if (parameters.ValueKind != JsonValueKind.Object)
                throw new ReferenceRequestException(-32602, "Reference requests require an object parameter.");
            if (method == "lithosharp/referenceScopes")
            {
                ReferenceScopeRequest(rawId, parameters);
                return;
            }
            var preview = method == "lithosharp/previewRename";
            var move = method == "workspace/willRenameFiles" || preview && parameters.TryGetProperty("newUri", out _);
            string uri;
            string? newUri = null;
            var offset = 0;
            var newName = string.Empty;
            if (method == "workspace/willRenameFiles")
            {
                if (!parameters.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != 1
                    || files[0].ValueKind != JsonValueKind.Object || !TryString(files[0], "oldUri", out uri)
                    || !TryString(files[0], "newUri", out newUri))
                    throw new ReferenceRequestException(-32602, "Move one Markdown file at a time so overlapping move effects are not guessed.");
                if (!referenceWillRename)
                    throw new ReferenceRequestException(-32602, "The client did not declare willRenameFiles support.");
            }
            else
            {
                if (!TryTextDocument(parameters, out uri))
                    throw new ReferenceRequestException(-32602, "A textDocument.uri is required.");
                if (move && !TryString(parameters, "newUri", out newUri))
                    throw new ReferenceRequestException(-32602, "A document move requires newUri.");
            }
            var requestedScope = Capability(parameters, "referenceScope");
            string? scopeCollection = null, scopeVersion = null, scopeLocale = null;
            if (requestedScope.ValueKind != JsonValueKind.Undefined)
            {
                if (requestedScope.ValueKind != JsonValueKind.Object || !TryString(requestedScope, "collection", out scopeCollection)
                    || !TryString(requestedScope, "version", out scopeVersion) || !TryString(requestedScope, "locale", out scopeLocale)
                    || string.IsNullOrWhiteSpace(scopeCollection) || string.IsNullOrWhiteSpace(scopeVersion) || string.IsNullOrWhiteSpace(scopeLocale))
                    throw new ReferenceRequestException(-32602, "referenceScope requires collection, version and locale strings.");
            }
            var capture = CaptureReferences(uri, scopeCollection, scopeVersion, scopeLocale);
            var expectedVersion = Capability(parameters, "textDocument", "version");
            if (expectedVersion.ValueKind != JsonValueKind.Undefined
                && (expectedVersion.ValueKind != JsonValueKind.Number || !expectedVersion.TryGetInt64(out _)))
                throw new ReferenceRequestException(-32602, "An expected document version must be an integer.");
            if (expectedVersion.ValueKind == JsonValueKind.Number && expectedVersion.GetInt64() != capture.Source.Version)
                throw new ReferenceRequestException(-32801, "The expected source version is no longer current.");
            if (!move)
            {
                if (!TryPosition(parameters, "position", out var position) || !TryOffset(capture.Source.Text, position, out offset))
                    throw new ReferenceRequestException(-32602, "A valid UTF-16 position is required.");
                if (method == "textDocument/rename" || preview)
                    if (!TryString(parameters, "newName", out newName))
                        throw new ReferenceRequestException(-32602, "A rename preview requires newName.");
            }
            if ((method == "textDocument/rename" || method == "workspace/willRenameFiles") && !referenceDocumentChanges)
                throw new ReferenceRequestException(-32602, "Versioned documentChanges support is required; unversioned edits are not returned.");
            var includeDeclaration = Capability(parameters, "context", "includeDeclaration").ValueKind == JsonValueKind.True;
            var renameKind = Capability(parameters, "kind");
            var targetChange = renameKind.ValueKind == JsonValueKind.String && renameKind.GetString() == "target";
            var newPublicPath = Capability(parameters, "newPublicPath");
            if (newPublicPath.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                throw new ReferenceRequestException(-32602, "newPublicPath must be an explicit public path string.");
            var movedPublicPath = newPublicPath.ValueKind == JsonValueKind.String ? newPublicPath.GetString() : null;
            var movedPath = move ? FileUriPath(newUri!) : null;
            var movedProjectPath = move ? NewReferenceProjectPath(capture, movedPath!) : null;
            var expectedHashValue = Capability(parameters, "expectedSourceTextHash");
            if (expectedHashValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
                throw new ReferenceRequestException(-32602, "An expected source text hash must be a string.");
            var expectedHash = expectedHashValue.ValueKind == JsonValueKind.String ? expectedHashValue.GetString() : null;
            RunReferenceRequest(rawId, token =>
            {
                var snapshot = ReferenceSnapshot(capture, token);
                var sourcePath = UriPath(capture.Source.Uri);
                var sourceText = snapshot.Documents.FirstOrDefault(document => document.SourcePath == sourcePath)?.Text;
                var sourceHash = sourceText is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceText)));
                if (expectedHash is not null && expectedHash != sourceHash)
                    throw new ReferenceRequestException(-32801, "The expected source text differs from the captured buffer.");
                JsonNode? response;
                var resolution = snapshot.ResolveAt(sourcePath, offset, token);
                var state = resolution.State.ToString();
                IReadOnlyList<string> manualScopes = snapshot.ManualScopes;
                if (method == "textDocument/definition")
                    response = ReferenceLocations(capture,
                        resolution.Candidates.Where(static candidate => candidate.Location is not null).Select(static candidate => candidate.Location!));
                else if (method == "textDocument/references")
                {
                    var references = snapshot.FindReferences(sourcePath, offset, includeDeclaration, token);
                    state = references.State.ToString();
                    manualScopes = references.ManualScopes;
                    response = ReferenceLocations(capture, references.Locations);
                }
                else if (method == "textDocument/prepareRename")
                {
                    var target = resolution.State == DocumentReferenceState.Resolved && resolution.Candidates.Count == 1
                        ? resolution.Candidates[0] : null;
                    var range = resolution.Reference?.Heading is not null && target?.Location is { } declaration
                        ? new Syntamark.SourceSpan(declaration.Start, declaration.Length) : resolution.Reference?.TargetSpan;
                    response = target?.RenameText is null || range is null ? null
                        : new JsonObject
                        {
                            ["range"] = OffsetRange(capture.Source.Text, range.Value.Start, range.Value.Length),
                            ["placeholder"] = target.RenameText,
                        };
                }
                else
                {
                    var plan = move ? snapshot.PlanMove(sourcePath, movedPath!,
                            movedPublicPath, movedProjectPath, token)
                        : targetChange ? snapshot.PlanTargetChange(sourcePath, offset, newName, token)
                        : snapshot.PlanHeadingRename(sourcePath, offset, newName, token);
                    manualScopes = plan.ManualScopes;
                    if (move)
                        state = plan.CanApply ? "Resolved" : "Unavailable";
                    lock (stateGate)
                    {
                        ValidateReferences(capture, token);
                        var current = capture.Buffers.Select(item => new DocumentReferenceDocument(UriPath(item.Uri),
                            item.Buffer.Text, item.Buffer.Version, item.ProjectPath, item.IsDynamic)).ToArray();
                        if (plan.CanApply && !plan.TryApply(current, out _))
                            throw new ReferenceRequestException(-32801, "The expected text or document version changed; acquire a fresh preview.");
                        var requiredReview = manualScopes.Distinct(StringComparer.Ordinal).ToArray();
                        if (preview)
                            response = new JsonObject
                            {
                                ["scope"] = "captured-static-markdown",
                                ["state"] = state,
                                ["isComplete"] = plan.IsComplete,
                                ["markdownScopeComplete"] = plan.IsComplete,
                                ["canApply"] = plan.CanApply && ReferenceClientCanApply(plan, requiredReview),
                                ["manualScopes"] = Strings(requiredReview),
                                ["csharpPreviewCommand"] = "lithosharp preview-csharp-rename",
                                ["edits"] = new JsonArray(plan.Edits.Select(edit => new JsonObject
                                {
                                    ["sourcePath"] = edit.SourcePath,
                                    ["version"] = edit.Version,
                                    ["start"] = edit.Start,
                                    ["length"] = edit.Length,
                                    ["expectedText"] = edit.ExpectedText,
                                    ["replacement"] = edit.Replacement,
                                }).ToArray()),
                                ["moves"] = new JsonArray(plan.Moves.Select(move => new JsonObject
                                {
                                    ["sourcePath"] = move.SourcePath,
                                    ["destinationPath"] = move.DestinationPath,
                                }).ToArray()),
                                ["projectId"] = capture.Context.ProjectId,
                                ["projectGeneration"] = capture.Context.Snapshot.ProjectGeneration,
                                ["sourceVersion"] = capture.Source.Version,
                                ["sourceTextHash"] = sourceHash,
                                ["lithosharpOpenGeneration"] = capture.Source.OpenGeneration,
                                ["lithosharpContextGeneration"] = capture.Generation,
                            };
                        else
                        {
                            if (!plan.CanApply)
                                throw new ReferenceRequestException(-32602, "No safe automatic edit is available; inspect lithosharp/previewRename for remaining scope.");
                            if (!ReferenceClientCanApply(plan, requiredReview))
                                throw new ReferenceRequestException(-32602,
                                    "The client must support versioned, atomic text edits and confirmation annotations for this remaining scope. Use lithosharp/previewRename.");
                            response = ReferenceWorkspaceEdit(capture, plan, requiredReview);
                        }
                    }
                }
                lock (stateGate)
                {
                    ValidateReferences(capture, token);
                    PublishReferenceStatus(capture, state, manualScopes, resolution.RelationKind?.ToString());
                    return new CapturedReferenceResponse(response, capture);
                }
            });
        }
        catch (ReferenceRequestException rejected)
        {
            ReplyError(rawId, rejected.Code, rejected.Message);
        }
        catch (ArgumentException invalid)
        {
            ReplyError(rawId, -32602, invalid.Message);
        }
    }

    private void ReferenceScopeRequest(string rawId, JsonElement parameters)
    {
        if (!TryTextDocument(parameters, out var uri))
            throw new ReferenceRequestException(-32602, "A textDocument.uri is required.");
        lock (stateGate)
        {
            if (!buffers.TryGetValue(uri, out var buffer))
                throw new ReferenceRequestException(-32602, "Reference scope selection requires an open document.");
            var context = ContextFor(uri)
                ?? throw new ReferenceRequestException(-32002, "Acquire project context before selecting a reference scope.");
            var available = TryReferenceProjectPath(context, UriPath(uri), out var sourcePath);
            IEnumerable<ProjectRouteCandidate> candidates = available ? context.Snapshot.Routes.Where(route => string.Equals(route.SourcePath.Replace('\\', '/').Normalize(),
                sourcePath.Replace('\\', '/').Normalize(), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) : [];
            var scopes = candidates.GroupBy(static route => (route.Collection, route.Version, route.Locale))
                .OrderBy(static group => group.Key.Collection, StringComparer.Ordinal).ThenBy(static group => group.Key.Version, StringComparer.Ordinal)
                .ThenBy(static group => group.Key.Locale, StringComparer.Ordinal)
                .Select(group => new JsonObject
                {
                    ["collection"] = group.Key.Collection,
                    ["version"] = group.Key.Version,
                    ["locale"] = group.Key.Locale,
                    ["publicPaths"] = Strings(group.Select(static route => route.PublicPath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                }).ToArray();
            Reply(rawId, new JsonObject
            {
                ["scopes"] = new JsonArray(scopes),
                ["sourceVersion"] = buffer.Version,
                ["projectGeneration"] = context.Snapshot.ProjectGeneration,
                ["lithosharpOpenGeneration"] = buffer.OpenGeneration,
                ["lithosharpContextGeneration"] = clientContextGeneration,
            });
        }
    }

    private bool ReferenceClientCanApply(DocumentReferenceEditPlan plan, IReadOnlyList<string> manualScopes) =>
        referenceDocumentChanges && (plan.Edits.Select(static edit => edit.SourcePath).Distinct(StringComparer.Ordinal).Count() <= 1 || referenceAtomicTextEdits)
            && (manualScopes.Count == 0 || referenceAnnotations);

    private JsonObject ReferenceWorkspaceEdit(ReferenceCapture capture, DocumentReferenceEditPlan plan, IReadOnlyList<string> manualScopes)
    {
        var documents = new JsonArray();
        foreach (var group in plan.Edits.GroupBy(static edit => edit.SourcePath).OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            var current = capture.Buffers.Single(item => UriPath(item.Uri) == group.Key);
            var edits = new JsonArray();
            foreach (var edit in group.OrderBy(static edit => edit.Start))
            {
                var value = new JsonObject
                {
                    ["range"] = OffsetRange(current.Buffer.Text, edit.Start, edit.Length),
                    ["newText"] = edit.Replacement,
                };
                if (manualScopes.Count != 0)
                    value["annotationId"] = "lithosharp-static-markdown";
                edits.Add((JsonNode)value);
            }
            documents.Add((JsonNode)new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = current.Uri, ["version"] = current.Buffer.Version },
                ["edits"] = edits,
            });
        }
        var result = new JsonObject { ["documentChanges"] = documents };
        if (manualScopes.Count != 0)
            result["changeAnnotations"] = new JsonObject
            {
                ["lithosharp-static-markdown"] = new JsonObject
                {
                    ["label"] = "Rename captured static Markdown references",
                    ["needsConfirmation"] = true,
                    ["description"] = string.Join("\n", manualScopes),
                },
            };
        return result;
    }

    private static string FileUriPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var value) || !value.IsFile || value.Query.Length != 0 || value.Fragment.Length != 0)
            throw new ReferenceRequestException(-32602, "A document move requires a local file URI.");
        return Path.GetFullPath(UriPath(value.AbsoluteUri)).Replace('\\', '/');
    }

    private static string NewReferenceProjectPath(ReferenceCapture capture, string newPath)
    {
        var source = capture.Buffers.Single(item => ReferenceEquals(item.Buffer, capture.Source));
        var sourcePath = Path.GetFullPath(UriPath(source.Uri));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in capture.Context.Folders)
        {
            var root = UriPath(folder);
            if (!Path.IsPathRooted(root) || !string.Equals(Path.GetFullPath(source.ProjectPath, root).Normalize(), sourcePath.Normalize(), comparison))
                continue;
            try
            {
                _ = ContentInputPolicy.NormalizePath(Path.GetRelativePath(root, sourcePath).Replace('\\', '/'));
                var relative = ContentInputPolicy.NormalizePath(Path.GetRelativePath(root, newPath).Replace('\\', '/'));
                candidates.Add(Path.IsPathRooted(source.ProjectPath) ? newPath : relative);
            }
            catch (ArgumentException) { }
        }
        if (candidates.Count != 1)
            throw new ReferenceRequestException(-32602, "The move does not have one contained acquired project destination.");
        return candidates.Single();
    }

    private void RunReferenceRequest(string rawId, Func<CancellationToken, ReferenceResponse> operation)
    {
        var cancellation = new CancellationTokenSource();
        requests[rawId] = cancellation;
        var task = Task.Run(() => operation(cancellation.Token), cancellation.Token);
        background[rawId] = task;
        _ = task.ContinueWith(completed =>
        {
            background.TryRemove(rawId, out _);
            requests.TryRemove(rawId, out _);
            cancellation.Dispose();
            if (completed.IsCanceled)
                ReplyError(rawId, -32800, "Reference request cancelled because its input is no longer current.");
            else if (completed.Exception?.GetBaseException() is ReferenceRequestException rejected)
                ReplyError(rawId, rejected.Code, rejected.Message);
            else if (completed.Exception?.GetBaseException() is ArgumentException invalid)
                ReplyError(rawId, -32602, invalid.Message);
            else if (completed.IsFaulted)
                ReplyError(rawId, -32603, "Reference inspection failed.");
            else
                lock (stateGate)
                {
                    try
                    {
                        ReplyReferenceResponse(rawId, completed.Result);
                    }
                    catch (OperationCanceledException)
                    {
                        ReplyError(rawId, -32800, "Reference inputs changed before the result could be published.");
                    }
                }
        }, TaskScheduler.Default);
    }

    private void ReplyReferenceResponse(string rawId, ReferenceResponse response)
    {
        Reply(rawId, response switch
        {
            ImmediateReferenceResponse immediate => immediate.Result,
            CapturedReferenceResponse captured => Validate(captured),
        });

        JsonNode? Validate(CapturedReferenceResponse captured)
        {
            ValidateReferences(captured.Capture, CancellationToken.None);
            return captured.Result;
        }
    }
}
