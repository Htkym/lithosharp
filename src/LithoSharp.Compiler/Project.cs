using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LithoSharp.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Compiler;

internal sealed record Project(CSharpCompilation Compilation, CSharpParseOptions Options, string AssemblyPath, GitSource? Git)
{
    internal static IEnumerable<string> Expand(string root, string[] entries)
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var input in entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input);
            var path = Path.GetFullPath(input, root);
            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(path);
                continue;
            }

            if (!path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Expected a .csproj or .slnx file: {path}");
            using var xml = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var projects = XDocument.Load(xml).Descendants("Project")
                .Select(node => (string?)node.Attribute("Path"))
                .OfType<string>().Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (projects.Length == 0)
                throw new InvalidDataException($"The solution contains no C# projects: {path}");
            foreach (var project in projects)
                paths.Add(Path.GetFullPath(project.Replace('\\', '/'), Path.GetDirectoryName(path)!));
        }
        return paths.Order(StringComparer.Ordinal);
    }

    internal static async Task<Project> Load(string path, CancellationToken token)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Project not found: {path}");
        var directory = Path.GetDirectoryName(path)!;
        var build = await Build();
        if (build.Properties.TargetFramework.Length == 0 && build.Properties.TargetFrameworks.Length != 0)
            build = await Build(build.Properties.TargetFrameworks.Split(';', StringSplitOptions.RemoveEmptyEntries).First());
        var properties = build.Properties;
        if (!File.Exists(properties.TargetPath))
            throw new InvalidDataException($"MSBuild did not produce an assembly for {path}.");
        if (!LanguageVersionFacts.TryParse(properties.LangVersion, out var version))
            throw new InvalidDataException($"Unsupported language version: {properties.LangVersion}");
        Enum.TryParse<NullableContextOptions>(properties.Nullable, true, out var nullable);

        var options = new CSharpParseOptions(version, DocumentationMode.Diagnose, preprocessorSymbols:
            properties.DefineConstants.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var trees = build.Items.Compile.Select(file =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(file.FullPath), options, file.FullPath, cancellationToken: token));
        var references = build.Items.ReferencePath.Select(item =>
        {
            var aliases = item.Aliases?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            return MetadataReference.CreateFromFile(item.FullPath, MetadataReferenceProperties.Assembly.WithAliases(aliases));
        });
        var compilation = CSharpCompilation.Create(properties.AssemblyName, trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullable,
                allowUnsafe: string.Equals(properties.AllowUnsafeBlocks, "true", StringComparison.OrdinalIgnoreCase)));
        var git = await GitSource.Find(directory, properties.RepositoryUrl, token);
        return new(compilation, options, properties.TargetPath, git);

        async Task<BuildResult> Build(string? framework = null)
        {
            var args = new List<string>
            {
                "build", path, "-c", "Release", "-nologo", "-v:q", "-t:Build",
                "-getProperty:TargetFramework,TargetFrameworks,AssemblyName,TargetPath,LangVersion,DefineConstants,Nullable,AllowUnsafeBlocks,RepositoryUrl",
                "-getItem:Compile,ReferencePath"
            };
            if (framework is not null)
                args.AddRange(["-f", framework, "--no-restore"]);
            var result = await Run("dotnet", directory, args, token);
            if (result.ExitCode != 0)
                throw new InvalidDataException($"Build failed for {path}. {result.Error.Trim()}");
            return JsonSerializer.Deserialize<BuildResult>(result.Output)
                ?? throw new InvalidDataException($"No build metadata returned for {path}.");
        }
    }

    internal static async Task<(int ExitCode, string Output, string Error)> Run(
        string program, string directory, IEnumerable<string> arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        ChildProcess.Configure(start, killOnParentExit: true);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {program}.");
        using var drain = ChildProcess.CreateOutputDrain(token);
        var output = process.StandardOutput.ReadToEndAsync(drain!.Token);
        var error = process.StandardError.ReadToEndAsync(drain!.Token);
        try
        {
            await ChildProcess.WaitForExitOrKillTreeAsync(process, token);
        }
        finally
        {
            await ChildProcess.FinishOutputAsync(drain, Task.WhenAll(output, error));
        }
        return (process.ExitCode, await output, await error);
    }

    private sealed record BuildResult(Properties Properties, Items Items);
    private sealed record Properties(string TargetFramework, string TargetFrameworks, string AssemblyName, string TargetPath,
        string LangVersion, string DefineConstants, string Nullable, string AllowUnsafeBlocks, string RepositoryUrl);
    private sealed record Items(Item[] Compile, Item[] ReferencePath);
    private sealed record Item(string FullPath, string? Aliases);
}
