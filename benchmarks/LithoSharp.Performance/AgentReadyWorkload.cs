#if MAJOR_ACCEPTANCE_BENCHMARK
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LithoSharp.Performance;

internal static class AgentReadyWorkload
{
    public static async Task RunAsync(BenchmarkArguments arguments, string[] rawArguments)
    {
        const int count = 100;
        const int linksPerPage = 12;
        if (arguments.PageCount is not (null or count) || arguments.Scenario != "all")
            throw new ArgumentException("Agent Ready acceptance requires --size 100 --scenario all.");
        var output = Path.GetFullPath(arguments.OutputPath ?? ".local/performance/agent-ready.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var root = Path.Combine(Path.GetDirectoryName(output)!, "agent-ready-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var rows = new List<object>();
        string? sharedCorpusHash = null;
        foreach (var enabled in new[] { false, true })
        {
            var variantRoot = Path.Combine(root, enabled ? "on" : "off");
            var corpus = Path.Combine(variantRoot, "content");
            var siteOutput = Path.Combine(variantRoot, "site");
            Directory.CreateDirectory(corpus);
            var bodies = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var body = $"# Page {i:D5}\n\nDeterministic body {i:D5}.\n\n## Details\n\n"
                    + string.Join("\n", Enumerable.Range(1, linksPerPage).Select(offset =>
                        $"- [Page {(i + offset) % count:D5}](page-{(i + offset) % count:D5}.md#details)")) + "\n";
                var file = Path.Combine(corpus, $"page-{i:D5}.md");
                await File.WriteAllTextAsync(file, body, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(file, CorpusGenerator.BuildTimestamp.UtcDateTime);
                bodies.Add(body);
            }
            var corpusHash = Hash(string.Join("\n", bodies));
            if (sharedCorpusHash is not null && sharedCorpusHash != corpusHash)
                throw new InvalidOperationException("Off/on corpus differs.");
            sharedCorpusHash = corpusHash;
            var config = Path.Combine(variantRoot, "lithosharp.json");
            await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
            {
                site = new { title = "Agent Ready acceptance", baseUrl = "https://example.test/product/" },
                agentReady = enabled,
                outputDir = "site"
            }));
            Dictionary<string, string>? baseline = null;
            var compiler = new SiteBuild();
            foreach (var scenario in new[] { "cold", "warm-cache", "no-op", "single-page-change" })
            {
                if (scenario == "warm-cache")
                    compiler = new SiteBuild();
                if (scenario == "single-page-change")
                {
                    var changedFile = Path.Combine(corpus, "page-00000.md");
                    await File.AppendAllTextAsync(changedFile, "\nChanged acceptance body.\n");
                    File.SetLastWriteTimeUtc(changedFile, CorpusGenerator.BuildTimestamp.UtcDateTime);
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var allocated = GC.GetTotalAllocatedBytes(true);
                var timer = Stopwatch.StartNew();
                var result = await compiler.RunAsync(new(config), default);
                timer.Stop();
                var allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated;
                var artifacts = result.Files.ToDictionary(name => name,
                    name => BenchmarkIdentity.Hash(Path.Combine(siteOutput, name))!, StringComparer.Ordinal);
                var changed = artifacts.Where(item => baseline?.GetValueOrDefault(item.Key) != item.Value)
                    .Select(item => item.Key).ToArray();
                var unchanged = scenario is "warm-cache" or "no-op";
                if (unchanged != result.Cached || unchanged && (result.ParsedPages != 0 || changed.Length != 0))
                    throw new InvalidOperationException($"Unexpected disk cache state for {scenario}.");
                var html = changed.Count(name => name.StartsWith("page-", StringComparison.Ordinal) && name.EndsWith(".html", StringComparison.Ordinal));
                var markdown = changed.Count(name => name.EndsWith(".md", StringComparison.Ordinal));
                if (scenario == "single-page-change" && (html != 1 || markdown != (enabled ? 1 : 0)))
                    throw new InvalidOperationException("A one-page edit changed unrelated pages.");
                if (artifacts.Keys.Count(name => name.EndsWith(".md", StringComparison.Ordinal)) != (enabled ? count : 0))
                    throw new InvalidOperationException("Incorrect public Markdown mirror count.");
                foreach (var name in new[] { "llms.txt", "llms-full.txt", "llms-index.json" })
                    if (enabled != artifacts.ContainsKey(name))
                        throw new InvalidOperationException($"Unexpected publication status for {name}.");
                if (enabled)
                {
                    using var metadata = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(siteOutput, "llms-index.json")));
                    if (metadata.RootElement.GetArrayLength() != count)
                        throw new InvalidDataException("Incomplete public Markdown index.");
                    foreach (var entry in metadata.RootElement.EnumerateArray())
                    {
                        var filename = Path.GetFileName(new Uri(entry.GetProperty("url").GetString()!).AbsolutePath);
                        var bytes = new FileInfo(Path.Combine(siteOutput, filename)).Length;
                        if (entry.GetProperty("bytes").GetInt64() != bytes || entry.GetProperty("estimatedTokens").GetInt64() <= 0 ||
                            entry.GetProperty("headings").GetArrayLength() == 0)
                            throw new InvalidDataException($"Invalid mirror metadata for {filename}.");
                    }
                }
                rows.Add(new
                {
                    Enabled = enabled, Scenario = scenario, ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds,
                    AllocatedBytes = allocatedBytes, MarkdownParseCount = result.ParsedPages, result.Cached,
                    ChangedHtmlCount = html, ChangedMarkdownCount = markdown, ArtifactCount = artifacts.Count,
                    OutputBytes = result.Files.Sum(name => new FileInfo(Path.Combine(siteOutput, name)).Length),
                    ChangedArtifacts = changed, ArtifactSha256 = artifacts,
                    OutputSha256 = Hash(string.Join("\n", artifacts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + ":" + pair.Value)))
                });
                baseline = artifacts;
            }
        }
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
        {
            SchemaVersion = 2, Benchmark = "agent-ready-incremental-acceptance",
            Status = "completed", PageCount = count, LinksPerPage = linksPerPage, CorpusSha256 = sharedCorpusHash,
            BuildTimestamp = CorpusGenerator.BuildTimestamp, Workspace = root,
            Scope = "Eight stages in one process, disabled then enabled. Times include site discovery, parsing, quality checks and publication. Output digests and mirror metadata are validated after timing.",
            Identity = BenchmarkIdentity.Capture("agent-ready"), Environment = EnvironmentMetadata.Create(),
            Provenance = ProvenanceMetadata.Create(rawArguments, 0, 1, Path.Combine(root, "off", "content")), Workloads = rows
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"Wrote Agent Ready acceptance: {output}");
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
#endif
