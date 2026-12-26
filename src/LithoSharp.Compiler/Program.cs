using System.Text.Json;
using LithoSharp.Compiler;
using LithoSharp.Internal;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
var resident = args is ["--resident"];
string? previous = null;
List<Project> projects = [];
Page[] pages = [];
SnippetVerification? verifier = null;
try
{
    if (resident)
    {
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        while (await Console.In.ReadLineAsync(cancellation.Token) is { } line)
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(await Compile(line), JsonSerializerOptions.Web));
        return 0;
    }
    var response = await Compile(null);
    await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), response, JsonSerializerOptions.Web);
    return response.Errors.Count == 0 ? 0 : 1;
}
catch (OperationCanceledException)
{
    return 130;
}

async Task<Response> Compile(string? line)
{
    var response = new Response();
    var input = "lithosharp.json";
    try
    {
        var request = (line is null
            ? await JsonSerializer.DeserializeAsync<Request>(Console.OpenStandardInput(), JsonSerializerOptions.Web, cancellation.Token)
            : JsonSerializer.Deserialize<Request>(line, JsonSerializerOptions.Web))
            ?? throw new InvalidDataException("Expected a JSON request.");
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BaseDir);
        var root = Path.GetFullPath(request.BaseDir);
        var paths = request.Projects ?? [];
        var missingLocks = new HashSet<string>(StringComparer.Ordinal);
        var stamp = resident ? ApiProject.Stamp(root, paths, request.NoBuild, false, missingLocks) : null;
        if (stamp is null || stamp != previous || projects.Any(p => p.Build is { } build && build.Stamp != build.Fingerprint(false)))
        {
            var selected = ApiProject.Expand(root, paths).ToArray();
            if (request.Builds is { } inputs && (request.NoBuild || resident || inputs.Length != selected.Length))
                throw new InvalidDataException("The cached compiler inputs do not match the selected projects.");
            var loaded = new List<Project>();
            foreach (var path in selected)
            {
                input = path;
                loaded.Add(await Project.Load(path, request.NoBuild, request.Builds?[loaded.Count], request.VerifyHashes, cancellation.Token));
            }

            input = "lithosharp.json";
            pages = request.Builds is null ? ApiCatalog.Create(loaded).ToArray() : [];
            projects = loaded;
            verifier = null;
            previous = missingLocks.Any(File.Exists) && stamp == ApiProject.Stamp(root, paths, request.NoBuild, false, missingLocks)
                ? ApiProject.Stamp(root, paths, request.NoBuild, false) : stamp;
        }
        response.Pages.AddRange(pages);
        if (request.CaptureBuilds)
            response.Builds = projects.Select(p => p.Build!).ToArray();
        if (request.Snippets is { Length: > 0 })
            (verifier ??= new SnippetVerification(projects)).Verify(root, request.Snippets, response, cancellation.Token);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
        or JsonException or System.Xml.XmlException or ArgumentException or BadImageFormatException or System.ComponentModel.Win32Exception)
    {
        response.Errors.Add(new(input, 1, 1, "LSAPI001", e.Message));
    }
    return response;
}

namespace LithoSharp.Compiler
{
    internal sealed record Request(string BaseDir, string[]? Projects, Snippet[]? Snippets, bool NoBuild = false,
        ApiBuild[]? Builds = null, bool CaptureBuilds = false, bool VerifyHashes = false);
    internal sealed record Snippet(string Path, int Line, int Column, string? Code, string? File, string? Region);
    internal sealed record Page(string Path, string Title, string Markdown, Dictionary<string, string> Symbols,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        Dictionary<string, string[]>? Parameters = null);
    internal sealed record Error(string Path, int Line, int Column, string Code, string Message);
    internal sealed record Excerpt(int Index, string Code);

    internal sealed class Response
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public ApiBuild[]? Builds { get; set; }
        public List<Page> Pages { get; } = [];
        public List<Error> Errors { get; } = [];
        public List<Excerpt> Excerpts { get; } = [];
    }
}
