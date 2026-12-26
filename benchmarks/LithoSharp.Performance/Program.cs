using System.Globalization;
using System.Text.Json;
using LithoSharp.Performance;

const int defaultPageCount = 100;
var arguments = BenchmarkArguments.Parse(args);
if (arguments.Mode == "agent-ready")
{
#if MAJOR_ACCEPTANCE_BENCHMARK
    await AgentReadyWorkload.RunAsync(arguments, args);
    return;
#else
    throw new NotSupportedException("Agent Ready acceptance requires -p:EnableMajorAcceptanceBenchmark=true.");
#endif
}
if (arguments.Mode == "acceptance")
{
#if MAJOR_ACCEPTANCE_BENCHMARK
    await AcceptanceWorkload.RunAsync(arguments, args);
    return;
#else
    throw new NotSupportedException("Candidate-only acceptance workloads require -p:EnableMajorAcceptanceBenchmark=true.");
#endif
}
if (arguments.Mode == "generator")
{
    await GeneratorWorkload.RunAsync(arguments, args);
    return;
}
var runSite = arguments.Mode is "site" or "all";
var runEngine = arguments.Mode is "engine" or "all";
var pageCount = arguments.PageCount ?? defaultPageCount;
if (pageCount is not (100 or 1_000 or 5_000 or 10_000))
{
    throw new ArgumentException("The page count must be 100, 1000, 5000, or 10000.", nameof(args));
}

var outputPath = Path.GetFullPath(arguments.OutputPath ?? Path.Combine(
    Environment.CurrentDirectory,
    ".local",
    "performance",
    $"baseline-{pageCount}.json"));
var outputDirectory = Path.GetDirectoryName(outputPath)
    ?? throw new InvalidOperationException("The result output path must include a directory.");
Directory.CreateDirectory(outputDirectory);

var engineOutputPath = Path.GetFullPath(arguments.EngineOutputPath ?? Path.Combine(
    outputDirectory,
    $"engine-{pageCount}.json"));
Directory.CreateDirectory(Path.GetDirectoryName(engineOutputPath)!);

if (runEngine)
{
    var engineResult = EngineBenchmark.Run(
        pageCount,
        arguments.Warmup,
        arguments.Iterations,
        args);
    await File.WriteAllTextAsync(
        engineOutputPath,
        JsonSerializer.Serialize(engineResult, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    Console.WriteLine($"Wrote engine benchmark result to {engineOutputPath}");
}

if (runSite)
    await SiteWorkload.RunAsync(arguments, args, pageCount, outputPath);

internal sealed class BenchmarkArguments
{
    public int? PageCount { get; private init; }
    public string? OutputPath { get; private init; }
    public bool Smoke { get; private init; }
    public string Mode { get; private init; } = "site";
    public string Scenario { get; private init; } = "all";
    public int Warmup { get; private init; } = 1;
    public int Iterations { get; private init; } = 5;
    public string? EngineOutputPath { get; private init; }
    public string Profile { get; private init; } = "blog";
    public string? GeneratorAssembly { get; private init; }
    public string? PortableAssembly { get; private init; }
    public string AcceptanceFamily { get; private init; } = "editor";
    public int CancellationDelayMilliseconds { get; private init; } = 5;
    public string? FactoryAssembly { get; private init; }
    public string? FactoryDirectory { get; private init; }

    public static BenchmarkArguments Parse(string[] args)
    {
        int? pageCount = null;
        string? outputPath = null;
        var smoke = false;
        var mode = "site";
        var scenario = "all";
        var warmup = 1;
        var iterations = 5;
        string? engineOutput = null;
        var profile = "blog";
        string? generatorAssembly = null;
        string? portableAssembly = null;
        var acceptanceFamily = "editor";
        var cancellationDelay = 5;
        string? factoryAssembly = null, factoryDirectory = null;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--acceptance-family" when index + 1 < args.Length:
                    acceptanceFamily = args[++index];
                    if (acceptanceFamily is not ("editor" or "yaml" or "images" or "site" or "factory"))
                        throw new ArgumentException("Unknown acceptance family.");
                    break;
                case "--factory-assembly" when index + 1 < args.Length:
                    factoryAssembly = args[++index];
                    break;
                case "--factory-directory" when index + 1 < args.Length:
                    factoryDirectory = args[++index];
                    break;
                case "--cancel-after-ms" when index + 1 < args.Length:
                    cancellationDelay = int.Parse(args[++index], CultureInfo.InvariantCulture);
                    if (cancellationDelay < 0)
                        throw new ArgumentException("Cancellation delay must be nonnegative.");
                    break;
                case "--portable-assembly" when index + 1 < args.Length:
                    portableAssembly = args[++index];
                    break;
                case "--generator-assembly" when index + 1 < args.Length:
                    generatorAssembly = args[++index];
                    break;
                case "--profile" when index + 1 < args.Length:
                    profile = args[++index];
                    if (profile is not ("blog" or "typed-docs-quality" or "docs-api-verify"))
                        throw new ArgumentException("The profile must be blog, typed-docs-quality, or docs-api-verify.");
                    break;
                case "--size" when index + 1 < args.Length:
                    pageCount = int.Parse(args[++index], CultureInfo.InvariantCulture);
                    break;
                case "--output" when index + 1 < args.Length:
                    outputPath = args[++index];
                    break;
                case "--scenario" when index + 1 < args.Length:
                    scenario = args[++index].ToLowerInvariant();
                    if (scenario is not ("all" or "clean" or "warm-cache" or "no-op" or "single-page-change" or "layout-change"))
                        throw new ArgumentException("Unknown site scenario.", nameof(args));
                    break;
                case "--smoke":
                    smoke = true;
                    break;
                case "--mode" when index + 1 < args.Length:
                    mode = args[++index].ToLowerInvariant();
                    if (mode is not ("site" or "engine" or "all" or "generator" or "acceptance" or "agent-ready"))
                        throw new ArgumentException("The mode must be site, engine, all, generator, acceptance, or agent-ready.", nameof(args));
                    break;
                case "--warmup" when index + 1 < args.Length:
                    warmup = int.Parse(args[++index], CultureInfo.InvariantCulture);
                    break;
                case "--iterations" when index + 1 < args.Length:
                    iterations = int.Parse(args[++index], CultureInfo.InvariantCulture);
                    break;
                case "--engine-output" when index + 1 < args.Length:
                    engineOutput = args[++index];
                    break;
                case "--help":
                case "-h":
                    Console.WriteLine("Usage: LithoSharp.Performance [--size 100|1000|5000|10000] [--output path] [--smoke] [--profile blog|typed-docs-quality|docs-api-verify] [--mode site|engine|all|generator|acceptance|agent-ready] [--generator-assembly path] [--portable-assembly path] [--scenario all|clean|warm-cache|no-op|single-page-change|layout-change] [--warmup N] [--iterations N] [--engine-output path] [--acceptance-family editor|yaml|images|site|factory] [--cancel-after-ms N] [--factory-assembly path --factory-directory path]");
                    Environment.Exit(0);
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete argument '{args[index]}'.");
            }
        }

        if (warmup < 0 || iterations < 1)
            throw new ArgumentException("Warmup must be >= 0 and iterations must be >= 1.", nameof(args));

        return new BenchmarkArguments
        {
            PageCount = pageCount,
            OutputPath = outputPath,
            Smoke = smoke,
            Mode = mode,
            Scenario = scenario,
            Warmup = warmup,
            Iterations = iterations,
            EngineOutputPath = engineOutput,
            Profile = profile,
            GeneratorAssembly = generatorAssembly,
            PortableAssembly = portableAssembly,
            AcceptanceFamily = acceptanceFamily,
            CancellationDelayMilliseconds = cancellationDelay,
            FactoryAssembly = factoryAssembly,
            FactoryDirectory = factoryDirectory
        };
    }
}
