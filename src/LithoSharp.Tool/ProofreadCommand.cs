using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Internal;
using LithoSharp.Proofreading;
using LithoSharp.Quality;
using Syntamark;

namespace LithoSharp.Tool;

internal static class ProofreadCommand
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        const string usage = "Usage: lithosharp proofread <markdown-file-or-dir> [--git-diff base-ref] --python <executable> --yomiyasu <lint-script> [--profile id] [--protect identifier] [--format text|json|sarif] [--preview segment:start:length --replacement text]";
        if (args is ["-h"] or ["--help"])
        {
            Console.WriteLine(usage);
            return 0;
        }
        string? input = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var identifiers = new SortedSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var key = args[index];
            if (input is null && !key.StartsWith('-') && !string.IsNullOrWhiteSpace(key))
            {
                input = key;
                continue;
            }
            if (key is not ("--python" or "--yomiyasu" or "--profile" or "--protect" or "--format" or "--preview" or "--replacement" or "--git-diff")
                || ++index >= args.Length || (key != "--replacement" && string.IsNullOrWhiteSpace(args[index])))
                throw new CliUsageException(usage);
            if (key == "--protect")
                identifiers.Add(args[index]);
            else if (!values.TryAdd(key, args[index]))
                throw new CliUsageException(usage);
        }
        var format = values.GetValueOrDefault("--format", "text");
        var baseRef = values.GetValueOrDefault("--git-diff");
        if (!values.TryGetValue("--python", out var executable) || !values.TryGetValue("--yomiyasu", out var script)
            || values.ContainsKey("--preview") != values.ContainsKey("--replacement")
            || (input is null && baseRef is null) || format is not ("text" or "json" or "sarif"))
            throw new CliUsageException(usage);

        var path = Path.GetFullPath(input ?? ".");
        var directory = Directory.Exists(path);
        if (!directory && !File.Exists(path))
            throw new CliUsageException($"Expected a Markdown file or directory: {path}");
        if ((directory || baseRef is not null) && values.ContainsKey("--preview"))
            throw new CliUsageException("Use --preview with one Markdown file.");
        var root = directory ? path : Path.GetDirectoryName(path)!;
        var files = baseRef is not null ? await ChangedFilesAsync(root, baseRef, cancellationToken)
            : directory ? DocumentCommand.MarkdownFiles(root, cancellationToken).Select(file => file.FullPath).ToArray() : [path];
        if (!directory && baseRef is not null)
            files = files.Where(file => file.Equals(path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToArray();

        var cachePath = Path.Combine(root, ".lithosharp", "proofread-cache.json");
        GeneratedSiteInspector.EnsureSafeAncestors(cachePath);
        var cache = new Dictionary<string, string>();
        if (File.Exists(cachePath))
        {
            try
            {
                cache = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(cachePath, cancellationToken)) ?? [];
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot read proofreading cache: {ex.Message}");
            }
        }
        var scriptHash = File.Exists(script) ? BuildInputFingerprint.FromFile(script) : null;
        var profile = values.GetValueOrDefault("--profile", MarkdownOptions.DocumentationProfile);
        var results = new ProofreadingResult[files.Length];
        var cacheHits = new bool[files.Length];
        var checks = new ConcurrentDictionary<string, Lazy<Task<ProofreadingResult>>>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Length),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 8 }, async (index, token) =>
        {
            var selection = await SelectAsync(root, files[index], profile, identifiers, token);
            if (scriptHash is null || !selection.HasSyntax || selection.Segments.Count == 0)
            {
                results[index] = await YomiyasuProofreader.CheckAsync(selection, executable, script, token);
                return;
            }
            var key = AtomicPublisher.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                FileSha256 = selection.Source.Version,
                YomiyasuScriptSha256 = scriptHash,
                selection.ProfileId,
                selection.ParserVersion,
                ProtectedTerms = identifiers
            }));
            if (cache.TryGetValue(key, out var report) && !string.IsNullOrWhiteSpace(report))
            {
                try
                {
                    results[index] = YomiyasuProofreader.ReadReport(selection, report, token);
                    cacheHits[index] = true;
                    return;
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException
                    or KeyNotFoundException or FormatException or ArgumentException)
                { }
            }
            var check = await checks.GetOrAdd(key, _ => new(() => YomiyasuProofreader.CheckAsync(selection, executable, script, token))).Value;
            results[index] = ReferenceEquals(check.Selection, selection) ? check : YomiyasuProofreader.ReadReport(selection, check.ReportJson!, token);
        });
        if (!checks.IsEmpty)
        {
            foreach (var (key, check) in checks)
                cache[key] = (await check.Value).ReportJson!;
            try
            {
                await DocumentCommand.SaveAsync(cachePath, cache, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot save proofreading cache: {ex.Message}");
            }
        }

        var findings = results.SelectMany(result => result.Findings).ToArray();
        var diagnostics = findings.Select(finding => finding.Diagnostic).ToArray();
        var success = results.All(result => result.State == "Complete");
        if (directory || baseRef is not null)
        {
            if (format == "sarif")
                Console.WriteLine(YomiyasuProofreader.ToSarif(findings));
            else if (format == "json")
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    success,
                    exitCode = success ? 0 : 1,
                    files = results.Select((item, i) => new
                    {
                        item.Selection.Source.SourceId,
                        sourceHash = item.Selection.Source.TextHash,
                        item.Selection.ProfileId,
                        item.State,
                        item.WasRun,
                        item.ToolVersion,
                        selectedSegments = item.Selection.Segments.Count,
                        cacheHit = cacheHits[i]
                    }),
                    diagnostics
                }, JsonSerializerOptions.Web));
            else
            {
                foreach (var item in results)
                    Console.WriteLine($"{item.State} {item.Selection.Source.SourceId} ({item.Findings.Count} findings)");
                if (diagnostics.Length > 0)
                    Console.WriteLine(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Text));
            }
            return success ? 0 : 1;
        }

        var result = results[0];
        var selection = result.Selection;
        var source = selection.Source;
        ProofreadingEditPreview? preview = null;
        if (values.TryGetValue("--preview", out var range))
        {
            var parts = range.Split(':');
            if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var segment)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                throw new CliUsageException("The preview uses a zero-based segment, code-point start and code-point length.");
            preview = selection.PreviewReplacement(segment, start, length, values["--replacement"]);
        }
        if (format == "sarif")
            Console.WriteLine(YomiyasuProofreader.ToSarif(findings));
        else if (format == "json")
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                sourceId = source.SourceId,
                version = source.Version,
                sourceHash = source.TextHash,
                selection.ProfileId,
                selection.ParserVersion,
                parserStatus = selection.ParseStatus.ToString(),
                selection.HasSyntax,
                selection.IsComplete,
                result.State,
                result.WasRun,
                result.ToolVersion,
                cacheHit = cacheHits[0],
                selectedSegments = selection.Segments.Count,
                segments = selection.Segments.Select((segment, index) => new { index, segment.Kind, segment.Text }),
                exclusions = selection.Exclusions,
                diagnostics,
                preview = preview is null ? null : new
                {
                    preview.OriginalText,
                    preview.Replacement,
                    preview.CanApply,
                    preview.MappingPrecision,
                    preview.Reason,
                    fragments = preview.Fragments.Select(fragment => new
                    {
                        sourceId = fragment.Source.SourceId,
                        version = fragment.Source.Version,
                        hash = fragment.Source.TextHash,
                        fragment.Span
                    }),
                },
            }, JsonSerializerOptions.Web));
        else
        {
            Console.WriteLine($"Proofreading: {result.State}; selected segments: {selection.Segments.Count}; findings: {diagnostics.Length}.");
            Console.WriteLine(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Text));
            if (preview is not null)
            {
                Console.WriteLine($"Replacement preview (applicable: {preview.CanApply}, precision: {preview.MappingPrecision}):");
                Console.WriteLine(preview.OriginalText + " -> " + preview.Replacement);
                if (preview.Reason is not null)
                    Console.WriteLine(preview.Reason);
            }
        }
        return result.State == "Complete" ? 0 : 1;
    }

    private static async Task<ProofreadingSelection> SelectAsync(string root, string path, string profile,
        IEnumerable<string> identifiers, CancellationToken token)
    {
        using var input = BuildInputFingerprint.OpenVerifiedContainedRead(root, path, asynchronous: true);
        if (input.Length > 4 * 1024 * 1024)
            throw new CliUsageException("Proofreading input exceeds the supported 4 MiB byte limit.");
        var raw = new byte[(int)input.Length];
        await input.ReadExactlyAsync(raw, token);
        if (input.ReadByte() != -1)
            throw new IOException("The proofreading input changed while it was captured.");
        var source = new SourceSnapshot(path, AtomicPublisher.Hash(raw), new UTF8Encoding(false, true).GetString(raw));
        return MarkdownProofreading.Select(source, profile, identifiers, token);
    }

    private static async Task<string[]> ChangedFilesAsync(string root, string baseRef, CancellationToken token)
    {
        if (baseRef.StartsWith('-'))
            throw new CliUsageException("Provide a Git base revision after --git-diff.");
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            ArgumentList = { "diff", "--no-ext-diff", "--no-textconv", "--relative", "--name-only", "-z",
                "--diff-filter=ACMRT", "--end-of-options", baseRef, "--", "." },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, true),
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ChildProcess.Configure(start);
        using var process = Process.Start(start) ?? throw new IOException("Could not start Git.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await ChildProcess.WaitForExitOrKillTreeAsync(process, token);
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0)
            throw new CliUsageException($"git diff failed for '{baseRef}': {(await error).Trim()}");
        return (await output).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(name => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .Select(name => Path.GetFullPath(name, root)).Order(StringComparer.Ordinal).ToArray();
    }
}
