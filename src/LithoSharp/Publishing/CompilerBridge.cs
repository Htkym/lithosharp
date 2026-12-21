using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Internal;
using Syntamark;

namespace LithoSharp;

internal sealed record CompilerRequest(string BaseDir, string[] Projects, VerifySnippet[] Snippets);
internal sealed record VerifySnippet(string Path, int Line, int Column, string Code, string? File, string? Region);
internal sealed record CompilerResponse(ApiPage[] Pages, CompilerError[] Errors, CodeExcerpt[] Excerpts);
internal sealed record ApiPage(string Path, string Title, string Markdown, Dictionary<string, string> Symbols);
internal sealed record CompilerError(string Path, int Line, int Column, string Code, string Message);
internal sealed record CodeExcerpt(int Index, string Code);

internal static partial class CompilerBridge
{
    internal static async Task<(Dictionary<MarkdownCodeNode, string> Excerpts, bool Compiled)> ExpandAsync(
        string root, DocsSite site, List<GuidePage> pages, CancellationToken token)
    {
        var excerpts = new Dictionary<MarkdownCodeNode, string>(ReferenceEqualityComparer.Instance);
        var snippets = new List<VerifySnippet>();
        var fences = new List<MarkdownCodeNode>();
        foreach (var page in pages)
        {
            foreach (var code in Descendants(page.Blocks).OfType<MarkdownCodeNode>())
            {
                var start = code.Span.Start;
                var length = page.Body.AsSpan(start).IndexOfAny('\r', '\n');
                if (length < 0)
                    continue;
                var header = page.Body.Substring(start, length).Trim().TrimStart((char)96, '~').Trim();
                if (!VerifyHeader().IsMatch(header))
                    continue;
                var (line, _) = (page.Document?.Coordinates ?? new TextCoordinateIndex(page.Body)).GetLinePosition(start);
                string? Option(string key) => FenceOption().Matches(header).FirstOrDefault(m =>
                    m.Groups[1].Value == key)?.Groups[2].Value.Trim('"', '\'');
                snippets.Add(new(Path.Combine(site.ContentDir, page.Path), line + page.FirstLine, 1,
                    code.Text, Option("file") ?? Option("source"), Option("region")));
                fences.Add(code);
            }
        }
        if (snippets.Count == 0 && site.Api.Projects.Length == 0)
            return (excerpts, false);
        var (result, exit, error) = await RunAsync(root, "compiler", "Compiler", JsonSerializer.Serialize(
            new CompilerRequest(root, site.Api.Projects, snippets.ToArray()), SiteJson.Default.CompilerRequest), token);
        if (string.IsNullOrWhiteSpace(result))
            throw new InvalidDataException($"API compiler exited with {exit}. {error}");
        var response = JsonSerializer.Deserialize(result, SiteJson.Default.CompilerResponse)
            ?? throw new InvalidDataException("Invalid compiler response.");
        if (response.Errors.Length != 0 || exit != 0)
            throw new InvalidDataException(string.Join("\n", response.Errors.Select(e =>
                $"{e.Path}({e.Line},{e.Column}): {e.Code} {e.Message}")) + error);
        foreach (var api in response.Pages)
            pages.Add(ContentLoader.Load(api.Path, api.Markdown, token, api.Title)! with { ApiSymbols = api.Symbols });
        foreach (var excerpt in response.Excerpts)
            excerpts.Add(fences[excerpt.Index], excerpt.Code);
        return (excerpts, true);
    }

    internal static string CompanionRoot => new DirectoryInfo(AppContext.BaseDirectory) is { Name: "managed", Parent: { } parent }
        && File.Exists(Path.Combine(parent.FullName, OperatingSystem.IsWindows() ? "lithosharp.exe" : "lithosharp"))
        ? parent.FullName : AppContext.BaseDirectory;

    internal static async Task<(string Result, int Exit, string Error)> RunAsync(
        string root, string folder, string name, string request, CancellationToken token)
    {
        var compiler = Path.Combine(CompanionRoot, folder, "LithoSharp." + name + ".dll");
        if (!File.Exists(compiler))
            throw new FileNotFoundException($"Install the LithoSharp.{name} companion.", compiler);
        var startInfo = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { compiler },
            WorkingDirectory = root,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        ChildProcess.Configure(startInfo);
        using var process = Process.Start(startInfo) ?? throw new IOException($"Could not start {name}.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.StandardInput.WriteAsync(request.AsMemory(), token);
            process.StandardInput.Close();
            await ChildProcess.WaitForExitOrKillTreeAsync(process, token);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        var result = await output;
        var error = await errors;
        return (result, process.ExitCode, error);
    }

    private static IEnumerable<MarkdownBlock> Descendants(IReadOnlyList<MarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            yield return block;
            IReadOnlyList<MarkdownBlock> children = block switch
            {
                MarkdownAdmonitionNode a => a.Children,
                MarkdownDirectiveNode d => d.Children,
                MarkdownQuoteNode q => q.Children,
                MarkdownListNode l => l.Items.SelectMany(i => i.Children).ToArray(),
                MarkdownFootnoteDefinitionNode f => f.Children,
                _ => []
            };
            foreach (var child in Descendants(children))
                yield return child;
        }
    }

    [GeneratedRegex(@"^(?:cs|csharp|c#)\s+verify(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VerifyHeader();
    [GeneratedRegex("""(?:^|\s)(file|region|source)=("[^"]+"|'[^']+'|\S+)""")]
    private static partial Regex FenceOption();
}
