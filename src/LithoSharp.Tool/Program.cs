namespace LithoSharp.Tool;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        var serve = args.FirstOrDefault() == "serve";
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };

        try
        {
            if (args.Length > 0 && args[0] == "lsp")
                return await new LanguageServer.LspServer().RunAsync(shutdown.Token);
            if (args.Length > 0 && args[0] == "init")
                return SiteCommands.Init(args[1..]);
            if (args.Length > 0 && args[0] is "build" or "serve" or "inspect"
                && SiteCommands.Resolve(CommandOptions.Parse(args[1..])) is { } request)
                return await SiteCommands.RunAsync(request, args, shutdown.Token);
#if NATIVE_CLI
            return await SiteCommands.ManagedAsync(args, shutdown.Token);
#else
            return args.FirstOrDefault() == "__host"
                ? await FactoryHost.RunAsync(args[1..], shutdown.Token)
                : await Cli.RunAsync(args, shutdown.Token);
#endif
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception exception) when (args.Contains("json"))
        {
            return SiteCommands.Error(exception);
        }
#if !NATIVE_CLI
        catch (CliUsageException exception) when (Cli.WantsMachineOutput(args))
        {
            Cli.WriteErrorEnvelope(2, exception.Message, serve);
            return 2;
        }
        catch (ProjectCompilationException exception) when (Cli.WantsMachineOutput(args))
        {
            Cli.WriteErrorEnvelope(2, exception.Message, serve);
            return 2;
        }
        catch (Exception exception) when (Cli.WantsMachineOutput(args))
        {
            Cli.WriteErrorEnvelope(1, exception.Message, serve);
            return 1;
        }
#endif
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
