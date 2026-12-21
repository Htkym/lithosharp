#if MAJOR_ACCEPTANCE_BENCHMARK
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Images;
using LithoSharp.Inspection;
using Syntamark;

namespace LithoSharp.Performance;

internal static partial class AcceptanceWorkload
{
    private sealed record Sample(string Name, int Iteration, double ElapsedMilliseconds, long AllocatedBytes,
        long ManagedBytesBefore, long ManagedBytesAfterCollection, long WorkingSetBefore, long WorkingSetAfter,
        long SampledPeakWorkingSetBytes, string InputSha256, object Counters);
    private static readonly List<Sample> Samples = [];

    internal static async Task RunAsync(BenchmarkArguments arguments, string[] rawArguments)
    {
        var count = arguments.PageCount ?? 100;
        if (count is not (100 or 1000 or 10000)) throw new ArgumentException("Unsupported corpus size.");
        var output = Path.GetFullPath(arguments.OutputPath ?? ".local/performance/acceptance.json");
        if (File.Exists(output)) throw new IOException("Existing acceptance results are never overwritten.");
        var root = Path.Combine(Path.GetDirectoryName(output)!, "inputs");
        if (Directory.Exists(root)) throw new IOException("Use a fresh acceptance result directory.");
        Directory.CreateDirectory(root);
        for (var iteration = -arguments.Warmup; iteration < arguments.Iterations; iteration++)
        {
            var iterationRoot = Path.Combine(root, "iteration-" + iteration);
            Directory.CreateDirectory(iterationRoot);
            switch (arguments.AcceptanceFamily)
            {
                case "editor": await Editor(arguments, count, iteration); break;
                case "yaml": await Yaml(arguments, count, iteration); break;
                case "images": await Images(iterationRoot, iteration); break;
                case "site": await Site(iterationRoot, count, iteration); break;
                case "factory": await Factory(arguments, iterationRoot, iteration); break;
            }
        }
        var evidence = new
        {
            schemaVersion = 1, status = "completed", acceptance = "not-evaluated", comparison = "candidate-only-feature-cost",
            family = arguments.AcceptanceFamily, count, arguments.Warmup, arguments.Iterations,
            identity = BenchmarkIdentity.Capture("acceptance-" + arguments.AcceptanceFamily),
            images = BenchmarkIdentity.AssemblyIdentity(typeof(PngCodec).Assembly),
            provenance = ProvenanceMetadata.Create(rawArguments, arguments.Warmup, arguments.Iterations, root),
            scope = "Raw operation intervals; fixture construction, forced collection and result serialization are excluded. Process-wide allocations include concurrent instrumentation. Post-collection managed bytes are retained heap observations, not allocation or peak heap. Editor timings end at DocumentWorkspace completion, excluding LSP transport and VS Code.",
            cancellation = "Cancellation delay schedules a request, not an acceptance threshold. completed-before-request and completed-without-cancellation are not evidence of observed cancellation.",
            samples = Samples,
        };
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    private static async Task Measure(string name, int iteration, string input, Func<Task<object>> operation)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var retainedBefore = GC.GetTotalMemory(true);
        using var process = Process.GetCurrentProcess();
        process.Refresh(); var rssBefore = process.WorkingSet64;
        using var monitor = new WorkingSetMonitor(process, TimeSpan.FromMilliseconds(10));
        var allocated = GC.GetTotalAllocatedBytes(true);
        monitor.Start(); var clock = Stopwatch.StartNew();
        object counters;
        try { counters = await operation(); }
        finally { clock.Stop(); await monitor.StopAsync(); }
        var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        process.Refresh(); var rssAfter = process.WorkingSet64;
        var retainedAfter = GC.GetTotalMemory(true);
        if (iteration >= 0)
        {
            var sample = new Sample(name, iteration, clock.Elapsed.TotalMilliseconds, bytes, retainedBefore, retainedAfter,
                rssBefore, rssAfter, Math.Max(monitor.PeakWorkingSetBytes, Math.Max(rssBefore, rssAfter)), Hash(input), counters);
            Samples.Add(sample);
            Console.WriteLine(JsonSerializer.Serialize(sample));
        }
    }

    private static string Hash(string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    private static object EditorCounters(DocumentInfo info, DocumentInfo? previous = null) => new
    {
        reusedSnapshot = ReferenceEquals(info, previous),
        analysis = ReferenceEquals(info, previous) ? null : info.IncrementalAnalysis,
        status = info.MarkdownSyntax?.Status.ToString(), diagnostics = info.Diagnostics.Count,
        headings = info.Headings.Count, links = info.Links.Count,
    };

    private static string InspectionValues(DocumentInfo info) => JsonSerializer.Serialize(new
    { info.Headings, info.Links, info.Diagnostics, info.FrontMatter, info.SchemaInspectionScope });

    private static async Task Editor(BenchmarkArguments arguments, int count, int iteration)
    {
        const string path = "editor.md";
        var body = string.Concat(Enumerable.Range(0, count).Select(index => $"## Section {index}\n\nParagraph {index} 😀 [shared][ref].\n\n"));
        var original = "---\ntitle: Editor\n---\n" + body + "[ref]: target.md\n";
        await using var workspace = new DocumentWorkspace();
        long version = 1;
        DocumentInfo? current = null;
        await Measure("editor-first", iteration, original, async () => EditorCounters(current = await workspace.InspectVersionedAsync(path, original, version, 1)));
        await Measure("editor-no-change", iteration, original, async () => EditorCounters(await workspace.InspectVersionedAsync(path, original, version, 1), current));
        await Measure("editor-warm", iteration, original, async () => EditorCounters(current = await workspace.InspectVersionedAsync(path, original, ++version, 1)));
        var text = original;
        foreach (var (name, updated) in new[]
        {
            ("editor-body", original.Replace("Paragraph 0", "Changed paragraph 0", StringComparison.Ordinal)),
            ("editor-heading", original.Replace("## Section 0", "## Revised section", StringComparison.Ordinal)),
            ("editor-reference-definition", original.Replace("[ref]: target.md", "[ref]: other.md", StringComparison.Ordinal)),
            ("editor-large-paste", original + string.Concat(Enumerable.Repeat("Pasted paragraph 😀.\n\n", count))),
        })
        {
            var change = Difference(text, updated);
            await Measure(name, iteration, updated, async () => EditorCounters(current = await workspace.InspectVersionedEditsAsync(path,
                updated, ++version, 1, new DocumentChangeSet(version - 1, text, [change]))));
            if (InspectionValues(current!) != InspectionValues(DocumentInspection.Inspect(path, updated)))
                throw new InvalidOperationException("Incremental/fresh inspection differs: " + name);
            text = updated;
        }
        workspace.Remove(path);
        current = null;
        await Measure("editor-after-close", iteration, text, () => Task.FromResult<object>(new
        { publishedSnapshot = workspace.TryGet(path, out _), retainedScope = "after removal; caller corpus strings and workspace remain alive, DocumentInfo released" }));
        foreach (var (name, raw) in new[]
        {
            ("cancel-unclosed", "---\ntitle: Large\n---\n```\n" + new string('x', 4 * 1024 * 1024)),
            ("cancel-deep", "---\ntitle: Deep\n---\n" + string.Concat(Enumerable.Repeat(new string('>', 512) + " text\n", 2048))),
        })
        {
            await using var canceledWorkspace = new DocumentWorkspace();
            await Measure(name, iteration, raw, async () =>
            {
                using var cancellation = new CancellationTokenSource();
                var task = canceledWorkspace.InspectVersionedAsync(path, raw, 1, 1, cancellationToken: cancellation.Token);
                await Task.Delay(arguments.CancellationDelayMilliseconds);
                if (task.IsCompleted)
                {
                    await task;
                    return new { outcome = "completed-before-request", cancellationObserved = false, cancellationMilliseconds = (double?)null };
                }
                var requested = Stopwatch.GetTimestamp();
                cancellation.Cancel();
                var observed = false;
                try { await task; } catch (OperationCanceledException) { observed = true; }
                var latency = Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                var published = canceledWorkspace.TryGet(path, out _);
                if (observed && published) throw new InvalidOperationException("Canceled inspection published a snapshot.");
                return new { outcome = observed ? "canceled" : "completed-without-cancellation", cancellationObserved = observed,
                    cancellationMilliseconds = (double?)latency, publishedSnapshot = published };
            });
        }
    }

    private static DocumentTextChange Difference(string before, string after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var suffix = 0;
        while (suffix < before.Length - start && suffix < after.Length - start && before[before.Length - suffix - 1] == after[after.Length - suffix - 1]) suffix++;
        return new(start, before.Length - start - suffix, after.Substring(start, after.Length - start - suffix));
    }

    private static async Task Yaml(BenchmarkArguments arguments, int count, int iteration)
    {
        const string small = "title: Page\ntags: [one, two]\nverified: {by: human:reviewer, at: 2026-11-13T00:00:00Z}\n";
        foreach (var (name, raw, repeats, complete) in new[]
        {
            ("yaml-small-many", small, count, true),
            ("yaml-long-scalar", "text: |\n  " + new string('x', count * 64) + "\n", 1, true),
            ("yaml-deep", "nested: " + new string('[', 256) + "null" + new string(']', 256), 1, false),
            ("yaml-unknown-metadata", "unknown: {nested: [true, null, 99999999999999999999999999999, {future: value}]}\n", count, true),
        })
            await Measure(name, iteration, raw, () =>
            {
                YamlDocument? result = null;
                for (var index = 0; index < repeats; index++) result = YamlParser.Parse(raw);
                if (complete && result!.Status != MarkdownParseStatus.Complete) throw new InvalidOperationException("YAML fixture was incomplete.");
                return Task.FromResult<object>(new { repeats, status = result!.Status.ToString(), result.ProfileId, result.OptionsHash,
                    diagnostics = result.Diagnostics.Select(item => new { kind = item.Kind.ToString(), item.Reason, item.RawSpan }).ToArray() });
            });
        const string typed = "title: Page\nsummary: Typed metadata\n";
        await Measure("yaml-typed-bind-many", iteration, typed, () =>
        {
            var binder = new ReflectionContentFrontMatterBinder<Front>();
            for (var index = 0; index < count; index++)
                if (binder.Bind(ContentLoader.Metadata(typed, "typed.md", default)).Value?.Title != "Page")
                    throw new InvalidOperationException("Typed binding changed.");
            return Task.FromResult<object>(new { repeats = count, scope = "Core YAML parser and typed metadata binding" });
        });
        if (arguments.GeneratorAssembly is null) throw new ArgumentException("YAML acceptance requires --generator-assembly for the actual embedded Source consumer.");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(arguments.GeneratorAssembly));
        var parser = assembly.GetType("Syntamark.Compilation.MdYamlParser", true)!;
        var parse = parser.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(method => method.Name == "Parse"
            && method.GetParameters().Length == 3 && method.GetParameters()[0].ParameterType == typeof(string));
        var sourceFixture = parse.Invoke(null, [small, null, CancellationToken.None])!;
        if (YamlContract(sourceFixture) != YamlContract(YamlParser.Parse(small)))
            throw new InvalidOperationException("Runtime and embedded Source YAML fixture values, status, diagnostics or spans differ.");
        await Measure("yaml-source-small-many", iteration, small, () =>
        {
            object? result = null;
            for (var index = 0; index < count; index++) result = parse.Invoke(null, [small, null, CancellationToken.None]);
            var status = result!.GetType().GetProperty("Status", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(result)?.ToString();
            if (status != "Complete") throw new InvalidOperationException("Source YAML fixture was incomplete.");
            return Task.FromResult<object>(new { repeats = count, status, source = BenchmarkIdentity.AssemblyIdentity(assembly),
                sourceRuntimeFixtureParity = "matched-values-status-diagnostics-spans",
                scope = "actual embedded Source YAML parse including reflection invocation; not full Generator or C# compilation" });
        });
    }

    private static object? Property(object value, string name) => value.GetType().GetProperty(name,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(value)
        ?? value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(value);
    private static object? YamlNodeContract(object? node) => node is null ? null : new
    {
        kind = Property(node, "Kind")?.ToString(), scalarKind = Property(node, "ScalarKind")?.ToString(), value = Property(node, "Value"),
        span = RangeContract(Property(node, "RawSpan")),
        children = ((System.Collections.IEnumerable?)Property(node, "Children"))?.Cast<object>().Select(YamlNodeContract).ToArray(),
        entries = ((System.Collections.IEnumerable?)Property(node, "Entries"))?.Cast<object>().Select(entry => new
        { key = YamlNodeContract(Property(entry, "Key")), value = YamlNodeContract(Property(entry, "Value")) }).ToArray(),
    };
    private static object? RangeContract(object? span) => span is null ? null : new { start = Property(span, "Start"), length = Property(span, "Length") };
    private static string YamlContract(object document) => JsonSerializer.Serialize(new
    {
        status = Property(document, "Status")?.ToString(), profile = Property(document, "ProfileId"),
        root = YamlNodeContract(Property(document, "Root")),
        diagnostics = ((System.Collections.IEnumerable?)Property(document, "Diagnostics"))?.Cast<object>().Select(item => new
        { kind = Property(item, "Kind")?.ToString(), reason = Property(item, "Reason"), message = Property(item, "Message"), span = RangeContract(Property(item, "RawSpan")) }).ToArray(),
    });
}
#endif
