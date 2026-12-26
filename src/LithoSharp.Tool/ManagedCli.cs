namespace LithoSharp.Tool;

internal static partial class Cli
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args[0] == "capabilities")
            return CapabilitiesCommand.Run(args[1..]);
        if (args[0] == "verify-dist")
            return await CheckOutputCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "okf")
            return await OkfCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "translation")
            return await TranslationCommand.RunAsync(args[1..], cancellationToken);
        if (args[0] == "api-diff")
            return await ApiDiffCommand.RunAsync(CommandOptions.Parse(args[1..], args[0]), cancellationToken);
        if (args[0] == "test-examples")
            return await TestExamplesCommand.RunAsync(CommandOptions.Parse(args[1..], args[0]), cancellationToken);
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
        var options = CommandOptions.Parse(args[1..], args[0]);
        var project = ProjectCompiler.ResolveProject(options.Project);
        var dryRun = options.Has("dry-run") || args[0] == "inspect";
        if (dryRun && options.Has("emit-deploy-manifest"))
            throw new CliUsageException("--dry-run cannot emit a deploy manifest.");
        var request = new BuildRequest(project, Full("output"), Full("state-dir"), Full("emit-deploy-manifest"), dryRun, VerifyHashes: options.Has("verify-hashes"), NoBuild: options.Has("no-build"));
        await using var host = new FactoryHost(project, options.Value("configuration") ?? "Release", options.Value("format") is "json" or "sarif",
            options.Has("no-restore"), args[0] == "serve" ? request : null, request.NoBuild);
        return await SiteCommands.RunAsync(request, args[0], options, cancellationToken, host);

        string? Full(string key) => options.Value(key) is { } value ? Path.GetFullPath(value) : null;
    }
}
