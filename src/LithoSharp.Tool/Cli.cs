namespace LithoSharp.Tool;

internal static class Cli
{

    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args[0] == "capabilities")
            return CapabilitiesCommand.Run(args[1..]);
        if (args[0] == "verify-dist")
            return await CheckOutputCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "okf")
            return await OkfCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "proofread")
            return await ProofreadCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "preview-csharp-rename")
            return await CSharpRenameCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "preflight")
            return await PreflightCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] is "snapshot" or "extract-translations" or "restore-mdx")
            return await ContentCommands.RunAsync(args, cancellationToken);
        if (args[0] == "migrate" && args.Length > 1 && args[1] == "docusaurus")
            return await ContentCommands.RunAsync(args, cancellationToken);

        if (args[0] is not ("build" or "inspect" or "serve"))
            throw new CliUsageException($"Unknown command '{args[0]}'.");
        var options = CommandOptions.Parse(args[1..]);
        var project = ProjectCompiler.ResolveProject(options.Project);
        var dryRun = options.Has("dry-run") || args[0] == "inspect";
        if (dryRun && options.Has("emit-deploy-manifest"))
            throw new CliUsageException("--dry-run cannot emit a deploy manifest.");
        using var host = new FactoryHost(project, options.Value("configuration") ?? "Release", options.Value("format") == "json", options.Has("no-restore"));
        var request = new BuildRequest(project, Full("output"), Full("state-dir"), Full("emit-deploy-manifest"), dryRun);
        return await SiteCommands.RunAsync(request, args, cancellationToken, host);

        string? Full(string key) => options.Value(key) is { } value ? Path.GetFullPath(value) : null;
    }

    internal static void PrintHelp() => Console.WriteLine(
        """
        LithoSharp static site tool

        Commands:
          lithosharp capabilities [-f json] (tool, core, contract and capability report; never evaluates a project)
          lithosharp snapshot <source> <destination> <version>
          lithosharp extract-translations <source>
          lithosharp restore-mdx <worker-directory> [--allow-scripts]
          lithosharp migrate docusaurus <source> [--output directory] [--expected-routes file] [--base-url url] [--default-locale locale] [--source-version version] [--source-base-path path] [--compare-normalized-pages] (exit 0 done, 1 failure, 3 unconvertible)
          lithosharp init [directory]
          lithosharp lsp
          lithosharp build [project] [--no-restore] [-o directory] [--dry-run] [--state-dir path] [--emit-deploy-manifest path] [-c configuration]
          lithosharp serve [project] [-o directory] [--port number] [--host address] [--format text|json] [--control-stdin] [-c configuration]
          lithosharp verify-dist -o directory --base-url url [--format text|json|sarif] [--http] [--baseline file --require-publication-compatibility --site-id id] [--allow-removals file] [--exclude-output path] (reads existing output; public HTTP only with --http; no generation or cache writes)
          lithosharp verify-dist -o directory --base-url url --site-id id --initialize-baseline file (explicit create-only baseline initialization after verified publication)
          lithosharp okf <inspect|validate|export> --input bundle-directory [--format text|json|sarif] [--as-of offset-datetime] [--strict-lint] [--base-url url] [--max-files count] [--max-discovery-entries count] [--max-file-bytes bytes] [--max-bundle-bytes bytes] [--output new-export-directory] (standalone bundle read; no project or computation execution)
          lithosharp proofread <markdown-file> --python executable --yomiyasu lint-script [--profile id] [--protect identifier] [--format text|json|sarif] [--preview segment:start:length --replacement text] (explicit optional Yomiyasu execution; diagnostics and edit previews only)
          lithosharp preview-csharp-rename --source caller.cs --reference metadata.dll --type metadata-type --member member --new-name identifier [--define symbol] [--format json] (explicit Roslyn caller preview; no project evaluation, generated-source edits or file writes)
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
                "--no-restore" => "no-restore",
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
            else if (key is "clean" or "open" or "control-stdin" or "dry-run" or "no-restore")
                values[key] = null;
            else if (++index >= args.Count)
                throw new CliUsageException($"Option '{argument}' requires a value.");
            else
                values[key] = args[index];
        }
        return new CommandOptions(project, values);
    }
}
