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

internal static partial class DocumentationVerification
{
    private static async Task<SnippetCapture?> CaptureSnippetAsync(string root, DocumentSnippet snippet,
        IReadOnlyList<ContentDependency> inputs, string configuration, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(snippet.DocumentPath, root);
        var original = await ContentPath.ReadAllBytesAsync(root, path, cancellationToken).ConfigureAwait(false);
        var documentHash = Hash(original);
        if (snippet.DocumentHash is not null && snippet.DocumentHash != documentHash)
            return null;
        var raw = SnippetUtf8.GetString(original);
        var analysis = MarkdownParser.Analyze(raw, MarkdownAnalysisParts.Fences, "snippet-verification", snippet.DocumentPath,
            null, new MarkdownParseOptions(MarkdownFrontMatterRecovery.TreatAsBody, profileId: MarkdownProfile.Documentation), cancellationToken);
        if (analysis.Status != MarkdownParseStatus.Complete || analysis.Fences is null)
            return null;
        var fences = analysis.Fences.Where(fence => snippet.FenceStart is { } start ? fence.RawSpan.Start == start
            : SnippetId().Matches(fence.Info ?? string.Empty).Select(match => match.Groups[1].Value.Normalize(NormalizationForm.FormC))
                .Contains(snippet.Id, StringComparer.Ordinal)).ToArray();
        if (fences.Length != 1 || !fences[0].Closed || snippet.FenceStart is null && SnippetId().Matches(fences[0].Info ?? string.Empty).Count != 1)
            return null;
        var fence = fences[0];
        var source = analysis.Document.Coordinates;
        SiteSourceLocation Locate(int start, int length)
        {
            var from = source.GetLinePosition(start);
            var to = source.GetLinePosition(checked(start + length));
            return new SiteSourceLocation(snippet.DocumentPath, from.Line, from.Column, to.Line, to.Column);
        }
        var location = Locate(fence.RawSpan.Start, fence.RawSpan.Length);
        var bodyStart = analysis.BodySpan?.Start ?? 0;
        var inclusion = await MarkdownCodeInclusion.ResolveAsync(raw, raw[bodyStart..], Path.GetDirectoryName(path)!, root,
            snippet.DocumentPath, cancellationToken).ConfigureAwait(false);
        if (inclusion.Diagnostics.Any(static diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error))
            throw new InvalidOperationException(string.Join("\n", inclusion.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var selectedInclude = inclusion.Resolved.SingleOrDefault(item => bodyStart + item.SpanStart == fence.RawSpan.Start);
        var related = new List<SiteSourceLocation>();
        if (selectedInclude is not null)
        {
            var index = inclusion.Resolved.ToList().IndexOf(selectedInclude);
            if (inclusion.SourceMap is not null && index < inclusion.Origins.Count)
            {
                foreach (var origin in inclusion.SourceMap.Map(inclusion.Origins[index].OutputSpan, cancellationToken).Origins)
                {
                    if (origin.Source.SourceId != selectedInclude.TargetRelativePath)
                        continue;
                    var targetSource = new TextCoordinateIndex(origin.Source.Text);
                    var from = targetSource.GetLinePosition(origin.Span.Start);
                    var to = targetSource.GetLinePosition(origin.Span.End);
                    related.Add(new SiteSourceLocation(origin.Source.SourceId, from.Line, from.Column, to.Line, to.Column));
                }
            }
            if (related.Count == 0)
                related.Add(new SiteSourceLocation(selectedInclude.TargetRelativePath));
        }
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["document/" + snippet.DocumentPath] = documentHash,
            ["code"] = selectedInclude is null ? Hash(SnippetUtf8.GetBytes(fence.Content.Text ?? string.Empty)) : Hash(selectedInclude.TargetBytes),
        };
        var project = Path.GetFullPath(snippet.ProjectPath, root);
        hashes["project/" + snippet.ProjectPath] = Hash(await ContentPath.ReadAllBytesAsync(root, project, cancellationToken).ConfigureAwait(false));
        if (selectedInclude is not null)
            hashes["include/" + selectedInclude.TargetRelativePath] = selectedInclude.RawHash;
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hashes[input.Kind + "/" + input.Key] = input.Kind == ContentDependencyKind.File
                ? BuildInputFingerprint.FromContainedFile(root, input.PhysicalFilePath) : input.Value!;
        }
        var sdk = await RunCommandAsync(project, ["--version"], cancellationToken).ConfigureAwait(false);
        if (sdk.ExitCode != 0 || string.IsNullOrWhiteSpace(sdk.Output))
            throw new InvalidOperationException("The effective .NET SDK could not be identified.");
        var fingerprint = Hash(SnippetUtf8.GetBytes(JsonSerializer.Serialize(new
        {
            version = 1,
            snippet.Id,
            snippet.DocumentPath,
            snippet.ProjectPath,
            snippet.TestFilter,
            apiReferences = snippet.ApiReferences.OrderBy(static key => key.ToString(), StringComparer.Ordinal),
            configuration,
            sdk = sdk.Output.Trim(),
            parser = SyntamarkInfo.ParserVersion,
            inputs = hashes,
        })));
        return new(snippet, fingerprint, location, related);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [GeneratedRegex("(?:^|\\s)snippet=\"([^\"]+)\"(?=\\s|$)")]
    internal static partial Regex SnippetId();
}
