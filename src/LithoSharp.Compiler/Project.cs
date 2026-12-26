using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LithoSharp.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Compiler;

internal sealed record Project(CSharpCompilation Compilation, CSharpParseOptions Options, string AssemblyPath, GitSource? Git, ApiBuild? Build = null)
{
    internal INamespaceSymbol? ImportedNamespace { get; init; }

    internal static async Task<Project> Load(string path, bool noBuild, ApiBuild? cached, bool verifyHashes, CancellationToken token)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Project not found: {path}");
        var directory = Path.GetDirectoryName(path)!;
        var project = new ApiProject(path);
        if (noBuild)
            return LoadAssembly(project, token);
        var framework = project.Framework;
        if (cached is null && framework is null)
        {
            var evaluation = await Run("dotnet", directory,
                ["msbuild", path, "-nologo", "-p:Configuration=Release", "-getProperty:TargetFramework,TargetFrameworks"], token);
            if (evaluation.ExitCode != 0)
                throw new InvalidDataException($"Evaluation failed for {path}. {evaluation.Error.Trim()}");
            using var metadata = JsonDocument.Parse(evaluation.Output);
            var values = metadata.RootElement.GetProperty("Properties");
            framework = values.GetProperty("TargetFramework").GetString();
            if (string.IsNullOrEmpty(framework))
                framework = values.GetProperty("TargetFrameworks").GetString()?.Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        if (cached is not null && cached.Stamp != cached.Fingerprint(verifyHashes))
            throw new InvalidDataException($"Compiler inputs changed while checking {path}.");
        var build = cached ?? await Build(framework);
        if (cached is null)
            build = build with { Stamp = build.Fingerprint(verifyHashes) };
        var properties = build.Properties;
        if (!File.Exists(properties.TargetPath))
            throw new InvalidDataException($"MSBuild did not produce an assembly for {path}.");
        if (!LanguageVersionFacts.TryParse(properties.LangVersion, out var version))
            throw new InvalidDataException($"Unsupported language version: {properties.LangVersion}");
        Enum.TryParse<NullableContextOptions>(properties.Nullable, true, out var nullable);

        var options = new CSharpParseOptions(version, DocumentationMode.Diagnose, preprocessorSymbols:
            properties.DefineConstants.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var trees = build.Items.Compile.Where(file => cached is null || file.FullPath.EndsWith(".GlobalUsings.g.cs", StringComparison.Ordinal))
            .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file.FullPath), options, file.FullPath, cancellationToken: token));
        var references = build.Items.ReferencePath.Select(item =>
        {
            var aliases = item.Aliases?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            return MetadataReference.CreateFromFile(item.FullPath, MetadataReferenceProperties.Assembly.WithAliases(aliases));
        });
        var compilation = CSharpCompilation.Create(properties.AssemblyName, trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullable,
                allowUnsafe: string.Equals(properties.AllowUnsafeBlocks, "true", StringComparison.OrdinalIgnoreCase)));
        var git = cached is null ? await GitSource.Find(directory, properties.RepositoryUrl, token) : null;
        return new(compilation, options, properties.TargetPath, git, build);

        async Task<ApiBuild> Build(string? framework)
        {
            var args = new List<string>
            {
                "build", path, "-c", "Release", "-nologo", "-v:q", "-t:Build",
                "-getProperty:AssemblyName,TargetPath,LangVersion,DefineConstants,Nullable,AllowUnsafeBlocks,RepositoryUrl",
                "-getItem:Compile,ReferencePath"
            };
            if (framework is not null)
                args.AddRange(["-f", framework]);
            var result = await Run("dotnet", directory, args, token);
            if (result.ExitCode != 0)
                throw new InvalidDataException($"Build failed for {path}. {result.Error.Trim()}");
            return JsonSerializer.Deserialize<ApiBuild>(result.Output)
                ?? throw new InvalidDataException($"No build metadata returned for {path}.");
        }
    }

    private static Project LoadAssembly(ApiProject project, CancellationToken token)
    {
        var assembly = project.OutputAssembly("Release");
        var folder = Path.GetDirectoryName(assembly)!;
        var reference = MetadataReference.CreateFromFile(assembly);
        var dependencies = Directory.EnumerateFiles(folder, "*.dll")
            .Where(file => !string.Equals(file, assembly, StringComparison.OrdinalIgnoreCase));
        var platform = SnippetVerification.PlatformAssemblies();
        var references = new[] { reference }.Concat(platform)
            .Concat(dependencies.Select(file => MetadataReference.CreateFromFile(file)))
            .DistinctBy(r => Path.GetFileName(r.FilePath), StringComparer.OrdinalIgnoreCase);
        LanguageVersionFacts.TryParse(project.Property("LangVersion") ?? "default", out var version);
        Enum.TryParse<NullableContextOptions>(project.Property("Nullable"), true, out var nullable);
        var options = new CSharpParseOptions(version, DocumentationMode.Diagnose);
        var imports = project.Property("ImplicitUsings") is "enable" or "true" ? SnippetVerification.StandardUsings : "";
        var compilation = CSharpCompilation.Create("LithoSharp.ApiReader",
            [CSharpSyntaxTree.ParseText(imports, options, "Api.GlobalUsings.g.cs", cancellationToken: token)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullable,
                allowUnsafe: project.Property("AllowUnsafeBlocks") == "true"));
        if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol symbol)
            throw new InvalidDataException($"Cannot load API assembly '{assembly}'.");
        return new(compilation, options, assembly, null) { ImportedNamespace = symbol.GlobalNamespace };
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
}
