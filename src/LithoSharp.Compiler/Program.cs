using System.Text.Json;
using LithoSharp.Compiler;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
var response = new Response();
var input = "lithosharp.json";
try
{
    var request = await JsonSerializer.DeserializeAsync<Request>(Console.OpenStandardInput(), JsonSerializerOptions.Web, cancellation.Token)
        ?? throw new InvalidDataException("Expected a JSON request.");
    ArgumentException.ThrowIfNullOrWhiteSpace(request.BaseDir);
    var root = Path.GetFullPath(request.BaseDir);
    var projects = new List<Project>();
    foreach (var path in Project.Expand(root, request.Projects ?? []))
    {
        input = path;
        projects.Add(await Project.Load(path, cancellation.Token));
    }

    input = "lithosharp.json";
    response.Pages.AddRange(ApiCatalog.Create(projects));
    if (request.Snippets is { Length: > 0 })
        SnippetVerification.Verify(root, projects, request.Snippets, response, cancellation.Token);
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
    or JsonException or System.Xml.XmlException or ArgumentException or BadImageFormatException or System.ComponentModel.Win32Exception)
{
    response.Errors.Add(new(input, 1, 1, "LSAPI001", e.Message));
}

await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), response, JsonSerializerOptions.Web);
return response.Errors.Count == 0 ? 0 : 1;

namespace LithoSharp.Compiler
{
    internal sealed record Request(string BaseDir, string[]? Projects, Snippet[]? Snippets);
    internal sealed record Snippet(string Path, int Line, int Column, string? Code, string? File, string? Region);
    internal sealed record Page(string Path, string Title, string Markdown, Dictionary<string, string> Symbols);
    internal sealed record Error(string Path, int Line, int Column, string Code, string Message);
    internal sealed record Excerpt(int Index, string Code);

    internal sealed class Response
    {
        public List<Page> Pages { get; } = [];
        public List<Error> Errors { get; } = [];
        public List<Excerpt> Excerpts { get; } = [];
    }
}
