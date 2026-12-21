using System.Diagnostics;
using System.Text.Json.Nodes;
using LithoSharp.Internal;

namespace LithoSharp.Tool;

internal interface IProjectSite
{
    Guid Id { get; }
    Task<DocsSite> CreateAsync(bool rebuild, CancellationToken token, string? assembly = null);
    ValueTask<bool> RoutesChangedAsync(CancellationToken token);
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
        return new(path, Full("output"), Full("state-dir"), Full("emit-deploy-manifest"), options.Has("dry-run"));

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

    internal static async Task<int> RunAsync(BuildRequest request, string[] args, CancellationToken token, IProjectSite? project = null)
    {
        var options = CommandOptions.Parse(args[1..]);
        if (args[0] == "serve")
            return await DevServer.PreviewAsync(request, options, token, project);
        if (args[0] == "inspect")
            request = request with { DryRun = true };
        if (project is not null)
            request = request with { Definition = await project.CreateAsync(false, token) };
        BuildOutput result;
        using (project is not null && options.Value("format") == "json" ? new FactoryOutput() : null)
            result = await new SiteBuild(mdx: new Mdx.MdxRenderer()).RunAsync(request, token);
        if (options.Value("format") == "json")
        {
            var response = Envelope(true, 0);
            response["outputDirectory"] = result.Directory;
            response["siteBasePath"] = result.BasePath;
            response["cached"] = result.Cached;
            response["generatedFiles"] = new JsonArray(result.Files.Select(x => (JsonNode?)x).ToArray());
            response["diagnostics"] = new JsonArray(result.Warnings.Select(w => (JsonNode)new JsonObject
            {
                ["id"] = "LMD101", ["severity"] = "Warning", ["message"] = w
            }).ToArray());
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

    internal static JsonObject Envelope(bool success, int exitCode) => new()
    {
        ["schemaVersion"] = ToolingContracts.CurrentSchemaVersion,
        ["success"] = success, ["exitCode"] = exitCode, ["diagnostics"] = new JsonArray()
    };

    internal static int Error(Exception e)
    {
        var code = e is CliUsageException or ProjectCompilationException ? 2 : 1;
        var response = Envelope(false, code);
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
