using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LithoSharp.Performance;

internal static class SiteWorkload
{
    private sealed record Sample(string Name, double ElapsedMilliseconds, long AllocatedBytes,
        long StartWorkingSetBytes, long EndWorkingSetBytes, long PeakWorkingSetBytes,
        int GeneratedNodeCount, int InvalidatedNodeCount, int ArtifactCount, bool Cached);

    internal static async Task RunAsync(BenchmarkArguments arguments, string[] command, int count, string output)
    {
        var root = Path.GetDirectoryName(output)!;
        var corpusName = $"corpus-{count}";
        var siteName = $"site-{count}";
        var corpus = Path.Combine(root, corpusName);
        var site = Path.Combine(root, siteName);
        var typed = arguments.Profile == "typed-docs-quality";
        var config = Path.Combine(root, $"site-{count}.json");
        if (Directory.Exists(corpus) || Directory.Exists(site) || File.Exists(config))
            throw new IOException("Use a new benchmark output directory.");
        CorpusGenerator.Generate(corpus, count);
        var provenance = ProvenanceMetadata.Create(command, 0, 1, corpus);
        var compiler = new SiteBuild();
        var footer = "";
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        using var process = Process.GetCurrentProcess();
        WriteConfig();
        var clean = await Measure("clean");
        var workloads = new List<Sample>();
        if (arguments.Scenario is "all" or "clean")
            workloads.Add(clean);
        foreach (var name in new[] { "warm-cache", "no-op", "single-page-change", "layout-change" })
        {
            if (arguments.Scenario != "all" && arguments.Scenario != name)
                continue;
            switch (name)
            {
                case "warm-cache":
                    compiler = new SiteBuild();
                    break;
                case "single-page-change":
                    await File.AppendAllTextAsync(Path.Combine(corpus, "section-000", "page-00001.md"),
                        Environment.NewLine + "Changed for the single-page workload.", Encoding.UTF8);
                    break;
                case "layout-change":
                    footer = "Updated footer";
                    WriteConfig();
                    break;
            }
            workloads.Add(await Measure(name));
        }

        var result = new
        {
            SchemaVersion = 6,
            Benchmark = typed ? arguments.Profile : "site-generation-workloads",
            Status = "completed",
            arguments.Smoke,
            arguments.Scenario,
            Profile = new { Template = typed ? "Docs" : "Blog", Quality = "Build verification enabled", Typed = typed },
            Prepare = new
            {
                clean.ElapsedMilliseconds,
                CacheHitCount = 0,
                CacheMissCount = clean.GeneratedNodeCount,
                GeneratedFileCount = clean.ArtifactCount
            },
            Corpus = new { PageCount = count, RootDirectory = corpus, CorpusGenerator.BuildTimestamp },
            Measurement = new
            {
                CleanBuildElapsedMilliseconds = clean.ElapsedMilliseconds,
                clean.AllocatedBytes,
                GenerationStartWorkingSetBytes = clean.StartWorkingSetBytes,
                GenerationEndWorkingSetBytes = clean.EndWorkingSetBytes,
                GenerationPeakWorkingSetBytes = clean.PeakWorkingSetBytes,
                WorkingSetSamplingIntervalMilliseconds = 10,
                GeneratedFileCount = clean.ArtifactCount
            },
            Workloads = workloads,
            Environment = EnvironmentMetadata.Create(),
            Provenance = provenance,
            Identity = BenchmarkIdentity.Capture(arguments.Profile),
            Scope = MeasurementScope.SiteDefault
        };
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"Wrote {arguments.Profile} benchmark result to {output}");

        void WriteConfig()
        {
            if (typed)
                return;
            var settings = new
            {
                site = new { title = "LithoSharp Performance Corpus", baseUrl = "https://example.test/", language = "en", timeZone = "UTC" },
                contentDir = corpusName,
                outputDir = siteName,
                blog = true,
                footer
            };
            File.WriteAllText(config, JsonSerializer.Serialize(settings));
        }

        DocsSite LoadTypedSite() => new()
        {
            Site = new() { Title = "Typed Docs benchmark", BaseUrl = "https://example.test/", Language = "en", TimeZone = "UTC" },
            ContentDir = corpusName,
            OutputDir = siteName,
            Footer = footer,
            Pages = Directory.EnumerateFiles(corpus, "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(path => new GuideSource(Path.GetRelativePath(corpus, path).Replace('\\', '/'), File.ReadAllText(path)))
                .ToArray()
        };

        async Task<Sample> Measure(string name)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            process.Refresh();
            var start = process.WorkingSet64;
            using var monitor = new WorkingSetMonitor(process, TimeSpan.FromMilliseconds(10));
            monitor.Start();
            var allocated = GC.GetTotalAllocatedBytes(true);
            var watch = Stopwatch.StartNew();
            var built = await compiler.RunAsync(new(config, Definition: typed ? LoadTypedSite() : null), default);
            watch.Stop();
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            process.Refresh();
            var end = process.WorkingSet64;
            await monitor.StopAsync();

            var files = Directory.EnumerateFiles(site, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(site, p).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
            if (files.Count != built.Files.Length || !files.SetEquals(built.Files) || !files.Contains("404.html") ||
                files.Any(path => path.Split('/').Any(part => part.StartsWith('.'))))
                throw new InvalidOperationException("Generated files differ from the reported public outputs.");
            var current = files.Where(path => path.StartsWith("section-", StringComparison.Ordinal) &&
                    path.EndsWith(".html", StringComparison.Ordinal))
                .ToDictionary(path => path, path => BenchmarkIdentity.Hash(Path.Combine(site, path))!, StringComparer.Ordinal);
            var changed = previous.Count == 0 ? 0 : current.Count(p => previous.GetValueOrDefault(p.Key) != p.Value);
            if (current.Count != count || changed != (name switch { "single-page-change" => 1, "layout-change" => count, _ => 0 }))
                throw new InvalidOperationException($"{name} generated {current.Count} pages and changed {changed} pages.");
            if (built.Cached != (!typed && name is "warm-cache" or "no-op"))
                throw new InvalidOperationException($"Unexpected disk cache status for {name}: {built.Cached}.");
            previous = current;
            return new(name, watch.Elapsed.TotalMilliseconds, allocated, start, end,
                Math.Max(Math.Max(start, end), monitor.PeakWorkingSetBytes), built.ParsedPages, changed, files.Count, built.Cached);
        }
    }
}

internal static class CorpusGenerator
{
    public static readonly DateTimeOffset BuildTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstPostDate = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static void Generate(string directory, int pageCount)
    {
        Directory.CreateDirectory(directory);
        for (var index = 1; index <= pageCount; index++)
        {
            var relativeDirectory = Path.Combine(directory, $"section-{(index - 1) / 100:D3}");
            Directory.CreateDirectory(relativeDirectory);
            var path = Path.Combine(relativeDirectory, $"page-{index:D5}.md");
            var date = FirstPostDate.AddDays(index - 1);
            var content = $"""
                ---
                title: "Benchmark page {index:D5}"
                date: {date:yyyy-MM-ddTHH:mm:ssZ}
                summary: "Deterministic benchmark page {index:D5}."
                tags:
                  - benchmark
                  - section-{(index - 1) / 100:D3}
                ---

                # Benchmark page {index:D5}

                This is deterministic Markdown content for page {index:D5}.

                - Stable list item A
                - Stable list item B
                """;
            File.WriteAllText(path, content, Encoding.UTF8);
        }
    }
}
