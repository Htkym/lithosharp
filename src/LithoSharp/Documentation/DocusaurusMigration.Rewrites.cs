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
    private static byte[] DropLines(string text, SortedSet<int> lineDrops)
    {
        if (lineDrops.Count == 0)
            return StrictUtf8.GetBytes(text);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None).ToList();
        foreach (var drop in lineDrops.OrderByDescending(line => line))
            lines.RemoveAt(drop - 1);
        return StrictUtf8.GetBytes(string.Join(newline, lines));
    }

    private static AnalyzedDocument FinishDocument(
        string text, string convertedRelative, string kind, string route,
        SortedSet<int> lineDrops, List<string> injections, List<(int Line, string Text)> replacements, string body, string relative, int bodyFirstLine,
        Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise,
        IReadOnlyList<DocusaurusMigrationEdit>? leadingEdits = null,
        IReadOnlyList<DocusaurusMigrationComponentChange>? componentChanges = null)
    {
        var exactLinkRemoved = ScanImports(text, lineDrops, raise);
        ScanRelativeImages(body, relative, bodyFirstLine, raise);
        var preRewrite = text;
        if (exactLinkRemoved)
            text = RewriteLinkToAttributes(text);
        var edits = new List<DocusaurusMigrationEdit>();
        if (leadingEdits is not null)
            edits.AddRange(leadingEdits);
        AddLinkRewriteEdits(edits, preRewrite, text, lineDrops, replacements);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None).ToList();
        foreach (var (line, replacement) in replacements)
        {
            lines[line - 1] = replacement;
            edits.Add(new(MigrationActionKind.ReplaceLines, line, line, replacement));
        }
        foreach (var drop in lineDrops.OrderByDescending(line => line))
        {
            lines.RemoveAt(drop - 1);
        }
        foreach (var drop in lineDrops)
            edits.Add(new(MigrationActionKind.ReplaceLines, drop, drop, ""));
        lines.InsertRange(1, injections);
        if (injections.Count > 0)
            edits.Add(new(MigrationActionKind.InsertAfter, 1, 1, string.Join("\n", injections)));
        return new(convertedRelative, StrictUtf8.GetBytes(string.Join(newline, lines)), kind,
            new(route, convertedRelative, kind), edits, componentChanges);
    }

    private static IEnumerable<string> BlogAuthors(
        LocatedYamlMapping mapping, string relative,
        Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        if (!mapping.TryGetValue("authors", out var value) || LocatedYamlValue.Unwrap(value) is not { } unwrapped)
            yield break;
        if (unwrapped is not IReadOnlyList<object?> list)
        {
            yield return unwrapped.ToString()!;
            yield break;
        }

        foreach (var item in list)
        {
            var content = LocatedYamlValue.Unwrap(item);
            if (content is IReadOnlyDictionary<string, object?>)
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"Blog entry '{relative}' uses an inline author object; map it to a profile ID.", mapping.GetValueLocation("authors").Line ?? 2,
                    null, "Replace the inline author with a registered profile ID."));
            else if (content?.ToString() is { Length: > 0 } author)
                yield return author;
        }
    }

    private enum TextScan { Clean, Unsupported }

    private static TextScan ScanText(byte[] bytes, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        if (!TryDecode(bytes, out var text))
            return TextScan.Clean;
        var worst = TextScan.Clean;
        foreach (Match match in ImportRegex().Matches(text))
        {
            var name = match.Groups["name"].Value;
            if (DocusaurusProfile.IsSupportedImport(name))
                continue;
            worst = TextScan.Unsupported;
            raise(DocusaurusMigrationVerdict.Unsupported, new(UnsupportedImport, SiteDiagnosticSeverity.Error,
                "Unsupported import requires an explicit replacement: " + name, LineOf(text, match.Index), null, null));
        }

        if (text.Contains("@docusaurus/plugin-", StringComparison.Ordinal) || text.Contains("@docusaurus/theme-", StringComparison.Ordinal))
        {
            worst = TextScan.Unsupported;
            raise(DocusaurusMigrationVerdict.Unsupported, new(UnsupportedPlugin, SiteDiagnosticSeverity.Error,
                "Docusaurus plugins and themes are not loaded by LithoSharp. Select a supported C# or Remark/Rehype extension.", 1, null, null));
        }

        return worst;
    }

    internal static string RewriteLinkToAttributes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
        var inFence = false;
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
            lines[index] = RewriteLinkToInLine(lines[index]);
        }

        return string.Join(newline, lines);
    }

    private static string RewriteLinkToInLine(string line)
    {
        var result = new StringBuilder(line.Length);
        var cursor = 0;
        while (true)
        {
            var open = line.IndexOf("<Link", cursor, StringComparison.Ordinal);
            if (open < 0
                || (open + 5 < line.Length && line[open + 5] is not (' ' or '\t' or '\r' or '\n' or '>' or '/')))
            {
                result.Append(line, cursor, line.Length - cursor);
                return result.ToString();
            }

            var end = -1;
            var quote = '\0';
            var depth = 0;
            for (var index = open + 5; index < line.Length; index++)
            {
                var ch = line[index];
                if (quote != '\0')
                {
                    if (ch == quote)
                        quote = '\0';
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (ch == '{')
                {
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                }
                else if (ch == '>' && depth <= 0)
                {
                    end = index;
                    break;
                }
            }

            if (end < 0)
            {
                result.Append(line, cursor, line.Length - cursor);
                return result.ToString();
            }

            result.Append(line, cursor, open - cursor);
            result.Append(RewriteTagToAttribute(line, open, end));
            cursor = end + 1;
        }
    }

    private static string RewriteTagToAttribute(string line, int open, int end)
    {
        var names = new List<(int Start, int Length, string Name)>();
        var index = open + 5;
        while (index < end)
        {
            while (index < end && char.IsWhiteSpace(line[index]))
                index++;
            if (index >= end || line[index] is '/' or '>')
                break;
            if (line[index] is '"' or '\'' or '{')
            {
                index = SkipAttributeValue(line, index, end);
                continue;
            }

            var start = index;
            while (index < end && (char.IsLetterOrDigit(line[index]) || line[index] is '-' or '_' or ':'))
                index++;
            if (index == start)
            {
                index++;
                continue;
            }

            var name = line[start..index];
            names.Add((start, index - start, name));
            var after = index;
            while (after < end && char.IsWhiteSpace(line[after]))
                after++;
            index = after < end && line[after] == '='
                ? SkipAttributeValue(line, after + 1, end)
                : after;
        }

        var to = names.FirstOrDefault(candidate => candidate.Name == "to");
        if (to.Name is null || names.Any(candidate => candidate.Name == "href"))
        {
            return line[open..(end + 1)];
        }

        return line[open..to.Start] + "href" + line[(to.Start + to.Length)..(end + 1)];
    }

    private static int SkipAttributeValue(string line, int index, int end)
    {
        while (index < end && char.IsWhiteSpace(line[index]))
            index++;
        if (index >= end)
            return end;
        if (line[index] is '"' or '\'')
        {
            var quote = line[index++];
            while (index < end && line[index] != quote)
                index++;
            return Math.Min(index + 1, end);
        }

        if (line[index] == '{')
        {
            var depth = 0;
            var quote = '\0';
            while (index < end)
            {
                var ch = line[index];
                if (quote != '\0')
                {
                    if (ch == quote)
                        quote = '\0';
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (ch == '{')
                {
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                        return index + 1;
                }

                index++;
            }

            return end;
        }

        while (index < end && !char.IsWhiteSpace(line[index]) && line[index] is not ('>' or '/'))
            index++;
        return index;
    }
}
