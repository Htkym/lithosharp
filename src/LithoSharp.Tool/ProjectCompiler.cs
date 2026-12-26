using System.Diagnostics;
using LithoSharp.Diagnostics;
using LithoSharp.Internal;

namespace LithoSharp.Tool;

internal static class ProjectCompiler
{
    internal static string ResolveProject(string? value)
    {
        var path = Path.GetFullPath(value ?? Directory.GetCurrentDirectory());
        if (File.Exists(path))
        {
            if (!path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                throw new CliUsageException($"Project must be a .csproj file: {path}");
            return path;
        }
        if (!Directory.Exists(path))
            throw new CliUsageException($"Project was not found: {path}");
        var projects = Directory.EnumerateFiles(path, "*.csproj", SearchOption.TopDirectoryOnly).ToArray();
        return projects.Length switch
        {
            1 => projects[0],
            0 => throw new CliUsageException($"No .csproj file was found in {path}"),
            _ => throw new CliUsageException($"More than one .csproj file was found in {path}; specify one explicitly."),
        };
    }

    internal static async Task<string> BuildAsync(
        string project, string configuration, CancellationToken cancellationToken, bool logToStandardError = false, string? compilerErrorLog = null, bool noRestore = false,
        HashSet<string>? documentationSources = null)
    {
        var workingDirectory = Directory.GetCurrentDirectory();
        var arguments = new List<string> { "build", project, "--nologo", "-c", configuration, "-t:Build", "-getProperty:TargetPath" };
        if (documentationSources is not null)
        {
            if (new ApiProject(project).Framework is { } framework)
                arguments.AddRange(["-f", framework]);
            arguments.AddRange(["-p:GenerateDocumentationFile=true", "-getItem:Compile"]);
        }
        if (noRestore)
            arguments.Add("--no-restore");
        using var capture = compilerErrorLog is null ? null : await CompilerDiagnosticCapture.CreateAsync(
            project, configuration, compilerErrorLog, workingDirectory, cancellationToken);
        if (capture is not null)
            arguments.Add("-p:LithoSharpCompilerDiagnosticSession=" + capture.Session);
        var build = await RunDotNetAsync(arguments, cancellationToken, workingDirectory);
        if (build.ExitCode != 0)
        {
            if (compilerErrorLog is not null)
                WriteProcessOutput(build, allToStandardError: true);
            throw new ProjectCompilationException(
                $"LSC7002: Project build failed with exit code {build.ExitCode}."
                + (compilerErrorLog is null ? Environment.NewLine + build.StandardOutput + build.StandardError : ""),
                capture is null
                    ? [.. CompilerDiagnosticReader.Read(null, build.ExitCode, workingDirectory),
                        .. BuildDiagnostics.Read(build.StandardOutput + Environment.NewLine + build.StandardError)
                            .Where(diagnostic => diagnostic.Location is not null)]
                    : CompilerDiagnosticReader.ReadMany(capture.Reports(), build.ExitCode));
        }
        if (!string.IsNullOrWhiteSpace(build.StandardError))
            Console.Error.Write(build.StandardError);
        if (documentationSources is not null)
        {
            using var result = System.Text.Json.JsonDocument.Parse(build.StandardOutput);
            foreach (var item in result.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray())
                documentationSources.Add(item.GetProperty("FullPath").GetString()!);
            var assembly = result.RootElement.GetProperty("Properties").GetProperty("TargetPath").GetString();
            if (!File.Exists(assembly))
                throw new InvalidDataException($"MSBuild did not produce an assembly for {project}.");
            return assembly;
        }
        var target = build.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static line => line.Trim()).LastOrDefault(static line => line.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        if (target is null)
            throw new InvalidOperationException("MSBuild did not report the project's TargetPath.");
        target = Path.GetFullPath(target, Path.GetDirectoryName(project)!);
        if (!File.Exists(target))
            throw new InvalidOperationException($"Built site assembly was not found: {target}");
        return target;
    }

    internal static async Task<ProcessResult> RunDotNetAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? workingDirectory = null)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        if (workingDirectory is not null)
            start.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        ChildProcess.Configure(start);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start dotnet.");
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        using var outputDrain = ChildProcess.CreateOutputDrain();
        var outputToken = outputDrain?.Token ?? CancellationToken.None;
        var output = stdout.ReadToEndAsync(outputToken);
        var error = stderr.ReadToEndAsync(outputToken);
        try
        {
            await ChildProcess.WaitForExitOrKillTreeAsync(process, cancellationToken);
        }
        finally
        {
            if (outputDrain is not null)
                await ChildProcess.FinishOutputAsync(outputDrain, Task.WhenAll(output, error));
        }
        if (output.IsCanceled || error.IsCanceled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException("The dotnet output pipes did not close after the process exited.");
        }
        return new ProcessResult(process.ExitCode, await output, await error);
    }

    internal static void WriteProcessOutput(ProcessResult result, bool allToStandardError = false)
    {
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            (allToStandardError ? Console.Error : Console.Out).Write(result.StandardOutput);
        if (!string.IsNullOrWhiteSpace(result.StandardError))
            Console.Error.Write(result.StandardError);
    }
}

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
