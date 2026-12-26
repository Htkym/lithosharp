using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Internal;
using LithoSharp.Quality;
using Syntamark;

namespace LithoSharp;

internal sealed record CompilerRequest(string BaseDir, string[] Projects, VerifySnippet[] Snippets, bool NoBuild = false,
    ApiBuild[]? Builds = null, bool CaptureBuilds = false, bool VerifyHashes = false);
internal sealed record VerifySnippet(string Path, int Line, int Column, string Code, string? File, string? Region);
internal sealed record CompilerResponse(ApiPage[] Pages, CompilerError[] Errors, CodeExcerpt[] Excerpts, ApiBuild[]? Builds = null)
{
    internal string ErrorText() => string.Join("\n", Errors.Select(e => $"{e.Path}({e.Line},{e.Column}): {e.Code} {e.Message}"));
}
internal sealed record ApiPage(string Path, string Title, string Markdown, Dictionary<string, string> Symbols,
    Dictionary<string, string[]>? Parameters = null);
internal sealed record CompilerError(string Path, int Line, int Column, string Code, string Message);
internal sealed record CodeExcerpt(int Index, string Code, FileStamp? Input);

internal static partial class CompilerBridge
{
    internal static IEnumerable<(MarkdownCodeNode? Node, VerifySnippet Snippet)> Fences(IEnumerable<GuidePage> pages,
        IReadOnlyDictionary<string, CachedArticle> cached)
    {
        foreach (var page in pages)
        {
            if (cached.TryGetValue(page.Path, out var article))
            {
                foreach (var snippet in article.Snippets ?? [])
                    yield return (null, snippet);
                continue;
            }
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
                yield return (code, new(page.Path, line + page.FirstLine, 1,
                    code.Text, Option("file") ?? Option("source"), Option("region")));
            }
        }
    }

    internal static string ProjectStamp(string root, string[] projects, bool noBuild, bool verifyHashes = false, HashSet<string>? missingLocks = null)
    {
        try
        {
            var compiler = new FileInfo(Path.Combine(CompanionRoot, "compiler", "LithoSharp.Compiler.dll"));
            return ApiProject.Stamp(root, projects, noBuild, verifyHashes, missingLocks)
                + (compiler.Exists ? $"-{compiler.Length}-{compiler.LastWriteTimeUtc.Ticks}" : "-missing");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or System.Xml.XmlException)
        {
            throw new InvalidDataException($"lithosharp.json(1,1): LSAPI001 {error.Message}", error);
        }
    }

    internal static bool ReferencesCurrent(string state, string projectStamp, bool verifyHashes = false) =>
        Current(ReadReferences(state, projectStamp), verifyHashes);

    private static CompilerResponse? ReadReferences(string state, string projectStamp) =>
        BuildCacheStore.Read(Path.Combine(state, "stages", "references-" + projectStamp + ".json"), SiteJson.Default.CompilerResponse);

    private static bool Current(CompilerResponse? value, bool verifyHashes) => value?.Builds is { Length: > 0 } builds
        && builds.All(build => build.Stamp == build.Fingerprint(verifyHashes));

    private static string? ApiCompilerStamp(CompilerRequest request, string projectStamp, bool verifyHashes)
    {
        var snippets = request.Snippets.Select(s => s with { Line = 1, Column = 1 }).ToArray();
        var stamp = new StringBuilder(projectStamp).Append(JsonSerializer.Serialize(request with { Snippets = snippets }, SiteJson.Default.CompilerRequest));
        foreach (var snippet in snippets)
        {
            if (snippet.File is not { } include)
                continue;
            if (Path.IsPathRooted(include) || include.Contains(':') || !include.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                return null;
            try
            {
                var file = Path.GetFullPath(include, Path.GetDirectoryName(Path.GetFullPath(snippet.Path, request.BaseDir))!);
                if (!AtomicPublisher.Contains(request.BaseDir, file))
                {
                    if (request.Projects.Length == 0 || request.NoBuild)
                        return null;
                    continue;
                }
                if (!File.Exists(file))
                    return null;
                GeneratedSiteInspector.EnsureSafeAncestors(file);
                var info = new FileInfo(file);
                stamp.Append('\0').Append(file).Append('\0').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
                if (verifyHashes)
                    stamp.Append(AtomicPublisher.Hash(File.ReadAllBytes(file)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }
        return AtomicPublisher.Hash(Encoding.UTF8.GetBytes(stamp.ToString()));
    }

    internal static async Task<(Dictionary<MarkdownCodeNode, string> Excerpts, ILookup<string, FileStamp>? Includes)> ExpandAsync(
        string root, DocsSite site, List<GuidePage> pages, (MarkdownCodeNode? Node, VerifySnippet Snippet)[] fences,
        CancellationToken token, string? state = null,
        CompilerSession? session = null, bool noBuild = false, bool verifyHashes = false)
    {
        var excerpts = new Dictionary<MarkdownCodeNode, string>(ReferenceEqualityComparer.Instance);
        if (fences.Length == 0 && site.Api.Projects.Length == 0)
            return (excerpts, null);
        var snippets = fences.Select(f => f.Snippet with { Path = Path.Combine(site.ContentDir, f.Snippet.Path) }).ToArray();
        var projects = site.Api.Projects;
        var request = new CompilerRequest(root, projects, snippets, noBuild);
        var response = await CompileAsync(request, state, session, verifyHashes, token);
        foreach (var page in response.Pages)
            pages.Add(ContentLoader.Load(page.Path, page.Markdown, token, page.Title)! with
            {
                ApiSymbols = page.Symbols,
                ApiParameters = page.Parameters
            });
        foreach (var excerpt in response.Excerpts)
            if (fences[excerpt.Index].Node is { } node)
                excerpts.Add(node, excerpt.Code);
        return (excerpts, response.Excerpts.Where(e => e.Input is not null)
            .ToLookup(e => fences[e.Index].Snippet.Path, e => e.Input!, StringComparer.Ordinal));
    }

    private static async Task<CompilerResponse> CompileAsync(CompilerRequest request, string? state,
        CompilerSession? session, bool verifyHashes, CancellationToken token)
    {
        var root = request.BaseDir;
        var projects = request.Projects;
        var noBuild = request.NoBuild;
        var missingLocks = new HashSet<string>(StringComparer.Ordinal);
        var projectStamp = ProjectStamp(root, projects, noBuild, verifyHashes, missingLocks);
        var stamp = ApiCompilerStamp(request, projectStamp, verifyHashes);
        var useBuilds = !noBuild && projects.Length > 0 && (state is not null || session is not null);
        string CachePath(string key) => Path.Combine(state!, "stages", key + ".json");
        string ResponsePath(string key, CompilerResponse? context) => CachePath("compiler-" +
            (context?.Builds is { } builds ? BuildCacheStore.Key(key + string.Concat(builds.Select(build => build.Stamp))) : key));
        var api = useBuilds && state is not null && stamp is not null
            ? ReadReferences(state, projectStamp) : null;
        if (!Current(api, verifyHashes))
            api = null;
        var response = stamp is null ? null : session?.Find(stamp);
        if (response is not null && useBuilds && !Current(response, verifyHashes))
            response = null;
        if (response is null && state is not null && stamp is not null && (!useBuilds || api is not null))
            response = BuildCacheStore.Read(ResponsePath(stamp, api), SiteJson.Default.CompilerResponse);
        if (response is not null)
            return response;
        var input = request with { Builds = api?.Builds, CaptureBuilds = useBuilds && api is null, VerifyHashes = verifyHashes };
        response = session is null ? await InvokeAsync(input, token) : await session.CompileAsync(input, token);
        if (response.Errors.Length != 0)
            throw new InvalidDataException(response.ErrorText());
        if (api is not null)
            response = response with { Pages = api.Pages, Builds = api.Builds };
        if (stamp is not null && (!useBuilds || Current(response, verifyHashes))
            && projectStamp == ProjectStamp(root, projects, noBuild, verifyHashes, missingLocks)
            && stamp == ApiCompilerStamp(request, projectStamp, verifyHashes))
        {
            if (missingLocks.Any(File.Exists))
            {
                projectStamp = ProjectStamp(root, projects, noBuild, verifyHashes);
                stamp = ApiCompilerStamp(request, projectStamp, verifyHashes);
            }
            if (stamp is not null)
            {
                session?.Remember(stamp, response);
                if (state is not null)
                {
                    if (useBuilds && api is null)
                        BuildCacheStore.Write(CachePath("references-" + projectStamp), response with { Excerpts = [] }, SiteJson.Default.CompilerResponse);
                    BuildCacheStore.Write(ResponsePath(stamp, response), response with { Builds = null }, SiteJson.Default.CompilerResponse);
                }
            }
        }
        return response;
    }

    private static async Task<CompilerResponse> InvokeAsync(CompilerRequest request, CancellationToken token)
    {
        var (result, exit, error) = await RunAsync(request.BaseDir, "compiler", "Compiler",
            JsonSerializer.Serialize(request, SiteJson.Default.CompilerRequest), token);
        if (string.IsNullOrWhiteSpace(result))
            throw new InvalidDataException($"API compiler exited with {exit}. {error}");
        var response = JsonSerializer.Deserialize(result, SiteJson.Default.CompilerResponse)
            ?? throw new InvalidDataException("Invalid compiler response.");
        if (exit != 0 && response.Errors.Length == 0)
            throw new InvalidDataException($"API compiler exited with {exit}. {error}");
        if (response.Errors.Length > 0 && !string.IsNullOrEmpty(error))
            throw new InvalidDataException(response.ErrorText() + error);
        return response;
    }

    internal static string CompanionRoot => new DirectoryInfo(AppContext.BaseDirectory) is { Name: "managed", Parent: { } parent }
        && File.Exists(Path.Combine(parent.FullName, OperatingSystem.IsWindows() ? "lithosharp.exe" : "lithosharp"))
        ? parent.FullName : AppContext.BaseDirectory;

    internal static Process Start(string root, string folder, string name, bool resident)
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
        if (resident)
            startInfo.ArgumentList.Add("--resident");
        ChildProcess.Configure(startInfo, killOnParentExit: resident);
        return Process.Start(startInfo) ?? throw new IOException($"Could not start {name}.");
    }

    internal static async Task<(string Result, int Exit, string Error)> RunAsync(
        string root, string folder, string name, string request, CancellationToken token)
    {
        using var process = Start(root, folder, name, false);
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
    internal static partial Regex VerifyHeader();
    [GeneratedRegex("""(?:^|\s)(file|region|source)=("[^"]+"|'[^']+'|\S+)""")]
    internal static partial Regex FenceOption();
}
