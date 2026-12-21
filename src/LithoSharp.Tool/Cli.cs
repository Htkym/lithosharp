using System.Diagnostics;
using System.Text.Json;
using LithoSharp.Internal;

namespace LithoSharp.Tool;

internal static class Cli
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions JsonLineOptions = new(JsonOptions) { WriteIndented = false };

    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }
        if (args[0] == "--version")
        {
            Console.WriteLine(typeof(Cli).Assembly.GetName().Version?.ToString(3));
            return 0;
        }
        if (args[0] == "new")
            return await NewAsync(args[1..], cancellationToken);
        if (args[0] == "capabilities")
            return CapabilitiesCommand.Run(args[1..]);
        if (args[0] == "check-output")
            return await CheckOutputCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "okf")
            return await OkfCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "proofread")
            return await ProofreadCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "preview-csharp-rename")
            return await CSharpRenameCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "cache")
            return CacheCommand.Run(args[1..]);
        if (args[0] == "markdown-compat")
            return MarkdownCompatCommand.Run(args[1..]);
        if (args[0] == "preflight")
            return await PreflightCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "migrate" && args.Length > 1 && args[1] == "testing")
            return await TestingMigrationCommand.RunAsync(args[2..], cancellationToken);
        if (args[0] is "snapshot" or "extract-translations" or "restore-mdx" or "migrate-docusaurus")
            return await ContentCommands.RunAsync(args, cancellationToken);
        if (args[0] == "migrate" && args.Length > 1 && args[1] == "docusaurus")
            return await ContentCommands.RunAsync(args, cancellationToken);

        var options = CommandOptions.Parse(args[1..]);
        var project = ProjectCompiler.ResolveProject(options.Project);
        var configuration = options.Value("configuration") ?? "Debug";
        if (args[0] == "serve")
            return await DevServer.RunAsync(project, configuration, options, cancellationToken);
        if (args[0] is not ("build" or "check" or "clean" or "inspect"))
            throw new CliUsageException($"Unknown command '{args[0]}'.");

        var format = options.Value("format") ?? "text";
        var machineOutput = format == "json" || args[0] == "check" && format == "sarif";
        var assembly = await ProjectCompiler.BuildAsync(project, configuration, cancellationToken, machineOutput);
        var temporaryRoot = args[0] == "check"
            ? SiteGenerator.CreateTemporaryDirectory("lithosharp-check-")
            : null;
        var temporaryOutput = temporaryRoot is null ? null : Path.Combine(temporaryRoot, "output");
        try
        {
            var response = await RunHostAsync(assembly, project, args[0], options, temporaryOutput, cancellationToken);
            PrintResponse(args[0], format, response);
            return response.ExitCode;
        }
        finally
        {
            if (temporaryRoot is not null && Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    internal static bool WantsMachineOutput(string[] args)
    {
        if (args.Length == 0 || args[0] == "__host")
            return false;
        if (args[0] is "migrate-docusaurus" or "migrate" or "extract-translations" or "preview-csharp-rename")
            return true;
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] is "-f" or "--format" && index + 1 < args.Length)
                return args[index + 1] is "json" or "sarif";
        }
        return false;
    }

    internal static void WriteErrorEnvelope(int exitCode, string error, bool jsonLine) =>
        Console.WriteLine(JsonSerializer.Serialize(new HostResponse
        {
            Success = false,
            ExitCode = exitCode,
            Error = error,
        }, jsonLine ? JsonLineOptions : JsonOptions));

    internal static async Task<HostResponse> RunHostAsync(
        string assembly, string project, string command, CommandOptions options,
        string? forcedOutput, CancellationToken cancellationToken)
    {
        var responsePath = Path.Combine(Path.GetTempPath(), $"lithosharp-response-{Guid.NewGuid():N}.json");
        var start = ProjectCompiler.SelfStartInfo();
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.ArgumentList.Add("__host");
        Add("--assembly", assembly);
        Add("--project", Path.GetDirectoryName(project)!);
        Add("--command", command);
        Add("--response", responsePath);
        Add("--format", options.Value("format") ?? "text");
        var output = forcedOutput ?? options.Value("output");
        if (output is not null)
            Add("--output", Path.GetFullPath(output, Directory.GetCurrentDirectory()));
        if (options.Has("clean"))
            start.ArgumentList.Add("--clean");
        ChildProcess.Configure(start, killOnParentExit: true);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the LithoSharp site host.");
            using var outputDrain = ChildProcess.CreateOutputDrain();
            var outputToken = outputDrain?.Token ?? CancellationToken.None;
            var stdout = ChildProcess.CaptureOutputAsync(process.StandardOutput, outputToken);
            var stderr = ChildProcess.CaptureOutputAsync(process.StandardError, outputToken);
            try
            {
                await ChildProcess.WaitForExitOrKillTreeAsync(process, cancellationToken);
            }
            finally
            {
                await ChildProcess.FinishOutputAsync(outputDrain, Task.WhenAll(stdout, stderr));
            }
            if (outputDrain is not null)
                cancellationToken.ThrowIfCancellationRequested();
            var capturedOutput = await stdout;
            var capturedError = await stderr;
            var selectedFormat = options.Value("format") ?? "text";
            var machineOutput = selectedFormat == "json" || command == "check" && selectedFormat == "sarif";
            if (!string.IsNullOrWhiteSpace(capturedOutput))
                (machineOutput ? Console.Error : Console.Out).Write(capturedOutput);
            if (!string.IsNullOrWhiteSpace(capturedError))
                Console.Error.Write(capturedError);
            if (!File.Exists(responsePath))
                throw new InvalidOperationException($"The site host exited with code {process.ExitCode} without a response.");
            return JsonSerializer.Deserialize<HostResponse>(await File.ReadAllTextAsync(responsePath, cancellationToken), JsonOptions)
                ?? throw new InvalidOperationException("The site host returned an empty response.");
        }
        finally
        {
            File.Delete(responsePath);
        }

        void Add(string name, string value)
        {
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(value);
        }
    }

    private static void PrintResponse(string command, string format, HostResponse response)
    {
        if (command == "check" && format is "json" or "sarif")
        {
            Console.WriteLine(response.DiagnosticsText);
            if (!response.Success && !string.IsNullOrWhiteSpace(response.Error))
                Console.Error.WriteLine(response.Error);
            return;
        }
        if (format == "json" || command == "inspect" && format != "text")
        {
            Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
            return;
        }
        if (!string.IsNullOrWhiteSpace(response.DiagnosticsText))
            Console.WriteLine(response.DiagnosticsText);
        if (!response.Success)
        {
            if (!string.IsNullOrWhiteSpace(response.Error))
                Console.Error.WriteLine(response.Error);
            return;
        }
        if (command == "clean")
        {
            Console.WriteLine($"Removed {response.RemovedFiles.Length} owned artifact(s).");
            return;
        }
        if (response.BuildReport is { } report)
            Console.WriteLine($"{command} succeeded: {report.CacheHitCount} cache hit(s), {report.CacheMissCount} cache miss(es). Output: {response.OutputDirectory}");
        if (command == "inspect")
            PrintInspection(response);
    }

    private static void PrintInspection(HostResponse response)
    {
        foreach (var extension in response.Extensions)
            Console.WriteLine(JsonSerializer.Serialize(extension, JsonOptions));
        foreach (var node in response.BuildPlan)
        {
            var report = response.BuildReport?.Nodes.FirstOrDefault(item => item.Id == node.Id);
            Console.WriteLine($"{node.Id} [{(report?.CacheHit == true ? "hit" : "miss")}]"
                + (report?.CacheMissReason is null ? "" : $" {report.CacheMissReason}"));
            foreach (var artifact in node.Artifacts)
                Console.WriteLine($"  {artifact.PublicPath} -> {artifact.Path} ({artifact.Id})");
            foreach (var dependency in node.Dependencies)
                Console.WriteLine($"  depends on {dependency}");
        }
    }

    private static async Task<int> NewAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is not ("docs" or "blog" or "empty" or "mdx"))
            throw new CliUsageException("Usage: lithosharp new <docs|blog|empty|mdx> [name] [-o directory]");
        var forwarded = new List<string> { "new", $"lithosharp-{args[0]}" };
        var remainder = args[1..];
        if (remainder.Length > 0 && !remainder[0].StartsWith('-'))
        {
            forwarded.Add("--name");
            forwarded.Add(remainder[0]);
            remainder = remainder[1..];
        }
        forwarded.AddRange(remainder);
        var result = await ProjectCompiler.RunDotNetAsync(forwarded, cancellationToken);
        ProjectCompiler.WriteProcessOutput(result);
        return result.ExitCode;
    }

    private static void PrintHelp() => Console.WriteLine(
        """
        LithoSharp static site tool

        Commands:
          lithosharp capabilities [-f json] (tool, core, contract and capability report; never evaluates a project)
          lithosharp cache <info|clean> -o directory [--cache-dir directory] (explicit per-output cache usage or reclamation)
          lithosharp markdown-compat <markdown-file> [--advisory on|off] [--format text|json] [--project snapshot.json] (explicit Markdown compatibility check; same analysis as document inspection)
          lithosharp new <docs|blog|empty|mdx> [name] [-o directory]
          lithosharp snapshot <source> <destination> <version>
          lithosharp extract-translations <source>
          lithosharp restore-mdx <worker-directory> [--allow-scripts]
          lithosharp migrate-docusaurus <source> (read-only JSON report; never executes config) (exit 0 done, 1 failure, 3 unconvertible)
          lithosharp migrate testing --dry-run --source file.cs --reference baseline.dll [--source file.cs] [--reference baseline.dll] [--format json] (metadata-only JSON report; no edits or user project execution)
          lithosharp migrate docusaurus <source> [--output directory] [--expected-routes file] [--base-url url] [--default-locale locale] [--source-version version] [--source-base-path path] [--compare-normalized-pages] (exit 0 done, 1 failure, 3 unconvertible)
          lithosharp build [project] [-o directory] [--clean] [-c configuration]
          lithosharp serve [project] [-o directory] [--port number] [--host address] [--format text|json] [--control-stdin] [-c configuration]
          lithosharp check [project] [--format text|json|sarif] [-c configuration] (regenerates into temporary output)
          lithosharp check-output -o directory --base-url url [--format text|json|sarif] [--http] [--baseline file --require-publication-compatibility --site-id id] [--allow-removals file] [--exclude-output path] (reads existing output; public HTTP only with --http; no generation or cache writes)
          lithosharp check-output -o directory --base-url url --site-id id --initialize-baseline file (explicit create-only baseline initialization after verified publication)
          lithosharp okf <inspect|validate|export> --input bundle-directory [--format text|json|sarif] [--as-of offset-datetime] [--strict-lint] [--base-url url] [--max-files count] [--max-discovery-entries count] [--max-file-bytes bytes] [--max-bundle-bytes bytes] [--output new-export-directory] (standalone bundle read; no project or computation execution)
          lithosharp proofread <markdown-file> --python executable --yomiyasu lint-script [--profile id] [--protect identifier] [--format text|json] [--preview segment:start:length --replacement text] (explicit optional Yomiyasu execution; diagnostics and edit previews only)
          lithosharp preview-csharp-rename --source caller.cs --reference metadata.dll --type metadata-type --member member --new-name identifier [--define symbol] [--format json] (explicit Roslyn caller preview; no project evaluation, generated-source edits or file writes)
          lithosharp clean [project] [-o directory] [-c configuration]
          lithosharp inspect [project] [--format text|json] [-c configuration]
          lithosharp preflight --mode static --input file.md [--input file.mdx] [--format text|json|sarif] [--worker-directory directory]
          lithosharp preflight project.csproj --mode trusted [--input file.md] [--format text|json|sarif] [--configuration configuration]
        """);
}

internal sealed class CommandOptions
{
    private readonly Dictionary<string, string?> values;
    private CommandOptions(string? project, Dictionary<string, string?> values)
    {
        Project = project;
        this.values = values;
    }
    internal string? Project { get; }
    internal bool Has(string key) => values.ContainsKey(key);
    internal string? Value(string key) => values.GetValueOrDefault(key);

    internal static CommandOptions Parse(IReadOnlyList<string> args)
    {
        string? project = null;
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            var key = argument switch
            {
                "-o" => "output",
                "-c" => "configuration",
                "-f" => "format",
                "--state-dir" => "state-dir",
                "--emit-deploy-manifest" => "emit-deploy-manifest",
                "--dry-run" => "dry-run",
                "--output" => "output",
                "--configuration" => "configuration",
                "--format" => "format",
                "--port" => "port",
                "--host" => "host",
                "--clean" => "clean",
                "--open" => "open",
                "--cache-dir" => "cache-dir",
                "--control-stdin" => "control-stdin",
                _ => null,
            };
            if (key is null)
            {
                if (argument.StartsWith('-'))
                    throw new CliUsageException($"Unknown option '{argument}'.");
                if (project is not null)
                    throw new CliUsageException("Specify only one site project.");
                project = argument;
            }
            else if (key is "clean" or "open" or "control-stdin" or "dry-run")
                values[key] = null;
            else if (++index >= args.Count)
                throw new CliUsageException($"Option '{argument}' requires a value.");
            else
                values[key] = args[index];
        }
        return new CommandOptions(project, values);
    }
}
