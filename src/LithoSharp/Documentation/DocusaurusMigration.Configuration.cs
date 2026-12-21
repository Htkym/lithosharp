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
    private static List<string> ReadVersions(byte[] bytes, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Array
                || json.RootElement.EnumerateArray().Any(element => element.ValueKind != JsonValueKind.String))
                throw new JsonException("versions.json must be an array of version strings.");
            return json.RootElement.EnumerateArray().Select(element => element.GetString()!).ToList();
        }
        catch (JsonException exception)
        {
            raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                $"versions.json is not readable: {exception.Message}", 1, null, null));
            return [];
        }
    }

    private static string? SidebarVersion(string fileName)
    {
        const string prefix = "version-";
        const string suffix = "-sidebars.json";
        return fileName.StartsWith(prefix, StringComparison.Ordinal) && fileName.EndsWith(suffix, StringComparison.Ordinal)
            && fileName.Length > prefix.Length + suffix.Length
            ? fileName[prefix.Length..^suffix.Length] : null;
    }

    private static IReadOnlyList<DocusaurusMigrationAuthor> ReadAuthors(byte[] bytes, string relative, Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise)
    {
        if (!TryDecode(bytes, out var text))
        {
            raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                $"Authors file '{relative}' is not UTF-8 text.", 1, null, null));
            return [];
        }

        var parsed = MarkdownContentCollectionLoader<DocumentFrontMatter>.ParseYaml(text, relative, 1, CancellationToken.None);
        if (!parsed.IsSuccess || parsed.Value is not LocatedYamlMapping mapping)
        {
            raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                $"Authors file '{relative}' is not a YAML mapping.", 1, null, null));
            return [];
        }

        return mapping.Select(pair => new DocusaurusMigrationAuthor(pair.Key,
            LocatedYamlValue.Unwrap(pair.Value) is IReadOnlyDictionary<string, object?> nested
                && nested.TryGetValue("name", out var name) && LocatedYamlValue.Unwrap(name)?.ToString() is { Length: > 0 } text ? text : pair.Key)).ToArray();
    }

    private static bool IsJson(byte[] bytes)
    {
        try
        {
            using var _ = JsonDocument.Parse(bytes);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsStructured(byte[] bytes, string extension)
    {
        if (extension == ".json")
            return IsJson(bytes);
        if (!TryDecode(bytes, out var text))
            return false;
        return MarkdownContentCollectionLoader<DocumentFrontMatter>.ParseYaml(text, "category", 1, CancellationToken.None).IsSuccess;
    }

    private static string? Scalar(LocatedYamlMapping mapping, string key) =>
        mapping.TryGetValue(key, out var value) ? LocatedYamlValue.Unwrap(value)?.ToString() : null;

    private static string DeriveTitle(string text, string[] scope)
    {
        foreach (var line in BlankNonExecutable(text, blankDirectives: false).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length < 2 || trimmed[0] != '#')
                continue;
            var level = 0;
            while (level < trimmed.Length && level < 6 && trimmed[level] == '#')
                level++;
            if (level < trimmed.Length && trimmed[level] is ' ' or '\t')
            {
                var title = trimmed[level..].Trim().TrimEnd('#').Trim();
                if (title.Length > 0)
                    return title;
            }
        }

        var stem = Path.GetFileNameWithoutExtension(scope[^1]);
        return stem is "README" or "index" && scope.Length > 1 ? scope[^2] : stem;
    }

    private static string YamlQuote(string value)
    {
        if (value.Length > 0 && value.All(static ch => ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')
                or ' ' or '_' or '-' or '.' or '/')
            && !value.Contains(": ", StringComparison.Ordinal) && !value.Contains(" #", StringComparison.Ordinal))
            return value;
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static bool TryDecode(byte[] bytes, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, Math.Min(index, text.Length)).Count('\n') + 1;

    private static IEnumerable<string> Enumerate(string source, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(source, "*", options)
            .Where(file => !Path.GetRelativePath(source, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment is "node_modules" or ".git" or "bin" or "obj"))
            .OrderBy(file => Path.GetRelativePath(source, file).Replace('\\', '/') is "blog/authors.yml" or "blog/authors.yaml" or "versions.json" ? 0 : 1)
            .ThenBy(file => file, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool Within(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
