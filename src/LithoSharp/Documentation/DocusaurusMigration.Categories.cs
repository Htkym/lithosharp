using Syntamark.Compilation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal static partial class DocusaurusMigration
{
    private static void ValidateCategoryLinks(
        List<DocusaurusMigrationFile> files,
        List<KeyValuePair<string, byte[]>> outputs,
        HashSet<(string Input, string Id)> seenIds)
    {
        foreach (var file in files.Where(file => file.ConvertedPath is not null
            && file.SourcePath.Split('/')[^1] is "_category_.json" or "_category_.yml" or "_category_.yaml").ToArray())
        {
            var output = outputs.FindIndex(pair => pair.Key == file.ConvertedPath);
            if (output < 0 || !TryDecode(outputs[output].Value, out var text))
                continue;
            if (file.SourcePath.EndsWith(".json", StringComparison.Ordinal))
            {
                if (text.Contains("\"link\"", StringComparison.Ordinal) && text.Contains("\"doc\"", StringComparison.Ordinal))
                    RaiseFile(files, file.SourcePath, DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                        $"Category link in '{file.SourcePath}' needs human verification (JSON link blocks are not rewritten).", 1,
                        null, "Verify the category link target."));
                continue;
            }

            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None).ToList();
            var drops = new List<int>();
            var exotic = new List<int>();
            for (var index = 0; index < lines.Count; index++)
            {
                if (!lines[index].StartsWith("link:", StringComparison.Ordinal)
                    || !string.IsNullOrWhiteSpace(lines[index]["link:".Length..]))
                    continue;
                var end = index;
                while (end + 1 < lines.Count && lines[end + 1].Length > 0
                    && lines[end + 1][0] is ' ' or '\t')
                    end++;
                var block = lines[(index + 1)..(end + 1)];
                var type = block.Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("type:", StringComparison.Ordinal));
                if (type is null || !type["type:".Length..].Trim().Equals("doc", StringComparison.Ordinal))
                    continue;
                var idLine = block.Select((line, offset) => (line, offset)).FirstOrDefault(pair => pair.line.TrimStart().StartsWith("id:", StringComparison.Ordinal));
                if (idLine == default || block.Any(line =>
                    {
                        var trimmed = line.Trim();
                        return trimmed.Contains(':') && !trimmed.StartsWith("type:", StringComparison.Ordinal)
                            && !trimmed.StartsWith("id:", StringComparison.Ordinal);
                    }))
                {
                    exotic.Add(index + 1);
                    continue;
                }

                var id = YamlScalar(idLine.line.Trim()["id:".Length..].Trim());
                var input = CategoryVariantInput(file.SourcePath);
                if (input is not null && seenIds.Contains((input, id)))
                    continue;
                for (var line = index + 1; line <= end + 1; line++)
                    drops.Add(line);
                var at = files.FindIndex(item => item.SourcePath == file.SourcePath);
                var current = files[at];
                files[at] = current with
                {
                    Verdict = DocusaurusMigrationVerdict.ManualActionRequired > current.Verdict
                        ? DocusaurusMigrationVerdict.ManualActionRequired : current.Verdict,
                    Issues = current.Issues.Concat([new DocusaurusMigrationIssue(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                        $"Category link id '{id}' matches no converted document; the link is removed, the category stays.", index + 1,
                        null, "Restore the link with a valid document id, or keep the unlinked category.")])
                        .OrderByDescending(item => item.Severity).ThenBy(item => item.Line).ToArray(),
                    Edits = current.Edits.Concat(drops.Skip(drops.Count - (end - index + 1))
                        .Select(line => new DocusaurusMigrationEdit(MigrationActionKind.ReplaceLines, line, line, ""))).ToArray(),
                };
            }

            foreach (var line in exotic)
                RaiseFile(files, file.SourcePath, DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"Category link in '{file.SourcePath}' has an unexpected shape; verify its target.", line,
                    null, "Verify the category link target and shape."));
            if (drops.Count == 0)
                continue;
            foreach (var line in drops.OrderByDescending(line => line))
                lines.RemoveAt(line - 1);
            outputs[output] = new(outputs[output].Key, StrictUtf8.GetBytes(string.Join(newline, lines)));
        }
    }

    private static string? CategoryVariantInput(string sourcePath)
    {
        var segments = sourcePath.Split('/');
        if (segments[0] == "docs")
            return "docs";
        if (segments[0] == "versioned_docs" && segments.Length > 1 && segments[1].StartsWith("version-", StringComparison.Ordinal))
            return $"versioned_docs/{segments[1]}";
        if (segments[0] == "i18n" && segments.Length > 4 && segments[2] == "docusaurus-plugin-content-docs"
            && (segments[3] == "current" || segments[3].StartsWith("version-", StringComparison.Ordinal)))
            return string.Join('/', segments[..4]);
        return null;
    }

    private static string YamlScalar(string value)
    {
        var text = value.Trim();
        if (text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
            return text[1..^1];
        var hash = text.IndexOf(" #", StringComparison.Ordinal);
        return (hash < 0 ? text : text[..hash]).Trim();
    }

    private sealed record AnalyzedDocument(
        string? ConvertedPath,
        byte[] Bytes,
        string Kind,
        DocusaurusMigrationRoute? Route,
        IReadOnlyList<DocusaurusMigrationEdit> Edits,
        IReadOnlyList<DocusaurusMigrationComponentChange>? ComponentChanges = null);

    private static string Fingerprint(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string FingerprintSource(IReadOnlyList<DocusaurusMigrationFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.OrderBy(file => file.SourcePath, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.SourcePath + "\0"));
            hash.AppendData(Convert.FromHexString(file.SourceFingerprint));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string? ReadSourceVersion(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var section in new[] { "dependencies", "devDependencies", "peerDependencies", "optionalDependencies" })
            {
                if (root.TryGetProperty(section, out var dependencies)
                    && dependencies.ValueKind == JsonValueKind.Object
                    && dependencies.TryGetProperty("@docusaurus/core", out var version)
                    && version.ValueKind == JsonValueKind.String)
                {
                    return version.GetString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static void AddLinkRewriteEdits(
        List<DocusaurusMigrationEdit> edits, string before, string after,
        SortedSet<int> drops, List<(int Line, string Text)> replacements)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
            return;
        var beforeLines = before.Split(["\r\n", "\n"], StringSplitOptions.None);
        var afterLines = after.Split(["\r\n", "\n"], StringSplitOptions.None);
        if (beforeLines.Length != afterLines.Length)
            return;
        var skip = new HashSet<int>(drops);
        foreach (var (line, _) in replacements)
            skip.Add(line);
        for (var index = 0; index < beforeLines.Length; index++)
            if (!skip.Contains(index + 1) && !string.Equals(beforeLines[index], afterLines[index], StringComparison.Ordinal))
                edits.Add(new(MigrationActionKind.ReplaceLines, index + 1, index + 1, afterLines[index]));
    }
    private static (string[] Scope, string? VariantInput, string Kind, string Prefix)? ResolveInput(
        string[] segments, DocusaurusMigrationOptions options, IReadOnlyList<string> versions)
    {
        string[] scope;
        string? variantInput;
        string kind;
        string prefix;
        if (segments[0] == "docs")
        {
            scope = segments[1..];
            variantInput = "docs";
            kind = "doc";
            prefix = versions.Count > 0 ? $"{options.DocsRoutePrefix}/next" : options.DocsRoutePrefix;
        }
        else if (segments[0] == "blog")
        {
            scope = segments[1..];
            variantInput = null;
            kind = "blog";
            prefix = options.BlogRoutePrefix;
        }
        else if (segments[0] == "versioned_docs" && segments.Length > 2 && segments[1].StartsWith("version-", StringComparison.Ordinal))
        {
            scope = segments[2..];
            var version = segments[1][8..];
            variantInput = $"versioned_docs/version-{version}";
            kind = "doc";
            prefix = string.Equals(version, versions.FirstOrDefault(), StringComparison.Ordinal)
                ? options.DocsRoutePrefix
                : $"{options.DocsRoutePrefix}/{version}";
        }
        else if (segments[0] == "i18n" && segments.Length > 4 && segments[2] == "docusaurus-plugin-content-docs"
            && (segments[3] == "current" || segments[3].StartsWith("version-", StringComparison.Ordinal)))
        {
            scope = segments[4..];
            var version = segments[3] == "current" ? "current" : segments[3][8..];
            variantInput = $"i18n/{segments[1]}/docusaurus-plugin-content-docs/{segments[3]}";
            kind = "doc";
            prefix = $"{segments[1]}/{options.DocsRoutePrefix}{(version == "current" ? "" : "/" + version)}";
        }
        else if (segments[0] == "i18n" && segments.Length > 3 && segments[2] == "docusaurus-plugin-content-blog")
        {
            scope = segments[3..];
            variantInput = null;
            kind = "blog";
            prefix = $"{segments[1]}/{options.BlogRoutePrefix}";
        }
        else
            return null;
        return (scope, variantInput, kind, prefix);
    }
}
