using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Security.Cryptography;
using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;
using LithoSharp.Mdx;
using LithoSharp.Quality;

namespace LithoSharp.Tool;

internal static class PreflightCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? project = null;
        var inputs = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith('-'))
            {
                if (project is not null)
                    throw new CliUsageException("Specify one project.");
                project = args[i];
                continue;
            }
            var name = args[i];
            if (name is not ("--mode" or "--input" or "--format" or "--configuration" or "--worker-directory" or "--node-executable") || ++i >= args.Length)
                throw new CliUsageException($"Unknown or incomplete preflight option '{name}'.");
            if (name == "--input")
                inputs.Add(Path.GetFullPath(args[i]));
            else if (!options.TryAdd(name, args[i]))
                throw new CliUsageException($"Option '{name}' was specified more than once.");
        }
        var mode = options.GetValueOrDefault("--mode") switch
        {
            "static" or "static-inputs" => "static-inputs",
            "trusted" or "trusted-catalog" => "trusted-catalog",
            _ => throw new CliUsageException("Preflight requires --mode static or --mode trusted."),
        };
        var format = options.GetValueOrDefault("--format", "text");
        if (format is not ("text" or "json" or "sarif"))
            throw new CliUsageException("Preflight format must be text, json or sarif.");
        if (mode == "static-inputs" && (inputs.Count == 0 || project is not null))
            throw new CliUsageException("Static preflight requires explicit --input files and accepts no project.");
        if (mode == "trusted-catalog" && project is null)
            throw new CliUsageException("Trusted preflight requires an explicit project.");

        var nodeExecutable = options.GetValueOrDefault("--node-executable", "node");
        if (string.IsNullOrWhiteSpace(nodeExecutable))
            throw new CliUsageException("Preflight --node-executable must not be empty.");
        var source = await InspectInputsAsync(inputs, options.GetValueOrDefault("--worker-directory"), nodeExecutable, cancellationToken);
        if (mode == "static-inputs" || !source.Report.Succeeded)
            return Print(SourceResponse(source), format);
        project = ProjectCompiler.ResolveProject(project);
        var root = SiteFiles.CreateTemporaryDirectory("lithosharp-preflight-compiler-");
        try
        {
            string assembly;
            try
            {
                assembly = await ProjectCompiler.BuildAsync(project, options.GetValueOrDefault("--configuration", "Debug"),
                    cancellationToken, logToStandardError: true, compilerErrorLog: Path.Combine(root, "compiler.sarif"));
            }
            catch (ProjectCompilationException exception)
            {
                return Print(WithSourceMetadata(new HostResponse
                {
                    ExitCode = 1,
                    Diagnostics = FactoryHost.ToHostDiagnostics(exception.Diagnostics),
                    Error = exception.Message,
                    Preflight = new("trusted-catalog", "compiler", ["Factory and render were not invoked."])
                }, source.Sources), format);
            }
            // Re-read selected files after compilation; an earlier source snapshot is not
            // authorization to invoke a factory against newly invalid input.
            source = await InspectInputsAsync(inputs, options.GetValueOrDefault("--worker-directory"), nodeExecutable, cancellationToken);
            if (!source.Report.Succeeded)
                return Print(SourceResponse(source), format);
            await using var host = new FactoryHost(project, options.GetValueOrDefault("--configuration", "Debug"), true);
            HostResponse response;
            try
            {
                var site = await host.CreateAsync(false, cancellationToken, assembly);
                var pages = site.Pages.Select(page => ContentLoader.Load(page.Path, page.Markdown, cancellationToken, page.Title))
                    .OfType<GuidePage>().ToArray();
                _ = new RouteGraph(site, pages);
                response = new HostResponse
                {
                    Success = true,
                    Diagnostics = FactoryHost.ToHostDiagnostics(source.Report.Diagnostics),
                    Preflight = new("trusted-catalog", "catalog", ["Rendering and output checks run during build."])
                };
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                response = new HostResponse
                {
                    ExitCode = 1,
                    Error = error.Message,
                    Diagnostics = [new("LSC7001", "Error", error.Message, project, null)],
                    Preflight = new("trusted-catalog", "factory", ["Render was not invoked."])
                };
            }
            return Print(WithSourceMetadata(response, source.Sources), format);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
    private static async Task<(SitePreflightReport Report, HostPreflightSource[] Sources)> InspectInputsAsync(IReadOnlyList<string> inputs, string? workerDirectory, string nodeExecutable, CancellationToken cancellationToken)
    {
        var diagnostics = new List<SiteDiagnostic>();
        var sources = new List<HostPreflightSource>();
        await using var mdx = new MdxInspectionSession(new MdxOptions(Directory.GetCurrentDirectory(), workerDirectory) { NodeExecutable = nodeExecutable });
        foreach (var input in inputs.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? hash = null;
            var readState = "NotRead";
            var analysisState = "NotRun";
            try
            {
                var bytes = await File.ReadAllBytesAsync(input, cancellationToken);
                hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                readState = "Read";
                var text = new UTF8Encoding(false, true).GetString(bytes);
                readState = "Utf8";
                // UTF-8 BOM is transport metadata, not a front matter character.
                if (text.Length > 0 && text[0] == '\uFEFF')
                    text = text[1..];
                if (Path.GetExtension(input).Equals(".mdx", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.AddRange((await mdx.AnalyzeAsync(input, text, cancellationToken: cancellationToken)).Diagnostics);
                    analysisState = "Inspected";
                }
                else if (Path.GetExtension(input).Equals(".md", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.AddRange(SitePreflight.InspectMarkdown(input, text, cancellationToken).Diagnostics);
                    analysisState = "Inspected";
                }
                else
                {
                    analysisState = "Unsupported";
                    diagnostics.Add(new("LSC7001", SiteDiagnosticSeverity.Error, "Preflight accepts explicit .md or .mdx inputs.", new SiteSourceLocation(input)));
                }
            }
            catch (SiteBuildExtensionException exception)
            {
                analysisState = "Failed";
                diagnostics.AddRange(exception.Diagnostics);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                diagnostics.Add(new("LSC7001", SiteDiagnosticSeverity.Error, exception.Message, new SiteSourceLocation(input)));
            }
            sources.Add(new(input, hash, readState, analysisState));
        }
        return (SitePreflight.FromDiagnostics(diagnostics), sources.ToArray());
    }
    private static HostResponse SourceResponse((SitePreflightReport Report, HostPreflightSource[] Sources) source) => WithSourceMetadata(new()
    {
        Success = source.Report.Succeeded,
        ExitCode = source.Report.Succeeded ? 0 : 1,
        Diagnostics = FactoryHost.ToHostDiagnostics(source.Report.Diagnostics),
        Preflight = new(source.Report.Mode, source.Report.Stage, source.Report.DeferredReasons.ToArray()),
    }, source.Sources);
    private static HostResponse WithSourceMetadata(HostResponse response, HostPreflightSource[] sources) => response with
    {
        Preflight = response.Preflight is null ? null : response.Preflight with
        {
            Sources = sources,
            SourceCoverage = sources.Length == 0 ? "NotRun" : sources.All(source => source.AnalysisState == "Inspected") ? "Inspected" : "Incomplete",
        },
    };
    private static int Print(HostResponse response, string format)
    {
        if (format is "json" or "sarif")
            Console.WriteLine(FormatMachineOutput(response, format));
        else
        {
            Console.WriteLine($"Preflight {response.Preflight?.Mode}/{response.Preflight?.Stage}: {(response.Success ? "no Error" : "failed")}");
            foreach (var d in response.Diagnostics)
                Console.WriteLine($"{d.Id} {d.Severity}: {d.Message}");
            foreach (var deferred in response.Preflight?.DeferredReasons ?? [])
                Console.WriteLine($"Deferred: {deferred}");
            if (response.Error is not null)
                Console.Error.WriteLine(response.Error);
        }
        return response.ExitCode;
    }

    internal static string FormatMachineOutput(HostResponse response, string format)
    {
        if (format == "json")
            return JsonSerializer.Serialize(response, JsonOptions);
        if (format != "sarif")
            throw new ArgumentOutOfRangeException(nameof(format));
        var diagnostics = response.Diagnostics.Select(d => new SiteDiagnostic(d.Id, Enum.Parse<SiteDiagnosticSeverity>(d.Severity), d.Message,
            d.File is null ? null : new SiteSourceLocation(d.File, d.Line, d.Column, d.EndLine, d.EndColumn), d.Category,
            (d.RelatedLocations ?? []).Select(r => new SiteSourceLocation(r.File, r.Line, r.Column, r.EndLine, r.EndColumn)))
        { MappingPrecision = d.MappingPrecision });
        var sarif = JsonNode.Parse(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Sarif))!;
        sarif["runs"]![0]!["properties"] = JsonSerializer.SerializeToNode(response.Preflight, JsonOptions);
        return sarif.ToJsonString(JsonOptions);
    }
}

internal sealed record HostPreflightReport(string Mode, string Stage, string[] DeferredReasons)
{
    // These are phase snapshots, even when every selected input was inspected.
    public string Coverage => "Partial";
    public string SourceCoverage { get; init; } = "NotRun";
    public HostPreflightSource[] Sources { get; init; } = [];
    public HostPreflightRuleVersion[] RuleVersion { get; init; } =
    [
        Identity(typeof(PreflightCommand).Assembly), Identity(typeof(SitePreflight).Assembly),
        Identity(typeof(MdxInspectionSession).Assembly), Identity(typeof(Syntamark.MarkdownParser).Assembly),
    ];
    public string[] UnverifiedRuleSources { get; init; } = ["Selected MDX worker and dependencies", "Factory and catalog extension code"];
    private static HostPreflightRuleVersion Identity(Assembly assembly) => new(assembly.GetName().Name!,
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        assembly.ManifestModule.ModuleVersionId.ToString("D"));
}
internal sealed record HostPreflightSource(string File, string? SourceHash, string ReadState, string AnalysisState);
internal sealed record HostPreflightRuleVersion(string Implementation, string? InformationalVersion, string ModuleVersionId);
