using System.Text;
using System.Text.Json;
using LithoSharp.Compiler;
using LithoSharp.Internal;
using LithoSharp.Quality;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Tool;

internal sealed record DocumentationProject(string Root, DocsSite Site, string[] Projects)
{
    internal static readonly SyntaxTree Imports = CSharpSyntaxTree.ParseText("global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;");

    internal static DocumentationProject Open(string? project)
    {
        var path = Path.GetFullPath(project ?? ".");
        var directory = Directory.Exists(path);
        if (!directory && !File.Exists(path))
            throw new CliUsageException($"Project not found: {path}");
        var root = directory ? path : Path.GetDirectoryName(path)!;
        var code = !directory && path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
        var config = directory || code ? Path.Combine(root, "lithosharp.json") : path;
        if (!config.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new CliUsageException("Specify a project directory, a .csproj file or lithosharp.json.");
        var site = File.Exists(config)
            ? JsonSerializer.Deserialize(File.ReadAllText(config), SiteJson.Default.DocsSite)
                ?? throw new InvalidDataException("Expected a site configuration.")
            : new DocsSite
            {
                ContentDir = Directory.Exists(Path.Combine(root, "content")) ? "content" :
                    Directory.Exists(Path.Combine(root, "docs")) ? "docs" : "."
            };
        site.Validate();
        var selected = code ? [path] : ApiProject.Expand(root, site.Api.Projects).ToArray();
        if (selected.Length == 0)
            selected = Directory.GetFiles(root, "*.csproj");
        return new(root, site, selected);
    }

    internal Snippet ResolveSnippet(string path, string header, string code)
    {
        string? Option(string name) => CompilerBridge.FenceOption().Matches(header)
            .FirstOrDefault(m => m.Groups[1].Value == name)?.Groups[2].Value.Trim('"', '\'');
        var source = new Snippet(path, 1, 1, code, Option("file") ?? Option("source"), Option("region"));
        return SnippetSource.Resolve(Root, source, CSharpParseOptions.Default, Sources);
    }

    private HashSet<string> Sources { get; } = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal async Task<string[]> BuildAssembliesAsync(string configuration, CancellationToken token)
    {
        var assemblies = new List<string>();
        foreach (var project in Projects)
            assemblies.Add(await ProjectCompiler.BuildAsync(project, configuration, token, logToStandardError: true, documentationSources: Sources));
        return assemblies.ToArray();
    }

    internal IEnumerable<(string Path, string Text)> Documents(CancellationToken token)
    {
        var content = Path.GetFullPath(Site.ContentDir, Root);
        if (!AtomicPublisher.Contains(Root, content))
            throw new InvalidDataException("The Markdown directory must be inside the project.");
        if (!Directory.Exists(content))
            yield break;
        GeneratedSiteInspector.EnsureSafeAncestors(content);
        var output = Path.GetFullPath(Site.OutputDir, Root);
        var utf8 = new UTF8Encoding(false, true);
        foreach (var file in AtomicPublisher.Files(content).OrderBy(f => f.FullName, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (file.Extension.ToLowerInvariant() is not (".md" or ".mdx"))
                continue;
            var name = Path.GetRelativePath(Root, file.FullName).Replace('\\', '/');
            if (name.Split('/').Any(part => part.StartsWith('.') || part is "bin" or "obj" or "node_modules")
                || AtomicPublisher.Contains(output, file.FullName))
                continue;
            yield return (name, utf8.GetString(File.ReadAllBytes(file.FullName)));
        }
    }
}
