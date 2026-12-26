using LithoSharp.Diagnostics;
using LithoSharp.Quality;
using System.Diagnostics;
using System.Runtime;
using System.Text.Json.Nodes;
using LithoSharp.Internal;

namespace LithoSharp.Tool;

internal interface IProjectSite
{
    Guid Id { get; }
    string? CoreVersion { get; }
    Task<DocsSite> CreateAsync(bool rebuild, CancellationToken token, string? assembly = null,
        IReadOnlySet<string>? addedMarkdown = null);
}

internal sealed class FactoryOutput : IDisposable
{
    private readonly TextWriter original = Console.Out;

    internal FactoryOutput() => Console.SetOut(Console.Error);

    public void Dispose() => Console.SetOut(original);
}

internal static class SiteCommands
{
    internal static BuildRequest? Resolve(CommandOptions options)
    {
        var path = Path.GetFullPath(options.Project ?? ".");
        if (Directory.Exists(path))
        {
            path = Path.Combine(path, "lithosharp.json");
            if (!File.Exists(path))
                return null;
        }
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return null;
        if (options.Has("dry-run") && options.Has("emit-deploy-manifest"))
            throw new CliUsageException("--dry-run cannot emit a deploy manifest.");
        return new(path, Full("output"), Full("state-dir"), Full("emit-deploy-manifest"), options.Has("dry-run"),
            VerifyHashes: options.Has("verify-hashes"), NoBuild: options.Has("no-build"));

        string? Full(string key) => options.Value(key) is { } value ? Path.GetFullPath(value) : null;
    }

    internal static int Init(string[] args)
    {
        if (args.Length > 1)
            throw new CliUsageException("Usage: lithosharp init [directory]");
        var root = Path.GetFullPath(args.FirstOrDefault() ?? ".");
        var config = Path.Combine(root, "lithosharp.json");
        var page = Path.Combine(root, "content", "welcome.md");
        if (Path.Exists(config) || Path.Exists(page))
            throw new IOException($"A guide already exists in '{root}'.");
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        using var settings = new FileStream(config, FileMode.CreateNew);
        settings.Write("""
            {
              "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
              "site": { "title": "My guide", "baseUrl": "https://example.com/", "language": "en" },
              "template": { "enableHeaderSearch": true, "showTopicCards": true }
            }
            """u8);
        using var welcome = new FileStream(page, FileMode.CreateNew);
        welcome.Write("# Welcome\n\n## First steps\n\nEdit this Markdown file and run lithosharp build.\n"u8);
        Console.WriteLine(config);
        return 0;
    }

    internal static async Task<int> RunAsync(BuildRequest request, string command, CommandOptions options, CancellationToken token, IProjectSite? project = null)
    {
        if (command == "serve")
            return await DevServer.PreviewAsync(request, options, token, project);
        if (command == "inspect")
            request = request with { DryRun = true };
        if (project is not null)
            request = request with { Definition = await project.CreateAsync(false, token) };
        BuildOutput result;
        var format = options.Value("format");
        var plan = format == "json" ? new JsonArray() : null;
        await using var mdx = new Mdx.MdxRenderer();
        var reserved = false;
        var build = new SiteBuild(mdx: mdx)
        {
#if NATIVE_CLI
            GenerationStarted = () =>
            {
                const long budget = 64L << 20;
                if (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 8 * budget)
                    return;
                try
                {
                    reserved = GC.TryStartNoGCRegion(budget, 8L << 20, disallowFullBlockingGC: true);
                }
                catch (Exception error) when (error is ArgumentOutOfRangeException or InvalidOperationException)
                {
                    reserved = false;
                }
            },
#endif
            SourceRoute = plan is null ? null : (root, source, route) => plan.Add((JsonNode)new JsonObject
            {
                ["inputs"] = new JsonArray(
                    new JsonObject { ["key"] = "content.inputRoot", ["value"] = root },
                    new JsonObject { ["key"] = "content.sourcePath", ["value"] = source }),
                ["artifacts"] = new JsonArray(new JsonObject
                {
                    ["path"] = route.RelativeOutputPath,
                    ["publicPath"] = route.PublicPath
                })
            })
        };
        try
        {
            using var redirect = project is not null && format is "json" or "sarif" ? new FactoryOutput() : null;
            result = await build.RunAsync(request, token);
        }
        finally
        {
            if (reserved && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
            {
                try
                {
                    GC.EndNoGCRegion();
                }
                catch (InvalidOperationException) when (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
                {
                }
            }
        }
        if (format is "json" or "sarif")
        {
            var diagnostics = BuildDiagnostics.Read(string.Join('\n', result.Warnings), SiteDiagnosticSeverity.Warning);
            if (format == "sarif")
            {
                Console.WriteLine(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Sarif));
                return 0;
            }
            var response = Envelope(true, 0, diagnostics);
            response["outputDirectory"] = result.Directory;
            response["siteBasePath"] = result.BasePath;
            response["cached"] = result.Cached;
            if (plan is { Count: > 0 })
            {
                response["projectCoreVersion"] = project is null
                    ? typeof(DocsSite).Assembly.GetName().Version?.ToString() : project.CoreVersion;
                response["buildPlan"] = plan;
            }
            response["generatedFiles"] = new JsonArray(result.Files.Select(x => (JsonNode?)x).ToArray());
            Console.WriteLine(response.ToJsonString());
        }
        else
        {
            foreach (var warning in result.Warnings)
                Console.Error.WriteLine(warning);
            var action = request.DryRun ? "Validated" : result.Cached ? "Up to date" : "Published";
            Console.WriteLine($"{action}: {result.Files.Length} files in {result.Directory}");
        }
        return 0;
    }

    internal static string Message(Exception e) => e is AggregateException a
        ? string.Join(Environment.NewLine, a.Flatten().InnerExceptions.Select(x => x.Message).Order(StringComparer.Ordinal))
        : e.Message;

    internal static JsonObject Envelope(bool success, int exitCode, IEnumerable<SiteDiagnostic>? diagnostics = null)
    {
        var data = diagnostics is null ? new JsonObject { ["diagnostics"] = new JsonArray() }
            : JsonNode.Parse(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Json))!.AsObject();
        data["schemaVersion"] = ToolingContracts.CurrentSchemaVersion;
        data["success"] = success;
        data["exitCode"] = exitCode;
        return data;
    }

    internal static int Error(Exception e, string? format)
    {
        var code = e is CliUsageException or ProjectCompilationException ? 2 : 1;
        IReadOnlyList<SiteDiagnostic> diagnostics = e switch
        {
            CliUsageException => [],
            ProjectCompilationException { Diagnostics.Count: > 0 } compilation => compilation.Diagnostics,
            _ => BuildDiagnostics.Read(Message(e))
        };
        if (format == "sarif")
        {
            Console.WriteLine(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Sarif));
            return code;
        }
        var response = Envelope(false, code, diagnostics);
        response["error"] = Message(e);
        Console.WriteLine(response.ToJsonString());
        return code;
    }

    internal static async Task<int> ManagedAsync(string[] args, CancellationToken token)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "managed", "LithoSharp.Tool.dll");
        if (!File.Exists(dll))
            throw new CliUsageException("The managed LithoSharp companion is required for this command.");
        var start = new ProcessStartInfo("dotnet") { ArgumentList = { dll }, UseShellExecute = false };
        foreach (var argument in args)
            start.ArgumentList.Add(argument);
        ChildProcess.Configure(start);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the managed tool.");
        await ChildProcess.WaitForExitOrKillTreeAsync(process, token);
        return process.ExitCode;
    }
}
