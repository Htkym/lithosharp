using System.IO.Enumeration;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.Quality;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Syntamark;

namespace LithoSharp.Tool;

internal static partial class TestExamplesCommand
{
    internal static async Task<int> RunAsync(CommandOptions options, CancellationToken token)
    {
        if (!int.TryParse(options.Value("timeout-seconds") ?? "30", out var seconds) || seconds is < 1 or > 4294967)
            throw new CliUsageException("--timeout-seconds requires a positive number of seconds supported by the process timer.");
        var configuration = options.Value("configuration") ?? "Release";
        var site = DocumentationProject.Open(options.Project);
        var filter = options.Value("filter");
        var results = new List<SiteDiagnostic>();
        var count = 0;
        var runner = Path.Combine(site.Root, ".lithosharp", "test-runner", Guid.NewGuid().ToString("N"));
        var initialized = false;
        CSharpCompilation? template = null;
        try
        {
            foreach (var (path, text) in site.Documents(token))
            {
                var analysis = MarkdownAnalysisAdapter.InspectDocument(text, path, token);
                if (analysis.Status != MarkdownParseStatus.Complete || analysis.Fences is null)
                    throw new InvalidDataException($"Cannot inspect code examples in '{path}'.");
                foreach (var fence in analysis.Fences)
                {
                    var header = fence.Info ?? "";
                    var test = TestFilter().Match(header);
                    var code = fence.Content.Text ?? "";
                    var id = DocumentationVerification.SnippetId().Match(header).Groups[1].Value;
                    if (id.Length == 0)
                        id = "fence-" + fence.RawSpan.Start;
                    if (filter is not null && !Matches(filter, path) && !Matches(filter, Path.GetFileName(path))
                        && !Matches(filter, id) && !Matches(filter, test.Groups[1].Value))
                        continue;
                    var run = CompilerBridge.VerifyHeader().IsMatch(header) && RunOption().IsMatch(header);
                    if (!test.Success && !run && (!CSharp().IsMatch(header) || !code.Contains("=>", StringComparison.Ordinal)))
                        continue;
                    var tree = CSharpSyntaxTree.ParseText(code, path: path, cancellationToken: token);
                    var expected = tree.GetRoot(token).DescendantTrivia().Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia))
                        .Select(t => t.ToString()[2..].TrimStart()).Where(s => s.StartsWith("=>", StringComparison.Ordinal))
                        .Select(s => s[2..].Trim()).ToArray();
                    if (!test.Success && !run && expected.Length == 0)
                        continue;
                    count++;
                    var (line, column) = analysis.Document.Coordinates.GetLinePosition(fence.RawSpan.Start);
                    var location = new SiteSourceLocation(path, line, column);
                    var hash = AtomicPublisher.Hash(Encoding.UTF8.GetBytes(text));
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    try
                    {
                        if (!fence.Closed)
                            throw new InvalidDataException("The example fence must be closed.");
                        if (test.Success)
                        {
                            var project = site.Projects.Length == 1 ? site.Projects[0] :
                                site.Projects.SingleOrDefault(p => p.EndsWith("Tests.csproj", StringComparison.OrdinalIgnoreCase));
                            if (project is null)
                                throw new InvalidDataException("Specify one test .csproj or select it in api.projects.");
                            var snippet = new DocumentSnippet(id, path, Path.GetRelativePath(site.Root, project), Filter(test.Groups[1].Value))
                            {
                                FenceStart = fence.RawSpan.Start,
                                DocumentHash = hash
                            };
                            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                            var reports = await DocumentationVerification.VerifySnippetsAsync(site.Root, [snippet], [], configuration, timeout.Token);
                            var report = reports.Single();
                            if (report.State != DocumentSnippetVerificationState.Success)
                                Fail(report.Message);
                            continue;
                        }
                        if (CompilerBridge.FenceOption().IsMatch(header))
                        {
                            string? Option(string name) => CompilerBridge.FenceOption().Matches(header)
                                .FirstOrDefault(m => m.Groups[1].Value == name)?.Groups[2].Value.Trim('"', '\'');
                            var source = new VerifySnippet(path, line + 1, 1, code, Option("file") ?? Option("source"), Option("region"));
                            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                            var response = await CompilerBridge.InvokeAsync(new(site.Root, site.Projects, [source]), timeout.Token);
                            if (response.Errors.Length != 0)
                                throw new InvalidDataException(response.ErrorText());
                            tree = CSharpSyntaxTree.ParseText(response.Excerpts.Single().Code, path: path, cancellationToken: timeout.Token);
                        }
                        if (template is null)
                        {
                            GeneratedSiteInspector.EnsureSafeAncestors(runner);
                            Directory.CreateDirectory(runner);
                            initialized = true;
                            if (site.Projects.Length > 0)
                                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                            template = await PrepareAsync(site, configuration, runner, timeout.Token);
                        }
                        var assembly = Path.Combine(runner, template.AssemblyName + ".dll");
                        using (var output = File.Create(assembly))
                        {
                            var emit = template.AddSyntaxTrees(tree).Emit(output, cancellationToken: timeout.Token);
                            if (!emit.Success)
                            {
                                foreach (var error in emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                                {
                                    var span = error.Location.SourceSpan;
                                    var mapped = location;
                                    if (error.Location.SourceTree == tree && span.End <= code.Length
                                        && fence.Content.Map(new(span.Start, span.Length)).RawFragments is [var first, ..])
                                    {
                                        var position = analysis.Document.Coordinates.GetLinePosition(first.Start);
                                        mapped = new(path, position.Line, position.Column);
                                    }
                                    results.Add(new("LSDOC301", SiteDiagnosticSeverity.Error, $"{error.Id}: {error.GetMessage()}", mapped));
                                }
                                continue;
                            }
                        }
                        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                        var execution = await DocumentationVerification.RunCommandAsync(assembly, ["exec", assembly], timeout.Token);
                        var actual = execution.Output.ReplaceLineEndings("\n").TrimEnd('\n');
                        if (execution.ExitCode != 0)
                            Fail($"Example exited with code {execution.ExitCode}. {execution.Error}".TrimEnd());
                        else if (expected.Length > 0 && actual != string.Join('\n', expected))
                            Fail($"Expected '{string.Join('\n', expected)}', received '{actual}'.");
                        else if (AtomicPublisher.Hash(await File.ReadAllBytesAsync(Path.Combine(site.Root, path), token)) != hash)
                            Fail("The document changed during execution.");
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
                    {
                        Fail($"Example timed out after {seconds} s.");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                        or InvalidDataException or ArgumentException or ProjectCompilationException or System.ComponentModel.Win32Exception)
                    {
                        Fail(error.Message);
                    }

                    void Fail(string message) => results.Add(new("LSDOC301", SiteDiagnosticSeverity.Error, message, location));
                }
            }
        }
        finally
        {
            if (initialized && Directory.Exists(runner))
                Directory.Delete(runner, true);
        }
        var exit = results.Count == 0 ? 0 : 1;
        var format = options.Value("format");
        if (format == "json")
        {
            var response = SiteCommands.Envelope(exit == 0, exit, results);
            response["tested"] = count;
            Console.WriteLine(response.ToJsonString());
        }
        else if (format == "sarif")
            Console.WriteLine(new SiteQualityReport(results).Format(SiteDiagnosticFormat.Sarif));
        else
        {
            if (results.Count > 0)
                Console.Error.WriteLine(new SiteQualityReport(results).Format(SiteDiagnosticFormat.Text));
            Console.WriteLine($"Checked {count} examples, {results.Count} errors.");
        }
        return exit;
    }

    private static async Task<CSharpCompilation> PrepareAsync(DocumentationProject site, string configuration, string runner, CancellationToken token)
    {
        var libraries = await site.BuildAssembliesAsync(configuration, token);
        var references = await ExplicitCSharpSnapshot.LoadAsync([], [], null, token);
        var metadata = references.Metadata.ToList();
        var names = references.FrameworkFiles.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in libraries.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var dependency in Directory.EnumerateFiles(directory!, "*.dll"))
            {
                token.ThrowIfCancellationRequested();
                var file = Path.GetFileName(dependency);
                if (!names.Add(file))
                    continue;
                File.Copy(dependency, Path.Combine(runner, file));
                try
                {
                    _ = AssemblyName.GetAssemblyName(dependency);
                    metadata.Add(MetadataReference.CreateFromFile(dependency));
                }
                catch (BadImageFormatException)
                {
                    continue;
                }
            }
        var name = "Example_" + Path.GetFileName(runner);
        var runtime = Environment.Version.Major;
        var config = new { runtimeOptions = new { tfm = $"net{runtime}.0", framework = new { name = "Microsoft.NETCore.App", version = $"{runtime}.0.0" } } };
        await File.WriteAllTextAsync(Path.Combine(runner, name + ".runtimeconfig.json"), JsonSerializer.Serialize(config), token);
        return CSharpCompilation.Create(name, [DocumentationProject.Imports], metadata, new CSharpCompilationOptions(OutputKind.ConsoleApplication));
    }

    private static bool Matches(string glob, string value) => FileSystemName.MatchesSimpleExpression(glob, value, OperatingSystem.IsWindows());

    private static string Filter(string test)
    {
        if (test.StartsWith('/'))
            return test;
        var parts = test.Split('.');
        if (parts.Length < 2)
            return "/*/*/*/" + test;
        var ns = parts.Length == 2 ? "*" : string.Join('.', parts[..^2]);
        return $"/*/{ns}/{parts[^2]}/{parts[^1]}";
    }

    [GeneratedRegex("""(?:^|\s)test="([^"]+)"(?=\s|$)""")]
    private static partial Regex TestFilter();
    [GeneratedRegex(@"(?:^|\s)run(?=\s|$)")]
    private static partial Regex RunOption();
    [GeneratedRegex(@"^(?:csharp|cs|c#)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CSharp();
}
