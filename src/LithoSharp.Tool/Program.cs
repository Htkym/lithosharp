using LithoSharp.Diagnostics;

namespace LithoSharp.Tool;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };

        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                Cli.PrintHelp();
                return 0;
            }
            if (args[0] == "--version")
            {
                Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3));
                return 0;
            }
            if (args[0] == "lsp")
                return await new LanguageServer.LspServer().RunAsync(shutdown.Token);
            if (args[0] == "mcp")
            {
                var options = CommandOptions.Parse(args[1..], "mcp");
                if (options.Project?.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) == true)
                {
#if NATIVE_CLI
                    return await SiteCommands.ManagedAsync(args, shutdown.Token);
#else
                    await using var host = new FactoryHost(Path.GetFullPath(options.Project), "Release", true);
                    return await McpHost.RunAsync(options, shutdown.Token, host);
#endif
                }
                return await McpHost.RunAsync(options, shutdown.Token);
            }
            if (args.Length > 0 && args[0] == "init")
                return SiteCommands.Init(args[1..]);
            if (args[0] is "build" or "serve" or "inspect")
            {
                var options = CommandOptions.Parse(args[1..], args[0]);
                if (SiteCommands.Resolve(options) is { } request)
                    return await SiteCommands.RunAsync(request, args[0], options, shutdown.Token);
            }
#if NATIVE_CLI
            return await SiteCommands.ManagedAsync(args, shutdown.Token);
#else
            return await Cli.RunAsync(args, shutdown.Token);
#endif
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception exception) when (args[0] != "mcp" && CommandOptions.RequestedFormat(args) is "json" or "sarif")
        {
            return SiteCommands.Error(exception, CommandOptions.RequestedFormat(args));
        }
        catch (CliUsageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine("Run 'lithosharp --help' for usage.");
            return 2;
        }
        catch (ProjectCompilationException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(SiteCommands.Message(exception));
            return 1;
        }
    }
}

internal sealed class CliUsageException(string message) : Exception(message);

internal sealed class ProjectCompilationException(string message, IReadOnlyList<SiteDiagnostic>? diagnostics = null) : Exception(message)
{
    internal IReadOnlyList<SiteDiagnostic> Diagnostics { get; } = diagnostics ?? [];
}
