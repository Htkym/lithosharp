using Syntamark;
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
    private static IReadOnlyList<DocusaurusMigrationComponentChange> ScanManualComponentChanges(
        string text,
        Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        var visible = BlankNonExecutable(text);
        var changes = new List<DocusaurusMigrationComponentChange>();
        foreach (var profileChange in DocusaurusProfile.ManualComponentChanges)
        {
            var index = FindManualComponentReference(visible, profileChange.Name);
            if (index < 0)
                continue;
            changes.Add(new(profileChange.Name, profileChange.Kind, profileChange.FunctionalEquivalence, profileChange.Note));
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Manual replacement for '{profileChange.Name}' is classified as {profileChange.Kind}: {profileChange.Note}",
                LineOf(text, index), null, "Review the replacement and preserve the documented appearance and interaction behavior where required."));
        }

        foreach (Match match in ImportRegex().Matches(visible))
        {
            var name = match.Groups["name"].Value;
            if (DocusaurusProfile.IsSupportedImport(name) || name is "@docusaurus/Link" or "@docusaurus/Translate"
                || changes.Any(change => change.Component == name))
                continue;
            const string note = "No verified replacement is known; keep this construct manual and do not claim functional equivalence.";
            changes.Add(new(name, MigrationComponentChangeKind.Unverified, MigrationFunctionalEquivalence.Unverified, note));
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Component import '{name}' has no verified migration mapping.", LineOf(text, match.Index), null,
                "Verify the component behavior and choose an explicit manual replacement."));
        }

        return changes;
    }

    private static int FindManualComponentReference(string text, string name)
    {
        foreach (Match match in ImportRegex().Matches(text))
            if (match.Groups["name"].Value.Contains(name, StringComparison.Ordinal))
                return match.Index;
        foreach (Match match in BareImportRegex().Matches(text))
            if (match.Groups["name"].Value.Contains(name, StringComparison.Ordinal))
                return match.Index;
        var usage = Regex.Match(text, $"<{Regex.Escape(name)}(?=[\\s/>])", RegexOptions.CultureInvariant);
        return usage.Success ? usage.Index : -1;
    }

    private static void ScanRelativeImages(string body, string relative, int firstLine, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        var inFence = false;
        var lines = body.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
                continue;
            foreach (Match match in InlineImageRegex().Matches(lines[index]))
                if (IsRelativeAsset(match.Groups["url"].Value))
                {
                    raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                        $"Relative image '{match.Groups["url"].Value}' in '{relative}' is not bundled; use a JS import or serve the file.", firstLine + index,
                        null, "Replace the markdown image with a JS import, or copy the file next to the published output."));
                    return;
                }
        }

        foreach (Match match in ReferenceImageRegex().Matches(body))
            if (IsRelativeAsset(match.Groups["url"].Value.Trim('<', '>', '"')))
            {
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"Relative image '{match.Groups["url"].Value}' in '{relative}' is not bundled; use a JS import or serve the file.", firstLine + LineOf(body, match.Index) - 1,
                    null, "Replace the markdown image with a JS import, or copy the file next to the published output."));
                return;
            }
    }

    private static bool IsRelativeAsset(string url) =>
        url.Length > 0 && (url[0] == '.'
            || (url.IndexOf(':') < 0 && url[0] != '/' && url[0] != '#' && url[0] != '{' && url[0] != '<'));

    private static bool ScanImports(string text, SortedSet<int> lineDrops, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        var exactLinkRemoved = false;
        foreach (Match match in ImportRegex().Matches(BlankNonExecutable(text)))
        {
            var name = match.Groups["name"].Value;
            var line = LineOf(text, match.Index);
            if (DocusaurusProfile.IsSupportedImport(name))
                continue;
            if (name is "@docusaurus/Link" or "@docusaurus/Translate")
            {
                if (TryRemovableImport(text, match, name, out var importLine, out var component, out var alias))
                {
                    lineDrops.Add(importLine);
                    raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        $"Default '{component}' import is removed; the bare component resolves from the runtime map.", importLine,
                        $"Remove line {importLine}; use bare <{component}> without an import.", null));
                    if (name == "@docusaurus/Link")
                    {
                        exactLinkRemoved = true;
                    }

                    continue;
                }

                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    alias is null
                        ? $"'{name}' has no matching import path; rewrite the usage to the bare component."
                        : $"'{name}' is imported as '{alias}'; rewrite usages to the bare <{(name == "@docusaurus/Link" ? "Link" : "Translate")}> component without an import.",
                    line,
                    null, $"Remove the '{name}' import and use the bare component."));
                continue;
            }

            if (name is "@docusaurus/useBaseUrl" or "@docusaurus/useDocusaurusContext" || HookUseRegex().IsMatch(ImportLine(text, match)))
            {
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"'{name}' has no LithoSharp export; rewrite call sites to usePageContext from @lithosharp/runtime.", line,
                    null, "Rewrite call sites to usePageContext from @lithosharp/runtime."));
                continue;
            }

            if (name is "@docusaurus/router" or "@docusaurus/useBrokenLinks" or "@docusaurus/useIsBrowser"
                or "@docusaurus/theme-common" or "@docusaurus/plugin-content-docs/client")
            {
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"'{name}' renders with static fallback values; verify the output or rewrite call sites to usePageContext from @lithosharp/runtime.", line,
                    null, "Verify the static fallback output, or rewrite call sites to usePageContext from @lithosharp/runtime."));
                continue;
            }

            raise(DocusaurusMigrationVerdict.Unsupported, new(UnsupportedImport, SiteDiagnosticSeverity.Error,
                "Unsupported import requires an explicit replacement: " + name, line, null, null));
        }

        ScanBareImports(text, raise);
        return exactLinkRemoved;
    }

    internal static IEnumerable<string> MarkdownImports(string text)
    {
        if (!text.Contains("import", StringComparison.Ordinal))
            yield break;
        foreach (Match match in BareImportRegex().Matches(BlankNonExecutable(text, blankDirectives: false)))
        {
            var name = match.Groups["name"].Value;
            if ((name.StartsWith("./", StringComparison.Ordinal) || name.StartsWith("../", StringComparison.Ordinal))
                && Path.GetExtension(name) is ".md" or ".mdx")
                yield return name;
        }
    }

    private static void ScanBareImports(string text, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        var visible = BlankNonExecutable(text);
        foreach (Match match in BareImportRegex().Matches(visible))
        {
            var name = match.Groups["name"].Value;
            if (name.StartsWith("@docusaurus/", StringComparison.Ordinal) || name.StartsWith("@theme/", StringComparison.Ordinal))
                continue;
            if (name is "react" || name is "react-dom" || name.StartsWith("react-dom/", StringComparison.Ordinal)
                || name is "react/jsx-runtime" || name.StartsWith("@lithosharp/", StringComparison.Ordinal)
                || name is "lithosharp:live-runtime" || name.StartsWith("./", StringComparison.Ordinal)
                || name.StartsWith("../", StringComparison.Ordinal))
                continue;
            var line = LineOf(text, match.Index);
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Bare package import '{name}' is not installed by migration; install it in the target project or rewrite the usage.", line,
                null, $"Install '{name}' in the target site project, or replace the usage."));
        }
    }

    private static string BlankNonExecutable(string text, bool blankDirectives = true)
    {
        var lines = text.Split('\n');
        var inFence = false;
        var fenceLength = 0;
        var fenceChar = '\0';
        var inMdxBlock = false;
        var mdxLength = 0;
        var mdxChar = '\0';
        var inDirective = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            var markerLength = FenceMarkerLength(trimmed);
            if (markerLength > 0)
            {
                var markerChar = trimmed[0];
                if (inMdxBlock)
                {
                    if (markerChar == mdxChar && markerLength >= mdxLength)
                        inMdxBlock = false;
                    else
                        lines[index] = new string(' ', lines[index].Length);
                    continue;
                }

                if (!inFence)
                {
                    var rest = trimmed[markerLength..];
                    if (IsMdxCodeBlockOpen(rest))
                    {
                        inMdxBlock = true;
                        mdxLength = markerLength;
                        mdxChar = markerChar;
                        continue;
                    }

                    inFence = true;
                    fenceLength = markerLength;
                    fenceChar = markerChar;
                    continue;
                }

                if (markerChar == fenceChar && markerLength >= fenceLength)
                    inFence = false;
                continue;
            }

            if (blankDirectives && trimmed.StartsWith(":::", StringComparison.Ordinal))
            {
                inDirective = !inDirective;
                continue;
            }

            if (inFence || inDirective)
                lines[index] = new string(' ', lines[index].Length);
        }

        return string.Join('\n', lines);
    }

    private static int FenceMarkerLength(string trimmed)
    {
        if (trimmed.Length == 0 || (trimmed[0] != '`' && trimmed[0] != '~'))
            return 0;
        var length = 0;
        while (length < trimmed.Length && trimmed[length] == trimmed[0])
            length++;
        return length >= 3 ? length : 0;
    }

    private static bool IsMdxCodeBlockOpen(string rest) =>
        rest.StartsWith("mdx-code-block", StringComparison.Ordinal)
        && (rest.Length == "mdx-code-block".Length || char.IsWhiteSpace(rest["mdx-code-block".Length]));

    private static string ImportLine(string text, Match match)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, match.Index - 1)) + 1;
        var end = text.IndexOf('\n', match.Index);
        return text[start..(end < 0 ? text.Length : end)];
    }

    private static bool TryRemovableImport(string text, Match match, string module, out int line, out string component, out string? alias)
    {
        line = 0;
        alias = null;
        component = module == "@docusaurus/Link" ? "Link" : "Translate";
        var single = ImportLine(text, match);
        if (!single.Contains("import", StringComparison.Ordinal) || !single.Contains(module, StringComparison.Ordinal))
            return false;
        var statement = ImportStatementRegex().Match(single);
        if (!statement.Success || statement.Groups["module"].Value != module)
            return false;
        var spec = statement.Groups["spec"].Value.Trim();
        if (spec.StartsWith('{'))
        {
            if (module != "@docusaurus/Translate")
                return false;
            var names = spec.Trim('{', '}', ' ').Split(',').Select(part => part.Trim().Split(" as ")[0].Trim()).ToArray();
            if (names.Length != 1 || names[0] != "Translate")
                return false;
            line = LineOf(text, match.Index);
            return true;
        }

        if (spec.StartsWith('*'))
            return false;
        var comma = spec.IndexOf(',');
        var local = (comma < 0 ? spec : spec[..comma]).Trim();
        if (local.Length == 0 || comma >= 0)
        {
            alias = local.Length == 0 ? null : local;
            return false;
        }

        if (!string.Equals(local, component, StringComparison.Ordinal))
        {
            alias = local;
            return false;
        }

        line = LineOf(text, match.Index);
        return true;
    }
}
