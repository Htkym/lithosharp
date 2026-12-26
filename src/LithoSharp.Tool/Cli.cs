namespace LithoSharp.Tool;

internal static partial class Cli
{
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
          lithosharp mcp [project-or-dist] [--max-tokens 4000] [--allow-compile]
          lithosharp api-diff [project] --baseline file [--current file] [--format text|json|sarif|markdown] [--fail-on-breaking]
          lithosharp test-examples [project] [--filter glob] [--timeout-seconds 30] [-c Release] [--format text|json|sarif] (executes selected trusted examples and tests)
          lithosharp build [project] [--no-restore] [--no-build] [--verify-hashes] [-o directory] [--dry-run] [--state-dir path] [--emit-deploy-manifest path] [--format text|json|sarif] [-c configuration]
          lithosharp serve [project] [-o directory] [--port number] [--host address] [--format text|json] [--control-stdin] [-c configuration]
          lithosharp verify-dist -o directory --base-url url [--format text|json|sarif] [--http] [--baseline file --require-publication-compatibility --site-id id] [--allow-removals file] [--exclude-output path] (reads existing output; public HTTP only with --http; no generation or cache writes)
          lithosharp verify-dist -o directory --base-url url --site-id id --initialize-baseline file (explicit create-only baseline initialization after verified publication)
          lithosharp okf <inspect|validate|export> --input bundle-directory [--format text|json|sarif] [--as-of offset-datetime] [--strict-lint] [--base-url url] [--max-files count] [--max-discovery-entries count] [--max-file-bytes bytes] [--max-bundle-bytes bytes] [--output new-export-directory] (standalone bundle read; no project or computation execution)
          lithosharp translation <status|verify|record> [project-or-dir] [--source-locale en] [--target-locale ja] [--ledger path] [--strict] [--format text|json|sarif]
          lithosharp proofread <markdown-file-or-dir> [--git-diff base-ref] --python executable --yomiyasu lint-script [--profile id] [--protect identifier] [--format text|json|sarif] [--preview segment:start:length --replacement text] (explicit optional Yomiyasu execution; diagnostics and edit previews only)
          lithosharp preview-csharp-rename --source caller.cs --reference metadata.dll --type metadata-type --member member --new-name identifier [--define symbol] [--format json] (explicit Roslyn caller preview; no project evaluation, generated-source edits or file writes)
          lithosharp inspect [project] [--format text|json|sarif] [-c configuration]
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

    internal static string? RequestedFormat(IReadOnlyList<string> args)
    {
        for (var i = 1; i + 1 < args.Count; i++)
            if (args[i] is "--format" or "-f")
                return args[i + 1];
        return null;
    }

    internal static CommandOptions Parse(IReadOnlyList<string> args, string command)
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
                "--baseline" or "--current" or "--fail-on-breaking" when command == "api-diff" => argument[2..],
                "--filter" or "--timeout-seconds" when command == "test-examples" => argument[2..],
                "--no-restore" => "no-restore",
                "--no-build" when command == "build" => "no-build",
                "--verify-hashes" => "verify-hashes",
                "--state-dir" => "state-dir",
                "--emit-deploy-manifest" => "emit-deploy-manifest",
                "--dry-run" => "dry-run",
                "--output" => "output",
                "--configuration" => "configuration",
                "--format" => "format",
                "--port" => "port",
                "--host" => "host",
                "--open" => "open",
                "--control-stdin" => "control-stdin",
                "--max-tokens" when command == "mcp" => "max-tokens",
                "--allow-compile" when command == "mcp" => "allow-compile",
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
            else if (values.ContainsKey(key))
                throw new CliUsageException($"Duplicate option '{argument}'.");
            else if ((command == "mcp" && key is not ("allow-compile" or "max-tokens"))
                || (command == "api-diff" && key is not ("baseline" or "current" or "format" or "fail-on-breaking"))
                || (command == "test-examples" && key is not ("filter" or "timeout-seconds" or "configuration" or "format"))
                || (command != "serve" && key is "open" or "port" or "host" or "control-stdin")
                || (command == "serve" && key is "dry-run" or "emit-deploy-manifest"))
                throw new CliUsageException($"Option '{argument}' does not apply to {command}.");
            else if (key == "verify-hashes" && command != "build")
                throw new CliUsageException("--verify-hashes requires build.");
            else if (key is "allow-compile" or "fail-on-breaking" or "open" or "control-stdin" or "dry-run" or "no-restore" or "no-build" or "verify-hashes")
                values[key] = null;
            else if (++index >= args.Count || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                throw new CliUsageException($"Option '{argument}' requires a value.");
            else
                values[key] = args[index];
        }
        if (values.TryGetValue("format", out var format) && format is not ("json" or "text")
            && (format != "sarif" || command == "serve") && (format != "markdown" || command != "api-diff"))
            throw new CliUsageException($"Unsupported output format '{format}' for {command}.");
        if (command == "inspect" && values.ContainsKey("emit-deploy-manifest"))
            throw new CliUsageException("inspect cannot emit a deploy manifest.");
        return new CommandOptions(project, values);
    }
}
