using System.Reflection;
using System.Runtime.Loader;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;

namespace LithoSharp.Tool;

internal sealed class FactoryHost(string project, string configuration, bool machine, bool noRestore = false,
    BuildRequest? preview = null) : IDisposable, IProjectSite
{
    private FactoryLoadContext? context;
    private ISiteFactory? factory;
    private readonly string root = Path.GetDirectoryName(project)!;
    private string[] strictRoots = [];
    private string[] ignored = [];
    private Dictionary<string, string?> routeHeaders = [];
    public Guid Id { get; private set; }

    public async Task<DocsSite> CreateAsync(bool rebuild, CancellationToken token, string? assembly = null)
    {
        using var redirect = machine ? new FactoryOutput() : null;
        var reload = rebuild || factory is null || await RoutesChangedAsync(token);
        if (reload)
        {
            Dispose();
            assembly ??= await ProjectCompiler.BuildAsync(project, configuration, token, machine, noRestore: noRestore);
            context = new FactoryLoadContext(assembly);
            using var stream = File.OpenRead(assembly);
            var types = context.LoadFromStream(stream).GetTypes();
            var factories = types.Where(t => t.IsVisible && t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters
                && typeof(ISiteFactory).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null).ToArray();
            if (factories.Length != 1)
                throw new InvalidDataException("The project must contain exactly one public ISiteFactory with a parameterless constructor.");
            factory = (ISiteFactory)Activator.CreateInstance(factories[0])!;
            if (preview is not null)
                strictRoots = types.Where(t => t.GetProperty("Manifest", BindingFlags.Public | BindingFlags.Static)
                        ?.IsDefined(typeof(StaticSiteManifestSourceAttribute)) == true)
                    .Select(t => t.GetCustomAttribute<StaticContentCollectionAttribute>())
                    .OfType<StaticContentCollectionAttribute>().Where(a => a.EmitStaticSiteManifest)
                    .Select(a => Path.GetFullPath(string.IsNullOrEmpty(a.InputRoot) ? "." : a.InputRoot, root)).Distinct().ToArray();
            Id = Guid.NewGuid();
        }
        var site = await factory!.CreateAsync(new SiteFactoryContext(root), token)
            ?? throw new InvalidDataException("The site factory returned no definition.");
        site.Validate();
        if (reload && preview is not null && strictRoots.Length != 0)
        {
            ignored = [Path.GetFullPath(site.PublicDir, root), Path.GetFullPath(preview.Output ?? site.OutputDir, root),
                Path.GetFullPath(preview.StateDir ?? ".lithosharp", root)];
            routeHeaders = await RoutesAsync(token);
        }
        return site;
    }

    private async ValueTask<bool> RoutesChangedAsync(CancellationToken token)
    {
        if (strictRoots.Length == 0)
            return false;
        var current = await RoutesAsync(token);
        return current.Count != routeHeaders.Count ||
            current.Any(p => !routeHeaders.TryGetValue(p.Key, out var old) || old != p.Value);
    }

    private async Task<Dictionary<string, string?>> RoutesAsync(CancellationToken token)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var directory in strictRoots.Where(Directory.Exists))
        {
            foreach (var input in ContentPath.Discover(directory, ContentInputProfile.Markdown, token).Files)
            {
                var path = input.FullPath;
                if (!DevServer.ShouldWatch(root, ignored, path))
                    continue;
                byte[] bytes;
                try
                {
                    bytes = await SiteBuild.ReadSnapshotAsync(path, token);
                }
                catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    continue;
                }
                var header = FrontMatterSplitter.TrySplit(System.Text.Encoding.UTF8.GetString(bytes), token);
                result[path] = ContentLoader.Metadata(header.Yaml, path, token).GetValueOrDefault("route") as string;
            }
        }
        return result;
    }

    public void Dispose()
    {
        factory = null;
        context?.Unload();
        context = null;
    }

    internal static HostDiagnostic[] ToHostDiagnostics(IEnumerable<SiteDiagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => new HostDiagnostic(
            diagnostic.Id,
            diagnostic.Severity.ToString(),
            diagnostic.Message,
            diagnostic.Location?.FilePath,
            diagnostic.Location?.Line,
            diagnostic.Location?.Column,
            diagnostic.Location?.EndLine,
            diagnostic.Location?.EndColumn,
            diagnostic.Category,
            diagnostic.RelatedLocations.Select(location => new HostSourceLocation(
                location.FilePath, location.Line, location.Column, location.EndLine, location.EndColumn)).ToArray(),
            diagnostic.MappingPrecision)).ToArray();

    private sealed class FactoryLoadContext(string assemblyPath) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver resolver = new(assemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var contract = typeof(ISiteFactory).Assembly;
            if (string.Equals(assemblyName.Name, contract.GetName().Name, StringComparison.Ordinal))
                return contract;
            var markdownContract = typeof(Syntamark.MarkdownParser).Assembly;
            if (string.Equals(assemblyName.Name, markdownContract.GetName().Name, StringComparison.Ordinal))
                return markdownContract;
            var path = resolver.ResolveAssemblyToPath(assemblyName);
            if (path is null)
                return null;
            using var stream = File.OpenRead(path);
            return LoadFromStream(stream);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

internal sealed record HostResponse
{
    public HostPreflightReport? Preflight { get; init; }
    public string SchemaVersion => ToolingContracts.CurrentSchemaVersion;
    public bool Success { get; init; }
    public HostDiagnostic[] Diagnostics { get; init; } = [];
    public int ExitCode { get; init; }
    public string? Error { get; init; }
}

internal sealed record HostDiagnostic(
    string Id,
    string Severity,
    string Message,
    string? File,
    int? Line,
    int? Column = null,
    int? EndLine = null,
    int? EndColumn = null,
    string? Category = null,
    HostSourceLocation[]? RelatedLocations = null,
    string? MappingPrecision = null);

internal sealed record HostSourceLocation(string File, int? Line, int? Column, int? EndLine, int? EndColumn);
