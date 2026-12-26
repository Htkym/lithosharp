using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LithoSharp.Performance;

internal static class SiteWorkload
{
    private sealed record Sample(string Name, double ElapsedMilliseconds, long AllocatedBytes,
        long StartWorkingSetBytes, long EndWorkingSetBytes, long PeakWorkingSetBytes,
        int GeneratedNodeCount, int InvalidatedNodeCount, int ArtifactCount, bool Cached,
        int SearchChunkCount, int SearchSectionChunkCount, string OutputSha256);

    internal static async Task RunAsync(BenchmarkArguments arguments, string[] command, int count, string output)
    {
        var root = Path.GetDirectoryName(output)!;
        var corpusName = $"corpus-{count}";
        var siteName = $"site-{count}";
        var corpus = Path.Combine(root, corpusName);
        var site = Path.Combine(root, siteName);
        var typed = arguments.Profile == "typed-docs-quality";
        var verify = arguments.Profile == "docs-api-verify";
        var incremental = !typed && ToolingCapabilities.TryGet("incremental-stage-cache", out _);
        var api = Path.Combine(root, $"api-{count}");
        var apiProject = Path.Combine(api, "Example.csproj");
        var config = Path.Combine(root, $"site-{count}.json");
        if (Directory.Exists(corpus) || Directory.Exists(site) || File.Exists(config) || verify && Directory.Exists(api))
            throw new IOException("Use a new benchmark output directory.");
        var snippetCount = verify ? 50 : 0;
        CorpusGenerator.Generate(corpus, count, snippetCount);
        if (verify)
        {
            Directory.CreateDirectory(api);
            File.WriteAllText(apiProject, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
                    <GenerateDocumentationFile>true</GenerateDocumentationFile>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(api, "Calculator.cs"), """
                namespace Example;

                public static class Calculator
                {
                    public static int Add(int left, int right) => left + right;
                }
                """);
        }
        var provenance = ProvenanceMetadata.Create(command, 0, 1, corpus);
        var compiler = new SiteBuild();
        var footer = "";
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        string? cleanHash = null;
        using var process = Process.GetCurrentProcess();
        WriteConfig();
        var clean = await Measure("clean");
        cleanHash = clean.OutputSha256;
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
            Benchmark = typed || verify ? arguments.Profile : "site-generation-workloads",
            Status = "completed",
            arguments.Smoke,
            arguments.Scenario,
            Profile = new
            {
                Template = typed || verify ? "Docs" : "Blog",
                Quality = "Build verification enabled",
                Typed = typed,
                VerifySnippetCount = snippetCount,
                ApiProjectSha256 = verify ? BenchmarkIdentity.Hash(apiProject) : null,
                ApiSourceSha256 = verify ? BenchmarkIdentity.Hash(Path.Combine(api, "Calculator.cs")) : null,
                CompilerSha256 = verify ? BenchmarkIdentity.Hash(Path.Combine(AppContext.BaseDirectory, "compiler", "LithoSharp.Compiler.dll")) : null
            },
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
                GeneratedFileCount = clean.ArtifactCount,
                clean.SearchChunkCount,
                clean.SearchSectionChunkCount,
                clean.OutputSha256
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
                blog = !verify,
                api = new { projects = verify ? new[] { Path.GetRelativePath(root, apiProject).Replace('\\', '/') } : [] },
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
            var request = new BuildRequest(config, Definition: typed ? LoadTypedSite() : null);
            var built = await compiler.RunAsync(request, default);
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
            if (verify && !files.Any(path => path.StartsWith("api/", StringComparison.Ordinal) && path.EndsWith(".html", StringComparison.Ordinal)))
                throw new InvalidOperationException("Expected API pages from the example project.");
            var hashes = files.Order(StringComparer.Ordinal).ToDictionary(path => path,
                path => BenchmarkIdentity.Hash(Path.Combine(site, path))!, StringComparer.Ordinal);
            var outputHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join("\n", hashes.Select(pair => pair.Key + ":" + pair.Value)))));
            var current = hashes.Where(pair => pair.Key.StartsWith("section-", StringComparison.Ordinal) &&
                    pair.Key.EndsWith(".html", StringComparison.Ordinal)).ToDictionary(StringComparer.Ordinal);
            var changed = previous.Count == 0 ? 0 : current.Count(p => previous.GetValueOrDefault(p.Key) != p.Value);
            if (current.Count != count || changed != (name switch { "single-page-change" => 1, "layout-change" => count, _ => 0 }))
                throw new InvalidOperationException($"{name} generated {current.Count} pages and changed {changed} pages.");
            if (incremental && name == "single-page-change" && built.ParsedPages != 1)
                throw new InvalidOperationException($"A body edit parsed {built.ParsedPages} sources instead of one.");
            if (incremental && name == "layout-change" && built.ParsedPages != 0)
                throw new InvalidOperationException($"A footer edit unnecessarily parsed {built.ParsedPages} sources.");
            if (name is "warm-cache" or "no-op")
            {
                if (outputHash != cleanHash)
                    throw new InvalidOperationException($"{name} changed the clean output.");
                if (!verify && built.Cached == typed)
                    throw new InvalidOperationException($"Unexpected disk cache status for {name}: {built.Cached}.");
            }
            else
            {
                if (built.Cached)
                    throw new InvalidOperationException($"{name} unexpectedly reused the entire site.");
                if (arguments.Smoke)
                {
                    var fresh = await new SiteBuild(preview: true).RunAsync(request with { StateDir = ".reference-" + name }, default);
                    if (fresh.Preview!.Count != hashes.Count || fresh.Preview.Any(file =>
                        hashes.GetValueOrDefault(file.Key) != Convert.ToHexStringLower(SHA256.HashData(file.Value))))
                        throw new InvalidOperationException($"{name} differs from an independent clean build.");
                }
            }
            previous = current;
            var chunks = files.Where(path => path.StartsWith("search/", StringComparison.Ordinal)
                && path.EndsWith(".bin", StringComparison.Ordinal)).ToArray();
            return new(name, watch.Elapsed.TotalMilliseconds, allocated, start, end,
                Math.Max(Math.Max(start, end), monitor.PeakWorkingSetBytes), built.ParsedPages, changed, files.Count, built.Cached,
                chunks.Length, chunks.Count(path => path.StartsWith("search/s", StringComparison.Ordinal)), outputHash);
        }
    }
}

internal static class CorpusGenerator
{
    public static readonly DateTimeOffset BuildTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstPostDate = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static void Generate(string directory, int pageCount, int snippetCount)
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
            if (index <= snippetCount)
                content += $"\n\n~~~csharp verify\nvar sum = Example.Calculator.Add({index}, 1);\n~~~\n";
            File.WriteAllText(path, content, Encoding.UTF8);
        }
    }
}
