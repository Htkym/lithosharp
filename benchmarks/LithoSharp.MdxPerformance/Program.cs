using System.Diagnostics;
using System.Text.Json;
using LithoSharp;
using LithoSharp.Mdx;
using LithoSharp.Performance;

if (args.Length < 3 || !int.TryParse(args[0], out var size) || size is not (100 or 1000 or 10000))
    throw new ArgumentException("Usage: LithoSharp.MdxPerformance <100|1000|10000> <restored-worker-directory> <new-result-directory> [--scenario cold|warm-cache|no-op|one-page|shared-component|shared-css|shared-image|layout|route|lockfile]");
var worker = Path.GetFullPath(args[1]);
var root = Path.GetFullPath(args[2]);
var scenario = "all";
for (var index = 3; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--scenario" when index + 1 < args.Length:
            scenario = args[++index].ToLowerInvariant();
            if (scenario is not ("all" or "cold" or "warm-cache" or "no-op" or "one-page" or "shared-component" or "shared-css" or "shared-image" or "layout" or "route" or "lockfile"))
                throw new ArgumentException("The scenario must be all, cold, warm-cache, no-op, one-page, shared-component, shared-css, shared-image, layout, route, or lockfile.", nameof(args));
            break;
        default:
            throw new ArgumentException($"Unknown argument '{args[index]}'.");
    }
}
if (Directory.Exists(root))
    throw new ArgumentException("Use a new result directory to measure a cold build.");
var source = Path.Combine(root, "content");
Directory.CreateDirectory(source);
await File.WriteAllTextAsync(Path.Combine(root, "measurements.json"), "{}");
await File.WriteAllTextAsync(Path.Combine(root, "package.json"), "{\"name\":\"mdx-performance-corpus\",\"private\":true}");
await File.WriteAllTextAsync(Path.Combine(root, "package-lock.json"), "{\"name\":\"mdx-performance-corpus\",\"lockfileVersion\":3,\"packages\":{}}");
await File.WriteAllTextAsync(Path.Combine(source, "shared.css"), ".corpus{color:#123456}");
await File.WriteAllTextAsync(Path.Combine(source, "icon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><path d=\"M0 0h8v8H0z\" fill=\"red\"/></svg>");
var component = Path.Combine(source, "Counter.jsx");
await File.WriteAllTextAsync(component, "import {useState} from 'react';export default function Counter({initial=3}){const [n,set]=useState(initial);return <button onClick={()=>set(n+1)}>Count {n}</button>}");
for (var index = 0; index < size; index++)
{
    var section = $"section-{index / 100:D3}";
    Directory.CreateDirectory(Path.Combine(source, section));
    var body = "---\ntitle: Document " + index + "\ndisplayed_sidebar: " + section + "\n---\nimport '../shared.css';\nimport icon from '../icon.svg';\n"
        + (index % 10 < 2 ? "import Counter from '../Counter.jsx';\n" : "")
        + "\n# Document " + index + "\n\n## Searchable section\n\n日本語 API Example.GetAsync documentation.\n\n"
        + string.Concat(Enumerable.Repeat("A fixed paragraph explains the API, cancellation and return values.\n\n", 8))
        + "<img src={icon} alt=\"Corpus icon\" className=\"corpus\" />\n"
        + (index % 10 == 0 ? "<Counter />\n" : index % 10 == 1 ? "<Island component={Counter} strategy=\"load\" />\n" : "");
    await File.WriteAllTextAsync(Path.Combine(source, section, $"page-{index:D5}.mdx"), body);
}
var output = Path.Combine(root, "site");
var measurements = new List<object>();
var footer = "";
var prefix = "guide";
var scenarios = new[] { "cold", "warm-cache", "no-op", "one-page", "shared-component", "shared-css", "shared-image", "layout", "route", "lockfile" };
var previous = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (var name in scenario == "all" ? scenarios : scenario == "cold" ? ["cold"] : new[] { "prepare", scenario })
{
    switch (name)
    {
        case "one-page":
            await File.AppendAllTextAsync(Path.Combine(source, "section-000", "page-00002.mdx"), "\nOne-page change.\n");
            break;
        case "shared-component":
            await File.WriteAllTextAsync(component, (await File.ReadAllTextAsync(component)).Replace("Count ", "Total ", StringComparison.Ordinal));
            break;
        case "shared-css":
            await File.AppendAllTextAsync(Path.Combine(source, "shared.css"), "\n.corpus{border:1px solid blue}");
            break;
        case "shared-image":
            await File.WriteAllTextAsync(Path.Combine(source, "icon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><circle cx=\"4\" cy=\"4\" r=\"3\" fill=\"blue\"/></svg>");
            break;
        case "layout":
            footer = "Updated footer";
            break;
        case "route":
            prefix = "manual";
            break;
        case "lockfile":
            await File.AppendAllTextAsync(Path.Combine(root, "package-lock.json"), "\n");
            break;
    }
    var metrics = new WorkerMeasurements();
    var site = new DocsSite
    {
        Site = new() { Title = "MDX performance corpus", BaseUrl = "https://example.test/product/", Language = "en" },
        RoutePrefix = prefix,
        OutputDir = "site",
        Footer = footer,
        Renderer = new MdxRenderer(worker) { ObserveWorker = metrics.Record }
    };
    await using var renderer = site.Renderer as IAsyncDisposable;
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var allocated = GC.GetTotalAllocatedBytes(true);
    var timer = Stopwatch.StartNew();
    var files = await site.BuildAsync(root);
    timer.Stop();
    allocated = GC.GetTotalAllocatedBytes(true) - allocated;
    var pages = files.Where(file => file.StartsWith(prefix + "/", StringComparison.Ordinal) &&
            file.EndsWith(".html", StringComparison.Ordinal))
        .ToDictionary(file => file, file => BenchmarkIdentity.Hash(Path.Combine(output, file))!, StringComparer.Ordinal);
    var changed = pages.Count(p => previous.GetValueOrDefault(p.Key) != p.Value);
    if (pages.Count != size || metrics.Rendered > size)
        throw new InvalidOperationException($"Incomplete output or duplicate renders for {name}.");
    if ((name is "no-op" or "warm-cache" or "lockfile" && changed != 0) ||
        (name is "layout" or "route" && changed != size) ||
        (name == "one-page" && changed != 1) ||
        (name is "shared-component" or "shared-css" or "shared-image" && changed == 0))
        throw new InvalidOperationException($"{name} changed {changed} published pages.");
    previous = pages;
    var sample = new
    {
        name,
        elapsedMilliseconds = timer.Elapsed.TotalMilliseconds,
        dotnetAllocatedBytes = allocated,
        mdx = metrics.Report(),
        cacheHits = size - metrics.Rendered,
        cacheMisses = metrics.Rendered,
        changedPages = changed,
        generatedFiles = files.Count,
        outputBytes = files.Sum(file => new FileInfo(Path.Combine(output, file)).Length)
    };
    measurements.Add(sample);
    Console.WriteLine(JsonSerializer.Serialize(sample));
    await File.WriteAllTextAsync(Path.Combine(root, "measurements.json"), JsonSerializer.Serialize(new
    {
        schema = 2,
        size,
        scenario,
        corpus = "80% static, 10% page hydration and 10% load islands with shared CSS, SVG and Counter.",
        runtime = Environment.Version.ToString(),
        identity = BenchmarkIdentity.Capture("mdx", worker),
        os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        nodeMemory = "Largest post-compilation heap snapshot across workers for this build.",
        scope = "Elapsed time covers DocsSite.BuildAsync. Each nodeReadyMilliseconds value spans Node startup through module imports. Request times include IPC, compilation and worker shutdown. Cache misses count rendered pages.",
        measurements
    }, new JsonSerializerOptions { WriteIndented = true }));
}
