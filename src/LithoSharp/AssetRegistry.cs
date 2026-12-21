using System.Reflection;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp;

internal sealed partial class AssetRegistry
{
    private readonly IReadOnlyDictionary<string, RegisteredAsset> assets;
    private readonly IReadOnlyList<BuildNode>? additionalNodes;
    internal static string CaptureRendererIdentity(Delegate renderer, Type? layoutType = null)
    {
        var method = renderer.Method;
        var token = TryGetMetadataToken(method);
        var identity = $"{AssemblyIdentity(method.Module.Assembly)}:{method.Module.ModuleVersionId:N}:{token}:{method.DeclaringType?.AssemblyQualifiedName}:{method}";
        return layoutType is null
            ? identity
            : $"{identity}|layout:{AssemblyIdentity(layoutType.Assembly)}:{layoutType.Module.ModuleVersionId:N}:{layoutType.FullName}";

        static string AssemblyIdentity(Assembly assembly) => assembly.FullName ?? assembly.GetName().Name ?? "unknown";
        static string TryGetMetadataToken(MethodInfo method)
        {
            try
            {
                return method.MetadataToken.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (InvalidOperationException)
            {
                return "dynamic";
            }
        }
    }
    internal IReadOnlySet<string> ExecutedTransformNodes { get; private init; } = new HashSet<string>(StringComparer.Ordinal);

    internal static AssetRegistry Empty { get; } = new(
        new ReadOnlyDictionary<string, RegisteredAsset>(new Dictionary<string, RegisteredAsset>(StringComparer.Ordinal)));

    internal static async Task<AssetRegistry> CreateAsync(
        IEnumerable<SiteAsset> definitions,
        string? baseUrl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var map = new Dictionary<string, RegisteredAsset>(StringComparer.Ordinal);
        foreach (var asset in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(asset);
            if (map.ContainsKey(asset.Id))
                throw new ArgumentException($"Asset identifier '{asset.Id}' is registered more than once.", nameof(definitions));
            var sourcePath = Path.GetFullPath(Path.Combine(asset.InputRoot, asset.RelativeInputPath.Replace('/', Path.DirectorySeparatorChar)));
            await using var source = BuildInputFingerprint.OpenVerifiedContainedRead(asset.InputRoot, sourcePath, asynchronous: true);
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            var bytes = buffer.ToArray();
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var outputPath = FingerprintedPath(asset.RelativeOutputPath, hash);
            map.Add(asset.Id, new RegisteredAsset(asset, bytes, hash, SiteRoute.ForFile(EscapeRoutePath(outputPath), baseUrl)));
        }

        return new AssetRegistry(new ReadOnlyDictionary<string, RegisteredAsset>(map));
    }

    internal static async Task<AssetRegistry> CreateAsync(
        IEnumerable<SiteAsset> definitions,
        IEnumerable<SiteAssetTransform> transforms,
        string? publicDirectory,
        string? cacheDirectory,
        string? baseUrl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transforms);
        var declarations = transforms.ToArray();
        if (declarations.Any(t => t is null) || declarations.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != declarations.Length)
            throw new ArgumentException("Transform identifiers must be distinct and declarations must not be null.", nameof(transforms));
        var registry = await CreateAsync(definitions, baseUrl, cancellationToken).ConfigureAwait(false);
        var map = registry.assets.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        if (publicDirectory is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(publicDirectory);
            var publicRoot = Path.GetFullPath(publicDirectory);
            foreach (var sourcePath in EnumeratePublicFiles(publicRoot, cancellationToken))
            {
                var relative = Path.GetRelativePath(publicRoot, sourcePath).Replace(Path.DirectorySeparatorChar, '/');
                var asset = new SiteAsset("public:" + relative, publicRoot, relative, relative);
                await using var source = BuildInputFingerprint.OpenVerifiedContainedRead(publicRoot, sourcePath, asynchronous: true);
                using var buffer = new MemoryStream();
                await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
                var bytes = buffer.ToArray();
                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                map.Add(asset.Id, new RegisteredAsset(asset, bytes, hash, SiteRoute.ForFile(EscapeRoutePath(relative), baseUrl)));
            }
        }
        var ids = map.Keys.ToHashSet(StringComparer.Ordinal);
        var declaredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var transform in declarations)
        {
            foreach (var input in transform.Inputs)
                if (!map.TryGetValue(input.Id, out var registered) || !ReferenceEquals(registered.Asset, input))
                    throw new ArgumentException($"Transform input '{input.Id}' is not registered.", nameof(transforms));
            foreach (var output in transform.Outputs)
                if (!ids.Add(output.Id) || !declaredPaths.Add(output.RelativeOutputPath))
                    throw new ArgumentException($"Transform output '{output.Id}' repeats an identifier or output path.", nameof(transforms));
        }
        var nodes = registry.CreateBuildNodes().ToList();
        var executedTransforms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in map.Values.Where(value => !registry.assets.ContainsKey(value.Asset.Id)))
            nodes.Add(CopyNode(value));
        foreach (var transform in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (transform.ValidateInputs is not null)
                await transform.ValidateInputs(cancellationToken).ConfigureAwait(false);
            var inputs = transform.Inputs.ToDictionary(input => input, input => map[input.Id].Bytes);
            var inputUrls = transform.Inputs.ToDictionary(input => input, input => Url(map[input.Id]));
            var key = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                transform.Id,
                transform.ImplementationFingerprint,
                Handler = CaptureRendererIdentity(transform.Handler),
                Validator = transform.ValidateInputs is null ? null : CaptureRendererIdentity(transform.ValidateInputs),
                Inputs = transform.Inputs.Select(input => new { input.Id, input.RelativeInputPath, Hash = map[input.Id].Fingerprint, Url = map[input.Id].Route.PublicPath }),
                CacheVersion = 2,
                Outputs = transform.Outputs.Select(output => new { output.Id, output.RelativeOutputPath, output.MediaType })
            }))));
            var cachePath = cacheDirectory is null ? null : Path.Combine(Path.GetFullPath(cacheDirectory), key + ".json");
            var cached = cachePath is null ? null : ReadTransformCache(cachePath, key, transform);
            if (cached is null)
            {
                executedTransforms.Add("asset-transform:" + transform.Id);
                var context = new SiteAssetTransformContext(inputs, transform.Outputs, inputUrls);
                await transform.Handler(context, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var output in transform.Outputs)
                    if (!context.Written.ContainsKey(output.Id))
                        throw new InvalidOperationException($"Transform '{transform.Id}' did not write output '{output.Id}'.");
                cached = context.Written.ToDictionary(pair => pair.Key,
                    pair => new CachedOutput(pair.Key, pair.Value, Convert.ToHexStringLower(SHA256.HashData(pair.Value)),
                        CachedImageMetadata.From(context.ImageMetadata.GetValueOrDefault(pair.Key)), string.Empty), StringComparer.Ordinal);
                if (cachePath is not null)
                    WriteTransformCache(cachePath, key, cached);
            }
            var owner = new BuildNodeId("asset-transform:" + transform.Id);
            foreach (var output in transform.Outputs)
            {
                var bytes = cached[output.Id].Bytes;
                var synthetic = new SiteAsset(output.Id, Path.GetPathRoot(Environment.CurrentDirectory)!, output.RelativeOutputPath, output.RelativeOutputPath);
                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                map.Add(output.Id, new RegisteredAsset(synthetic, bytes, hash,
                    SiteRoute.ForFile(EscapeRoutePath(FingerprintedPath(output.RelativeOutputPath, hash)), baseUrl), output, cached[output.Id].Metadata?.ToMetadata()));
            }
            nodes.Add(new BuildNode(owner,
                transform.Inputs.Select(input => BuildInput.FromFile(input.RelativeInputPath, map[input.Id].Fingerprint))
                    .Append(BuildInput.FromConfiguration("transform", key)),
                transform.Inputs.Select(input => new BuildNodeId("asset:" + input.Id)),
                transform.Outputs.Select(output => new BuildArtifact(new BuildArtifactId("asset:" + output.Id), owner, map[output.Id].Route.RelativeOutputPath))));
        }
        return new AssetRegistry(new ReadOnlyDictionary<string, RegisteredAsset>(map), nodes.AsReadOnly())
        { ExecutedTransformNodes = executedTransforms };
    }

    private static IEnumerable<string> EnumeratePublicFiles(string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(directory)!, directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Public entry '{entry}' must not be a symbolic link.");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var file in EnumeratePublicFiles(entry, cancellationToken))
                    yield return file;
            }
            else
                yield return entry;
        }
    }

    private static BuildNode CopyNode(RegisteredAsset value) => new(new BuildNodeId("asset:" + value.Asset.Id),
        [BuildInput.FromFile(value.Asset.RelativeInputPath, value.Fingerprint),
         BuildInput.FromConfiguration("image-metadata", JsonSerializer.Serialize(value.Asset.ImageMetadata))],
        artifacts: [new BuildArtifact(new BuildArtifactId("asset:" + value.Asset.Id), new BuildNodeId("asset:" + value.Asset.Id), value.Route.RelativeOutputPath)]);

    internal AssetRegistry WithGenerated(IEnumerable<SiteGeneratedAsset> declarations, string baseUrl)
    {
        var values = declarations.ToArray();
        if (values.Length == 0)
            return this;
        var map = assets.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var nodes = CreateBuildNodes().ToList();
        foreach (var value in values)
        {
            ArgumentNullException.ThrowIfNull(value);
            var synthetic = new SiteAsset(value.Id, Path.GetPathRoot(Environment.CurrentDirectory)!,
                value.RelativeOutputPath, value.RelativeOutputPath);
            var hash = Convert.ToHexStringLower(SHA256.HashData(value.Bytes));
            if (!map.TryAdd(value.Id, new RegisteredAsset(synthetic, value.Bytes, hash,
                    SiteRoute.ForFile(EscapeRoutePath(value.RelativeOutputPath), baseUrl))))
                throw new ArgumentException($"Asset identifier '{value.Id}' is registered more than once.", nameof(declarations));
            var owner = new BuildNodeId("asset:" + value.Id);
            nodes.Add(new BuildNode(owner,
                value.Inputs.Append(BuildInput.FromValue("asset.bytes", hash)),
                value.ReferencedAssetIds.Select(id => new BuildNodeId("asset:" + id)),
                [new BuildArtifact(new BuildArtifactId("asset:" + value.Id), owner, value.RelativeOutputPath)]));
        }
        foreach (var value in values)
            foreach (var id in value.ReferencedAssetIds)
                if (!map.ContainsKey(id))
                    throw new ArgumentException($"Asset '{value.Id}' references unregistered asset '{id}'.");
        return new AssetRegistry(new ReadOnlyDictionary<string, RegisteredAsset>(map), nodes.AsReadOnly())
        { ExecutedTransformNodes = ExecutedTransformNodes };
    }

    private static AssetUrl Url(RegisteredAsset value) => new(value.Asset, value.Route) { Fingerprint = value.Fingerprint, Integrity = value.Integrity };
    private AssetRegistry(IReadOnlyDictionary<string, RegisteredAsset> assets, IReadOnlyList<BuildNode>? additionalNodes = null)
    {
        this.assets = assets;
        this.additionalNodes = additionalNodes;
    }

    public AssetUrl GetUrl(SiteAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return assets.TryGetValue(asset.Id, out var value) && ReferenceEquals(value.Asset, asset)
            ? new AssetUrl(value.Asset, value.Route) { Fingerprint = value.Fingerprint, Integrity = value.Integrity }
            : throw new AssetRegistryException(new SiteDiagnostic(
                "LSA001", SiteDiagnosticSeverity.Error,
                $"Asset '{asset.Id}' is not registered."));
    }

    public Stream OpenRead(SiteAssetOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return assets.TryGetValue(output.Id, out var value) && ReferenceEquals(value.Output, output) ? new MemoryStream(value.Bytes, writable: false) : throw new AssetRegistryException(new SiteDiagnostic("LSA001", SiteDiagnosticSeverity.Error, $"Asset output '{output.Id}' is not registered."));
    }

    public AssetUrl GetUrl(SiteAssetOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return assets.TryGetValue(output.Id, out var value) && ReferenceEquals(value.Output, output)
            ? new AssetUrl(value.Asset, value.Route) { Fingerprint = value.Fingerprint, Integrity = value.Integrity }
            : throw new AssetRegistryException(new SiteDiagnostic("LSA001", SiteDiagnosticSeverity.Error, $"Asset output '{output.Id}' is not registered."));
    }

    public ImageMetadata? GetImageMetadata(SiteAsset asset)
    {
        _ = GetUrl(asset);
        return assets[asset.Id].Metadata ?? asset.ImageMetadata;
    }

    public ImageMetadata? GetImageMetadata(SiteAssetOutput output)
    {
        _ = GetUrl(output);
        return assets[output.Id].Metadata;
    }

    public IReadOnlyList<BuildNode> BuildNodes => CreateBuildNodes();
}
