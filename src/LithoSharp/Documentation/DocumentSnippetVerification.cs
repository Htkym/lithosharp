using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Xml;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using Syntamark;

namespace LithoSharp.Documentation;

internal sealed class DocumentSnippet
{
    private IReadOnlyList<DocumentKey> apiReferences = [];

    public DocumentSnippet(string id, string documentPath, string projectPath, string? testFilter = null, string? skipReason = null)
    {
        Id = new ContentEntryId(id).Value;
        if (Id.Contains('"'))
            throw new ArgumentException("A snippet ID must be representable as one quoted fence attribute.", nameof(id));
        DocumentPath = ContentDependency.FromFile(documentPath).PhysicalFilePath;
        ProjectPath = ContentDependency.FromFile(projectPath).PhysicalFilePath;
        if (!ProjectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A snippet must select an explicit trusted .csproj.", nameof(projectPath));
        if (testFilter is not null && string.IsNullOrWhiteSpace(testFilter))
            throw new ArgumentException("A test filter must not be empty.", nameof(testFilter));
        if (skipReason is not null && string.IsNullOrWhiteSpace(skipReason))
            throw new ArgumentException("Skipping a snippet requires a reason.", nameof(skipReason));
        TestFilter = testFilter;
        SkipReason = skipReason;
    }

    public string Id { get; }
    public string DocumentPath { get; }
    public string ProjectPath { get; }
    public string? TestFilter { get; }
    internal int? FenceStart { get; init; }
    internal string? DocumentHash { get; init; }
    public string? SkipReason { get; }
    public IReadOnlyList<DocumentKey> ApiReferences
    {
        get => apiReferences;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var keys = value.ToArray();
            foreach (var key in keys)
                DocumentSemanticDocument.ValidateKey(key);
            if (keys.Distinct().Count() != keys.Length)
                throw new ArgumentException("A snippet's API references must be unique.", nameof(value));
            apiReferences = Array.AsReadOnly(keys);
        }
    }
}

internal enum DocumentSnippetVerificationState
{
    Success,
    Failure,
    NotRun,
    Skipped,
    OutOfScope,
}

internal sealed class DocumentSnippetVerificationResult
{
    internal DocumentSnippetVerificationResult(DocumentSnippet snippet, string? fingerprint,
        DocumentSnippetVerificationState state, SiteSourceLocation? location,
        IReadOnlyList<SiteSourceLocation> relatedLocations, string message, DateTimeOffset? executedAt = null)
    {
        Snippet = snippet;
        Fingerprint = fingerprint;
        State = state;
        Location = location;
        ExecutedAt = executedAt;
        RelatedLocations = Array.AsReadOnly(relatedLocations.ToArray());
        Message = message;
        if (state != DocumentSnippetVerificationState.Success)
            Diagnostic = new SiteDiagnostic("LSDOC301", state == DocumentSnippetVerificationState.Failure
                ? SiteDiagnosticSeverity.Error : SiteDiagnosticSeverity.Info, message, location,
                "snippet-verification", RelatedLocations);
    }

    public DocumentSnippet Snippet { get; }
    public string? Fingerprint { get; }
    public DocumentSnippetVerificationState State { get; }
    public SiteSourceLocation? Location { get; }
    public IReadOnlyList<SiteSourceLocation> RelatedLocations { get; }
    public string Message { get; }
    public DateTimeOffset? ExecutedAt { get; }
    public SiteDiagnostic? Diagnostic { get; }
}

internal static partial class DocumentationVerification
{
    private static readonly UTF8Encoding SnippetUtf8 = new(false, true);

    public static Task<IReadOnlyList<DocumentSnippetVerificationResult>> InspectSnippetsAsync(
        string trustedRoot, IEnumerable<DocumentSnippet> snippets, IEnumerable<ContentDependency> validationInputs,
        string configuration, IEnumerable<DocumentSnippetVerificationResult>? previousResults = null,
        CancellationToken cancellationToken = default) =>
        ProcessSnippetsAsync(trustedRoot, snippets, validationInputs, configuration, false, previousResults, cancellationToken);

    public static Task<IReadOnlyList<DocumentSnippetVerificationResult>> VerifySnippetsAsync(
        string trustedRoot, IEnumerable<DocumentSnippet> snippets, IEnumerable<ContentDependency> validationInputs,
        string configuration, CancellationToken cancellationToken = default) =>
        ProcessSnippetsAsync(trustedRoot, snippets, validationInputs, configuration, true, null, cancellationToken);

    private sealed record SnippetCapture(DocumentSnippet Snippet, string Fingerprint,
        SiteSourceLocation Location, IReadOnlyList<SiteSourceLocation> RelatedLocations);

    private static async Task<IReadOnlyList<DocumentSnippetVerificationResult>> ProcessSnippetsAsync(
        string trustedRoot, IEnumerable<DocumentSnippet> snippets, IEnumerable<ContentDependency> validationInputs,
        string configuration, bool execute, IEnumerable<DocumentSnippetVerificationResult>? previousResults,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedRoot);
        ArgumentNullException.ThrowIfNull(snippets);
        ArgumentNullException.ThrowIfNull(validationInputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);
        var root = Path.GetFullPath(trustedRoot);
        var declarations = snippets.ToArray();
        if (declarations.Any(static snippet => snippet is null))
            throw new ArgumentException("Snippet declarations must not contain null.", nameof(snippets));
        if (declarations.GroupBy(static snippet => (snippet.DocumentPath.Normalize(NormalizationForm.FormC), snippet.Id)).Any(static group => group.Count() > 1))
            throw new ArgumentException("A document's snippet IDs must be unique.", nameof(snippets));
        var inputs = ContentDependency.Snapshot(validationInputs);
        if (inputs.Any(static input => input.Kind == ContentDependencyKind.Asset))
            throw new ArgumentException("Snippet verification requires explicit file/value dependencies, not an asset ID.", nameof(validationInputs));
        var previousSnapshot = previousResults?.ToArray() ?? [];
        if (previousSnapshot.Any(static result => result is null))
            throw new ArgumentException("Previous results must not contain null.", nameof(previousResults));
        var previous = previousSnapshot.ToDictionary(static result => (result.Snippet.DocumentPath, result.Snippet.Id));
        var results = new List<DocumentSnippetVerificationResult>();
        var captures = new List<SnippetCapture>();
        foreach (var snippet in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var captured = await CaptureSnippetAsync(root, snippet, inputs, configuration, cancellationToken).ConfigureAwait(false);
                if (captured is null)
                {
                    results.Add(new(snippet, null, DocumentSnippetVerificationState.OutOfScope,
                        new SiteSourceLocation(snippet.DocumentPath), [],
                        $"Snippet '{snippet.Id}' is not uniquely identified by a closed parsed fence; no tests were run."));
                    continue;
                }
                if (snippet.SkipReason is not null)
                    results.Add(Result(captured, DocumentSnippetVerificationState.Skipped, snippet.SkipReason));
                else if (!execute)
                {
                    var changed = previous.TryGetValue((snippet.DocumentPath, snippet.Id), out var prior)
                        && prior.Fingerprint != captured.Fingerprint;
                    results.Add(Result(captured, DocumentSnippetVerificationState.NotRun,
                        changed ? "Verification inputs changed; the previous execution no longer verifies this snippet."
                            : "No tests were executed for this inspection."));
                }
                else
                    captures.Add(captured);
            }
            catch (Exception exception) when (SnippetCaptureError(exception))
            {
                results.Add(new(snippet, null, DocumentSnippetVerificationState.OutOfScope,
                    new SiteSourceLocation(snippet.DocumentPath), [],
                    $"Snippet '{snippet.Id}' could not be captured; no tests were run: {exception.Message}"));
            }
        }
        foreach (var group in captures.GroupBy(static capture => (capture.Snippet.ProjectPath, capture.Snippet.TestFilter)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var evidence = new SnippetExecutionEvidence();
            var path = Path.GetFullPath(group.Key.ProjectPath, root);
            var arguments = new List<string> { "test", "--project", path, "--no-restore", "--configuration", configuration,
                "--report-trx", "--results-directory", evidence.Directory };
            if (group.Key.TestFilter is { } filter)
                arguments.AddRange(["--treenode-filter", filter]);
            CommandResult execution;
            try
            {
                execution = await RunCommandAsync(path, arguments.ToArray(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (SnippetCaptureError(exception))
            {
                foreach (var captured in group)
                    results.Add(Result(captured, DocumentSnippetVerificationState.Failure,
                        "The explicitly selected test command could not run: " + exception.Message));
                continue;
            }
            var summary = InspectSnippetExecutionReports(evidence.Directory, execution.ExitCode, cancellationToken);
            var executedAt = DateTimeOffset.UtcNow;
            foreach (var captured in group)
            {
                try
                {
                    var after = await CaptureSnippetAsync(root, captured.Snippet, inputs, configuration, cancellationToken).ConfigureAwait(false);
                    if (after is null || captured.Fingerprint != after.Fingerprint)
                    {
                        results.Add(Result(captured, DocumentSnippetVerificationState.NotRun,
                            "Inputs changed during verification; its result does not verify the current snippet.", executedAt));
                        continue;
                    }
                    results.Add(Result(captured, summary.State, summary.Message
                        + (execution.ExitCode == 0 ? string.Empty : $"\n{execution.Error}\n{execution.Output}"), executedAt));
                }
                catch (Exception exception) when (SnippetCaptureError(exception))
                {
                    results.Add(Result(captured, DocumentSnippetVerificationState.NotRun,
                        "Current inputs could not be verified after execution: " + exception.Message, executedAt));
                }
            }
        }
        for (var index = 0; index < results.Count; index++)
        {
            var result = results[index];
            if (result.State != DocumentSnippetVerificationState.Success)
                continue;
            var captured = captures.Single(capture => ReferenceEquals(capture.Snippet, result.Snippet));
            try
            {
                var current = await CaptureSnippetAsync(root, result.Snippet, inputs, configuration, cancellationToken).ConfigureAwait(false);
                if (current is null || current.Fingerprint != result.Fingerprint)
                    results[index] = Result(captured, DocumentSnippetVerificationState.NotRun,
                        "Later verification changed these inputs; the earlier execution no longer verifies the current snippet.", result.ExecutedAt);
            }
            catch (Exception exception) when (SnippetCaptureError(exception))
            {
                results[index] = Result(captured, DocumentSnippetVerificationState.NotRun,
                    "Current inputs could not be verified before publication: " + exception.Message, result.ExecutedAt);
            }
        }
        return Array.AsReadOnly(results.OrderBy(result => Array.IndexOf(declarations, result.Snippet)).ToArray());
    }

    private static DocumentSnippetVerificationResult Result(SnippetCapture capture, DocumentSnippetVerificationState state,
        string message, DateTimeOffset? executedAt = null) =>
        new(capture.Snippet, capture.Fingerprint, state, capture.Location, capture.RelatedLocations, message, executedAt);

    internal sealed record SnippetExecutionSummary(DocumentSnippetVerificationState State, string Message);
}
