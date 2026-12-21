using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Performance;

internal static class GeneratorWorkload
{
    internal static async Task RunAsync(BenchmarkArguments arguments, string[] rawArguments)
    {
        var generatorPath = Path.GetFullPath(arguments.GeneratorAssembly ?? "src/LithoSharp.Generators/bin/Release/netstandard2.0/LithoSharp.Generators.dll");
        var context = new AssemblyLoadContext("Generator scan", isCollectible: true);
        var portable = context.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(generatorPath)!, "Syntamark.dll"));
        var assembly = context.LoadFromAssemblyPath(generatorPath);
        var adapter = assembly.GetType("LithoSharp.Generators.MarkdownSourceHostAdapter", throwOnError: true)!;
        var parse = adapter.GetMethod("ParseForCompiler", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new NotSupportedException("This Generator does not support the header-scan measurement.");
        var count = arguments.PageCount ?? 100;
        var inputs = Enumerable.Range(0, count).Select(index => $"---\ntitle: Page {index}\n---\n# Body\n" + new string('x', 4096)).ToArray();
        var sources = inputs.Select(static input => SourceText.From(input)).ToArray();
        var status = parse.ReturnType.GetProperty("Status")!;
        var profile = parse.ReturnType.GetProperty("ProfileId")!.GetValue(parse.Invoke(null, [sources[0], CancellationToken.None]));
        var samples = new List<object>();
        for (var iteration = -arguments.Warmup; iteration < arguments.Iterations; iteration++)
        {
            var allocated = GC.GetTotalAllocatedBytes(true);
            var timer = Stopwatch.StartNew();
            foreach (var input in sources)
            {
                var result = parse.Invoke(null, [input, CancellationToken.None])!;
                if (status.GetValue(result)?.ToString() != "Complete")
                    throw new InvalidOperationException("Generator header scan was incomplete.");
            }
            timer.Stop();
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            if (iteration >= 0)
                samples.Add(new { iteration, elapsedMilliseconds = timer.Elapsed.TotalMilliseconds, allocatedBytes = allocated });
        }
        var output = Path.GetFullPath(arguments.OutputPath ?? ".local/performance/generator.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            status = "completed",
            stage = "Generator front matter scan",
            scope = "ParseForCompiler through reflection, including invocation overhead; excludes SourceText creation, schema binding, code emission and compilation.",
            identity = BenchmarkIdentity.Capture("generator-header-scan"),
            generator = BenchmarkIdentity.AssemblyIdentity(assembly),
            parser = BenchmarkIdentity.AssemblyIdentity(portable),
            profile,
            corpus = new { count, bodyCharacters = 4096, sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", inputs)))) },
            provenance = ProvenanceMetadata.Create(rawArguments, arguments.Warmup, arguments.Iterations, null),
            raw = samples
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        context.Unload();
        Console.WriteLine($"Wrote Generator header-scan measurement: {output}");
    }
}
