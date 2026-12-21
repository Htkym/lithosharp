using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LithoSharp.Performance;

internal sealed class WorkingSetMonitor(Process process, TimeSpan samplingInterval) : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private Task? monitoringTask;

    public long PeakWorkingSetBytes { get; private set; }
    public double SamplingIntervalMilliseconds => samplingInterval.TotalMilliseconds;

    public void Start()
    {
        process.Refresh();
        PeakWorkingSetBytes = process.WorkingSet64;
        monitoringTask = MonitorAsync(cancellation.Token);
    }

    public async Task StopAsync()
    {
        if (monitoringTask is null)
        {
            return;
        }

        await cancellation.CancelAsync();
        await monitoringTask.ConfigureAwait(false);
        monitoringTask = null;
    }

    public void Dispose() => cancellation.Dispose();

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                process.Refresh();
                PeakWorkingSetBytes = Math.Max(PeakWorkingSetBytes, process.WorkingSet64);
                await Task.Delay(samplingInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            process.Refresh();
            PeakWorkingSetBytes = Math.Max(PeakWorkingSetBytes, process.WorkingSet64);
        }
    }
}

internal sealed class EnvironmentMetadata
{
    public string Runtime { get; init; } = string.Empty;
    public string FrameworkDescription { get; init; } = string.Empty;
    public string OSDescription { get; init; } = string.Empty;
    public string Architecture { get; init; } = string.Empty;
    public int ProcessorCount { get; init; }
    public string ProcessArchitecture { get; init; } = string.Empty;
    public string SdkVersion { get; init; } = string.Empty;
    public string Commit { get; init; } = string.Empty;

    public static EnvironmentMetadata Create() => new()
    {
        Runtime = Environment.Version.ToString(),
        FrameworkDescription = RuntimeInformation.FrameworkDescription,
        OSDescription = RuntimeInformation.OSDescription,
        Architecture = RuntimeInformation.OSArchitecture.ToString(),
        ProcessorCount = Environment.ProcessorCount,
        ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
        SdkVersion = ProvenanceMetadata.CurrentSdkVersion,
        Commit = ProvenanceMetadata.CurrentCommit,
    };
}

internal sealed record MeasurementScope(string Measured, string OutOfScope, string WorkingSetNote)
{
    public static MeasurementScope SiteDefault => new(
        "The full site build includes discovery, reading, parsing, output verification and publication. Generated nodes count parsed pages. Invalidated nodes count changed page bytes against the previous build.",
        "Engine micro-benchmarks (parse-only, render-only, parse+render, analyze) are in engine-*.json. No timing thresholds enforced. MDX/Node excluded.",
        "GenerationPeakWorkingSetBytes is the max sampled WorkingSet64 during generation at 10ms intervals, not the OS process-lifetime peak.");

    public static MeasurementScope EngineDefault => new(
        "Litho engine: parse-only, render-only (pre-prepared render, no parse in timer), parse+render, and analyze (one parse with HTML, syntax, and semantics).",
        "Site pipeline, MDX/Node, OS peak working set, and timing thresholds are out of scope for this file. Link new-tab attributes need site context and are covered by site workloads.",
        "Engine files record elapsed and allocation per iteration with raw values, median, mean, variance, first-vs-warm. Working-set peak is site-level only.");
}

internal sealed record ProvenanceMetadata(
    string Commit,
    string SdkVersion,
    string OS,
    string Cpu,
    IReadOnlyDictionary<string, string> DependencyVersions,
    IReadOnlyList<string> Arguments,
    int Warmup,
    int Iterations,
    string? InputHash)
{
    public static string CurrentSdkVersion => BenchmarkIdentity.Command("dotnet", "--version") ?? "unavailable";
    public static string CurrentCommit => BenchmarkIdentity.Command("git", "rev-parse HEAD") ?? "unknown";

    public static ProvenanceMetadata Create(string[] args, int warmup, int iterations, string? corpusDirectory)
    {
        string? inputHash = null;
        try
        {
            if (corpusDirectory is not null && Directory.Exists(corpusDirectory))
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                var files = Directory.EnumerateFiles(corpusDirectory, "*.md", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                foreach (var file in files)
                {
                    var name = Encoding.UTF8.GetBytes(Path.GetRelativePath(corpusDirectory, file).Replace('\\', '/'));
                    var bytes = File.ReadAllBytes(file);
                    var lengths = Encoding.UTF8.GetBytes($"{name.Length}:{bytes.Length}:");
                    sha.TransformBlock(lengths, 0, lengths.Length, null, 0);
                    sha.TransformBlock(name, 0, name.Length, null, 0);
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }

                sha.TransformFinalBlock([], 0, 0);
                inputHash = Convert.ToHexStringLower(sha.Hash!);
            }
        }
        catch
        {
            inputHash = null;
        }

        return new ProvenanceMetadata(
            CurrentCommit,
            CurrentSdkVersion,
            RuntimeInformation.OSDescription,
            $"{RuntimeInformation.OSArchitecture}/{RuntimeInformation.ProcessArchitecture}x{Environment.ProcessorCount}",
            new Dictionary<string, string>
            {
#if NET11_0_OR_GREATER
                ["TargetFramework"] = "net11.0",
#else
                ["TargetFramework"] = "net10.0",
#endif
                ["Runtime"] = RuntimeInformation.FrameworkDescription,
                ["SyntamarkRuntimeAssembly"] = typeof(Syntamark.Compilation.MdParser).Assembly.FullName ?? "unavailable",
                ["SyntamarkParserVersion"] = Syntamark.Compilation.MdParserVersion.Value,
                ["MarkdownProfile"] = LithoSharp.Content.MarkdownOptions.DocumentationProfile,
            },
            args.ToArray(),
            warmup,
            iterations,
            inputHash);
    }
}

internal static class EngineBenchmark
{
    public sealed record EngineResult
    {
        public int SchemaVersion { get; init; } = 5;
        public string Benchmark { get; init; } = "litho-engine-workloads";
        public int PageCount { get; init; }
        public IReadOnlyList<LithoEngineWorkload.LithoCorpusMeasurement> LithoCorpora { get; init; } = [];
        public EnvironmentMetadata Environment { get; init; } = new();
        public ProvenanceMetadata? Provenance { get; init; }
        public object Identity { get; init; } = BenchmarkIdentity.Capture("engine");
        public MeasurementScope? Scope { get; init; } = MeasurementScope.EngineDefault;
    }

    public static EngineResult Run(int pageCount, int warmup, int iterations, string[] args) => new()
    {
        PageCount = pageCount,
        LithoCorpora = LithoEngineWorkload.Measure(warmup, iterations),
        Environment = EnvironmentMetadata.Create(),
        Provenance = ProvenanceMetadata.Create(args, warmup, iterations, corpusDirectory: null),
    };
}
