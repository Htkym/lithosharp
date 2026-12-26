using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.Quality;

namespace LithoSharp.Tool;

internal static class TranslationCommand
{
    private sealed record Pair(string SourcePath, string TranslationPath, string SourceSha256,
        string? TranslationSha256, string State, bool SourceOnlyChanged);

    internal static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        const string usage = "Usage: lithosharp translation <status|verify|record> [project-or-dir] [--source-locale en] [--target-locale ja] [--ledger path] [--strict] [--format text|json|sarif]";
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(usage);
            return 0;
        }
        if (args.Length == 0 || args[0] is not ("status" or "verify" or "record"))
            throw new CliUsageException(usage);
        var command = args[0];
        string? input = null;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (input is null && !key.StartsWith('-') && !string.IsNullOrWhiteSpace(key))
                input = key;
            else if (key == "--strict" && options.TryAdd(key, ""))
                continue;
            else if (key is not ("--source-locale" or "--target-locale" or "--ledger" or "--format")
                || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(key, args[i]))
                throw new CliUsageException(usage);
        }
        var format = options.GetValueOrDefault("--format", "text");
        var strict = options.ContainsKey("--strict");
        var sourceLocale = options.GetValueOrDefault("--source-locale", "en");
        var targetLocale = options.GetValueOrDefault("--target-locale", "ja");
        if (format is not ("text" or "json" or "sarif") || sourceLocale.Equals(targetLocale, StringComparison.OrdinalIgnoreCase))
            throw new CliUsageException(usage);
        foreach (var locale in new[] { sourceLocale, targetLocale })
        {
            if (locale.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new CliUsageException($"Invalid locale '{locale}'.");
            _ = CultureInfo.GetCultureInfo(locale);
        }

        var path = Path.GetFullPath(input ?? ".");
        var directory = Directory.Exists(path);
        var root = directory ? path : Path.GetDirectoryName(path)!;
        var config = directory ? Path.Combine(root, "lithosharp.json") : path;
        var content = root;
        var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!directory || File.Exists(config))
        {
            if (!File.Exists(config) || !config.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new CliUsageException($"Expected a project JSON file or directory: {path}");
            GeneratedSiteInspector.EnsureSafeAncestors(config);
            var project = JsonSerializer.Deserialize(await File.ReadAllTextAsync(config, token), SiteJson.Default.DocsSite)
                ?? throw new InvalidDataException($"Expected a site configuration: {config}");
            project.Validate();
            content = Path.GetFullPath(project.ContentDir, root);
            if (!AtomicPublisher.Contains(root, content) || !Directory.Exists(content))
                throw new CliUsageException($"Expected a content directory within '{root}': {content}");
            foreach (var locale in project.Locales)
            {
                var prefix = locale.Prefix.Trim('/');
                prefixes.Add(locale.Code, prefix.Length == 0 ? "" : prefix + "/");
            }
            if (prefixes.Count != 0 && (!prefixes.ContainsKey(sourceLocale) || !prefixes.ContainsKey(targetLocale)))
                throw new CliUsageException("Both requested locales must be present in the project.");
        }

        var ledger = options.TryGetValue("--ledger", out var ledgerPath)
            ? Path.GetFullPath(ledgerPath) : Path.Combine(root, ".lithosharp", "translation-reviews.json");
        GeneratedSiteInspector.EnsureSafeAncestors(ledger);
        var recorded = File.Exists(ledger)
            ? JsonSerializer.Deserialize<DocumentTranslationReview[]>(await File.ReadAllTextAsync(ledger, token), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException($"Invalid translation review ledger: {ledger}")
            : [];
        var reviews = recorded.ToDictionary(review => review.Translation.Key);
        var files = DocumentCommand.MarkdownFiles(content, token).ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
        var diagnostics = new List<SiteDiagnostic>();
        var pairs = new List<Pair>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var sourcePrefix = prefixes.GetValueOrDefault(sourceLocale, "");
        var targetPrefix = prefixes.GetValueOrDefault(targetLocale, "");
        var targetSuffix = "." + targetLocale + ".md";
        foreach (var (sourcePath, file) in files)
        {
            token.ThrowIfCancellationRequested();
            string targetPath;
            if (prefixes.Count != 0)
            {
                if (!sourcePath.StartsWith(sourcePrefix, StringComparison.Ordinal)
                    || prefixes.Values.Any(p => p.Length > sourcePrefix.Length && sourcePath.StartsWith(p, StringComparison.Ordinal)))
                    continue;
                targetPath = targetPrefix + sourcePath[sourcePrefix.Length..];
            }
            else
            {
                if (sourcePath.EndsWith(targetSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var stem = sourcePath[..^3];
                if (stem.EndsWith("." + sourceLocale, StringComparison.OrdinalIgnoreCase))
                    stem = stem[..^(sourceLocale.Length + 1)];
                targetPath = stem + targetSuffix;
            }
            if (!targets.Add(targetPath))
                throw new CliUsageException($"More than one source maps to '{targetPath}'.");
            var targetKey = new DocumentKey("docs", "current", targetLocale, targetPath);
            var source = await ReadAsync(file, new("docs", "current", sourceLocale, sourcePath));
            var target = files.TryGetValue(targetPath, out var other) ? await ReadAsync(other, targetKey) : default;
            if (command == "record" && target.Revision is not null)
                reviews[targetKey] = new(source.Revision, target.Revision);
            var check = DocumentTranslationReviewResult.InspectPair(source.Revision.Key, targetKey, source.Revision,
                target.Revision, reviews.GetValueOrDefault(targetKey), true);
            if (command != "record" || target.Revision is null)
                diagnostics.AddRange(check.Verify(source.Page, target.Page, targetPath, strict));
            pairs.Add(new(sourcePath, targetPath, source.Revision.ContentHash, target.Revision?.ContentHash,
                check.State.ToString(), check.SourceOnlyChanged));
        }
        if (pairs.Count == 0)
            throw new CliUsageException($"No source Markdown files found for {sourceLocale} in '{content}'.");
        var failed = command != "status" && diagnostics.Any(d => d.Severity == SiteDiagnosticSeverity.Error);
        if (command == "record" && !failed)
        {
            if (files.Values.Any(file => file.FullPath.Equals(ledger, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                throw new CliUsageException("The review ledger must be separate from Markdown sources.");
            await DocumentCommand.SaveAsync(ledger, reviews.Values.OrderBy(r => r.Translation.Key.ToString(), StringComparer.Ordinal), token);
        }

        var report = new SiteQualityReport(diagnostics);
        var summary = new { command, sourceLocale, targetLocale, ledger, strict, pairs };
        if (format == "json")
        {
            var envelope = SiteCommands.Envelope(!failed, failed ? 1 : 0, diagnostics);
            envelope["translation"] = JsonSerializer.SerializeToNode(summary, JsonSerializerOptions.Web);
            Console.WriteLine(envelope.ToJsonString());
        }
        else if (format == "sarif")
        {
            var sarif = JsonNode.Parse(report.Format(SiteDiagnosticFormat.Sarif))!;
            sarif["runs"]![0]!["properties"] = new JsonObject { ["translation"] = JsonSerializer.SerializeToNode(summary, JsonSerializerOptions.Web) };
            Console.WriteLine(sarif.ToJsonString());
        }
        else
        {
            foreach (var pair in pairs)
                Console.WriteLine($"{pair.State} {pair.SourcePath} -> {pair.TranslationPath}");
            if (diagnostics.Count > 0)
                Console.WriteLine(report.Format(SiteDiagnosticFormat.Text));
        }
        return failed ? 1 : 0;

        async Task<(DocumentRevision Revision, GuidePage Page)> ReadAsync(ContentFile file, DocumentKey key)
        {
            var bytes = await ContentPath.ReadAllBytesAsync(content, file.FullPath, token);
            return (new DocumentRevision(key, file.RelativePath, AtomicPublisher.Hash(bytes)),
                ContentLoader.Load(file.RelativePath, new UTF8Encoding(false, true).GetString(bytes), token, includeDrafts: true)!);
        }
    }
}
