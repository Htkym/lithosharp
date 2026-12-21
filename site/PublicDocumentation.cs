using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp;
using Syntamark;

internal static class PublicDocumentation
{
    private sealed record Source(string Locale, string Path, string Title, string Hash, string Collection, string Id, bool Historical)
    {
        internal string Route => $"{Collection}/{Locale}/{Id}/";
    }

    internal static IReadOnlyDictionary<string, string> Register(string siteRoot, string baseUrl, List<GuideSource> pages,
        Dictionary<string, byte[]> assets, CancellationToken cancellationToken)
    {
        var repository = Path.GetFullPath("..", siteRoot);
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(siteRoot, "documentation-inventory.json")));
        var prefix = new Uri(baseUrl).AbsolutePath;
        var aliases = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
            File.ReadAllBytes(Path.Combine(siteRoot, "anchor-aliases.json")))!;
        foreach (var locale in new[] { "en", "ja" })
        {
            var route = $"packages/{locale}/templates-lithosharp-projecttemplates/";
            var migration = locale == "ja" ? "# プロジェクトテンプレートの移行\n\n`lithosharp init` でサイトを作成できます。[移行手順](/ja/migration/)をご覧ください。"
                : "# Project template migration\n\nUse `lithosharp init` to create a site. See [the upgrade guide](/en/migration/).";
            pages.Add(new(route + "index.md", migration)
            {
                Language = locale, Route = route, AnchorAliases = aliases.GetValueOrDefault(route) ?? []
            });
        }
        var sources = inventory.RootElement.GetProperty("entries").EnumerateArray().SelectMany(entry => new[] { "en", "ja" }.Select(locale =>
        {
            var source = entry.GetProperty("source").GetProperty(locale);
            return new Source(locale, source.GetProperty("path").GetString()!, source.GetProperty("title").GetString()!,
                source.GetProperty("sha256").GetString()!, entry.GetProperty("collection").GetString()!,
                entry.GetProperty("id").GetString()!, entry.GetProperty("historical").GetBoolean());
        })).ToArray();
        var routes = sources.ToDictionary(source => source.Path, source => prefix + source.Route, StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(source.Path, repository);
            var bytes = File.ReadAllBytes(path);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != source.Hash)
                throw new InvalidDataException("Public documentation changed after its inventory/review: " + source.Path);
            var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            text = ProjectLanguageLinks(text, source, sources, repository);
            if (source.Historical)
            {
                var version = WebsiteVersion.Document;
                var note = source.Locale == "ja"
                    ? $"これは旧版向けの手順です。LithoSharp {version} を使う場合は、[{version} への移行手順](migration-{version}.ja.md)をご覧ください。"
                    : $"This guide covers an earlier release. For LithoSharp {version}, see [the current upgrade guide](migration-{version}.md).";
                text = text.Insert(text.IndexOf('\n'), "\n\n" + note);
            }
            var analysis = MarkdownParser.Analyze(text, MarkdownAnalysisParts.Links, "website-reference", source.Path, source.Hash);
            if (analysis.Status != MarkdownParseStatus.Complete || analysis.Links is null
                || analysis.GetAvailability(MarkdownAnalysisParts.Links) != MarkdownAnalysisAvailability.Complete)
                throw new InvalidDataException("Canonical documentation links are unavailable: " + source.Path);
            var replacements = new Dictionary<(int Start, int Length), string>();
            foreach (var link in analysis.Links)
            {
                if (link.Target is not { } target || link.TargetRawSpan is not { } span || target.StartsWith('#'))
                    continue;
                const string repositoryUrl = "https://github.com/Htkym/lithosharp/blob/main/";
                var fromRepositoryUrl = target.StartsWith(repositoryUrl, StringComparison.Ordinal);
                if (target.Contains("://", StringComparison.Ordinal) && !fromRepositoryUrl)
                    continue;
                var hash = target.IndexOfAny(['?', '#']);
                var local = hash < 0 ? target : target[..hash];
                var fragment = hash < 0 ? "" : target[hash..];
                var physical = fromRepositoryUrl ? Path.GetFullPath(Uri.UnescapeDataString(local[repositoryUrl.Length..]), repository)
                    : Path.GetFullPath(Uri.UnescapeDataString(local), Path.GetDirectoryName(path)!);
                var relative = Path.GetRelativePath(repository, physical).Replace('\\', '/');
                if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal))
                    throw new InvalidDataException("Documentation link leaves the repository: " + target);
                if (!File.Exists(physical) && !Directory.Exists(physical))
                    throw new InvalidDataException("Documentation link has no source target: " + source.Path + " -> " + target);
                string url;
                if (routes.TryGetValue(relative, out var route))
                    url = route + fragment;
                else if (link.Image && File.Exists(physical))
                {
                    var image = File.ReadAllBytes(physical);
                    var digest = Convert.ToHexStringLower(SHA256.HashData(image));
                    var output = "reference-assets/" + digest + Path.GetExtension(physical).ToLowerInvariant();
                    assets.TryAdd(output, image);
                    url = prefix + output + fragment;
                }
                else
                    url = (Directory.Exists(physical) ? "https://github.com/Htkym/lithosharp/tree/main/" : repositoryUrl)
                        + string.Join('/', relative.Split('/').Select(Uri.EscapeDataString)) + fragment;
                if (replacements.TryGetValue((span.Start, span.Length), out var previous) && previous != url)
                    throw new InvalidDataException("Ambiguous parsed documentation link: " + source.Path);
                replacements[(span.Start, span.Length)] = url;
            }
            foreach (var replacement in replacements.OrderByDescending(pair => pair.Key.Start))
                text = text.Remove(replacement.Key.Start, replacement.Key.Length).Insert(replacement.Key.Start, replacement.Value);
            pages.Add(new GuideSource(source.Path, text)
            {
                Title = source.Title, Route = source.Route, Language = source.Locale, AnchorAliases = aliases.GetValueOrDefault(source.Route) ?? []
            });
        }
        return sources.Where(source => source.Historical)
            .ToDictionary(source => source.Route, source => "history/" + source.Locale, StringComparer.Ordinal);
    }

    private static string ProjectLanguageLinks(string text, Source source, IReadOnlyList<Source> sources, string repository)
    {
        var peers = sources.Where(candidate => candidate.Collection == source.Collection && candidate.Id == source.Id)
            .ToDictionary(candidate => candidate.Locale, candidate => candidate.Path.Replace('\\', '/'), StringComparer.Ordinal);
        var pattern = new System.Text.RegularExpressions.Regex(@"(?m)^ {0,3}(?:\[English\]\((?<en>[^)\r\n]+)\)(?:[ \t]*\|[ \t]*\[日本語\]\((?<ja>[^)\r\n]+)\))?|\[日本語\]\((?<ja>[^)\r\n]+)\))[ \t]*\r?\n");
        return pattern.Replace(text, match =>
        {
            if (text.AsSpan(0, match.Index).Contains("```", StringComparison.Ordinal)
                || text.AsSpan(0, match.Index).Contains("~~~", StringComparison.Ordinal)) return match.Value;
            foreach (var locale in new[] { "en", "ja" })
            {
                if (!match.Groups[locale].Success) continue;
                var target = match.Groups[locale].Value;
                const string prefix = "https://github.com/Htkym/lithosharp/blob/main/";
                if (target.Contains("://", StringComparison.Ordinal) && !target.StartsWith(prefix, StringComparison.Ordinal)) return match.Value;
                var physical = target.StartsWith(prefix, StringComparison.Ordinal)
                    ? Path.GetFullPath(Uri.UnescapeDataString(target[prefix.Length..]), repository)
                    : Path.GetFullPath(Uri.UnescapeDataString(target), Path.GetDirectoryName(Path.GetFullPath(source.Path, repository))!);
                var relative = Path.GetRelativePath(repository, physical).Replace('\\', '/');
                if (!peers.TryGetValue(locale, out var expected) || !string.Equals(relative, expected, StringComparison.OrdinalIgnoreCase)) return match.Value;
            }
            return "";
        });
    }
}
