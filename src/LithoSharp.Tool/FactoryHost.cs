using System.Reflection;
using System.Runtime.Loader;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using LithoSharp.Internal;

namespace LithoSharp.Tool;

internal sealed class FactoryHost(string project, string configuration, bool machine, bool noRestore = false,
    BuildRequest? preview = null, bool noBuild = false) : IAsyncDisposable, IProjectSite
{
    private FactoryLoadContext? context;
    private ISiteFactory? factory;
    private IAsyncDisposable? renderer;
    private readonly string root = Path.GetDirectoryName(project)!;
    private string[] strictRoots = [];
    private string[] ignored = [];
    private Dictionary<string, string?> routeHeaders = [];
    private HashSet<string> catalogFiles = [];
    public Guid Id { get; private set; }
    public string? CoreVersion => factory?.GetType().Assembly.GetReferencedAssemblies()
        .FirstOrDefault(name => name.Name == "LithoSharp")?.Version?.ToString();

    public async Task<DocsSite> CreateAsync(bool rebuild, CancellationToken token, string? assembly = null,
        IReadOnlySet<string>? addedMarkdown = null)
    {
        using var redirect = machine ? new FactoryOutput() : null;
        var changedRoutes = rebuild || factory is null ? null : await ChangedRoutesAsync(addedMarkdown, token);
        var reload = rebuild || factory is null || changedRoutes is not null;
        if (reload)
        {
            await DisposeAsync();
            assembly ??= noBuild ? new ApiProject(project).OutputAssembly(configuration)
                : await ProjectCompiler.BuildAsync(project, configuration, token, machine, noRestore: noRestore);
            context = new FactoryLoadContext(assembly);
            using var stream = File.OpenRead(assembly);
            var types = context.LoadFromStream(stream).GetTypes();
            var factories = types.Where(t => t.IsVisible && t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters
                && typeof(ISiteFactory).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null).ToArray();
            if (factories.Length != 1)
                throw new InvalidDataException("The project must contain exactly one public ISiteFactory with a parameterless constructor.");
            factory = (ISiteFactory)Activator.CreateInstance(factories[0])!;
            if (preview is not null)
                changedRoutes = await BindCompiledRoutesAsync(types, changedRoutes, token);
            Id = Guid.NewGuid();
        }
        var site = await factory!.CreateAsync(new SiteFactoryContext(root), token)
            ?? throw new InvalidDataException("The site factory returned no definition.");
        if (!ReferenceEquals(renderer, site.Renderer))
        {
            var previous = renderer;
            renderer = site.Renderer as IAsyncDisposable;
            if (previous is not null)
                await previous.DisposeAsync();
        }
        site.Validate();
        if (preview is not null && changedRoutes is not null)
        {
            ignored = [Path.GetFullPath(site.PublicDir, root), Path.GetFullPath(preview.Output ?? site.OutputDir, root),
                Path.GetFullPath(preview.StateDir ?? ".lithosharp", root)];
            routeHeaders = changedRoutes.Where(p => DevServer.ShouldWatch(root, ignored, p.Key))
                .ToDictionary(p => p.Key, p => catalogFiles.Contains(p.Key) ? p.Value : null, StringComparer.Ordinal);
        }
        return site;
    }

    private async ValueTask<Dictionary<string, string?>> BindCompiledRoutesAsync(Type[] types,
        Dictionary<string, string?>? inputs, CancellationToken token)
    {
        var catalogs = types.Where(t => t.GetProperty("Manifest", BindingFlags.Public | BindingFlags.Static)
                ?.IsDefined(typeof(StaticSiteManifestSourceAttribute)) == true
                && t.GetCustomAttribute<StaticContentCollectionAttribute>() is { EmitStaticSiteManifest: true })
            .Select(t => t.GetProperty("Catalog", BindingFlags.Public | BindingFlags.Static)?.GetValue(null))
            .OfType<StaticContentCatalog>()
            .ToLookup(c => Path.GetFullPath(c.InputRoot.Length == 0 ? "." : c.InputRoot, root));
        strictRoots = catalogs.Select(group => group.Key).ToArray();
        catalogFiles = catalogs.SelectMany(group => group.SelectMany(c => c.Entries)
            .Where(entry => ContentInputPolicy.Classify(entry.InputPath, ContentInputProfile.Markdown) is not null)
            .Select(entry => Path.GetFullPath(entry.InputPath, group.Key))).ToHashSet(StringComparer.Ordinal);
        inputs ??= await RoutesAsync(token, initial: true);
        foreach (var path in catalogFiles)
            inputs.TryAdd(path, null);
        return inputs;
    }

    private async ValueTask<Dictionary<string, string?>?> ChangedRoutesAsync(IReadOnlySet<string>? added, CancellationToken token)
    {
        if (strictRoots.Length == 0)
            return null;
        var current = await RoutesAsync(token, added);
        var changed = current.Count != routeHeaders.Count ||
            current.Any(p => !routeHeaders.TryGetValue(p.Key, out var old) || old != p.Value) ||
            added?.Any(path => current.ContainsKey(path) && !catalogFiles.Contains(path)) == true;
        return changed ? current : null;
    }

    private async Task<Dictionary<string, string?>> RoutesAsync(CancellationToken token,
        IReadOnlySet<string>? added = null, bool initial = false)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var directory in strictRoots.Where(Directory.Exists))
        {
            foreach (var input in ContentPath.Discover(directory, ContentInputProfile.Markdown, token).Files)
            {
                var path = input.FullPath;
                if (!DevServer.ShouldWatch(root, ignored, path))
                    continue;
                var key = Path.GetFullPath(input.RelativePath, directory);
                if (!catalogFiles.Contains(key) && (initial || routeHeaders.ContainsKey(key) && added?.Contains(key) != true))
                {
                    result[key] = null;
                    continue;
                }
                byte[] bytes;
                try
                {
                    bytes = await SiteBuild.ReadSnapshotAsync(path, token);
                }
                catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    continue;
                }
                var header = ContentLoader.ReadHeader(path, System.Text.Encoding.UTF8.GetString(bytes), token);
                result[key] = ContentLoader.Metadata(header.Yaml, path, token).GetValueOrDefault("route") as string;
            }
        }
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        if (renderer is not null)
        {
            await renderer.DisposeAsync();
            renderer = null;
        }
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
