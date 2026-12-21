using System.Collections.ObjectModel;
using System.Security.Cryptography;
using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp;

internal sealed class AssetRegistry
{
    private readonly IReadOnlyDictionary<string, RegisteredAsset> assets;

    private AssetRegistry(IReadOnlyDictionary<string, RegisteredAsset> assets) => this.assets = assets;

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

    public AssetUrl GetUrl(SiteAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return assets.TryGetValue(asset.Id, out var value) && ReferenceEquals(value.Asset, asset)
            ? new AssetUrl(value.Asset, value.Route) { Fingerprint = value.Fingerprint, Integrity = value.Integrity }
            : throw new AssetRegistryException(new SiteDiagnostic(
                "LSA001", SiteDiagnosticSeverity.Error,
                $"Asset '{asset.Id}' is not registered."));
    }

    public ImageMetadata? GetImageMetadata(SiteAsset asset)
    {
        _ = GetUrl(asset);
        return asset.ImageMetadata;
    }

    internal IReadOnlyList<(string RelativePath, byte[] Bytes)> Files =>
        assets.Values.OrderBy(value => value.Route.RelativeOutputPath, StringComparer.Ordinal)
            .Select(value => (value.Route.RelativeOutputPath, value.Bytes))
            .ToArray();

    private static string FingerprintedPath(string path, string hash)
    {
        var directory = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
        var file = Path.GetFileName(path);
        var extension = Path.GetExtension(file);
        var stem = extension.Length == 0 ? file : file[..^extension.Length];
        var fingerprinted = $"{stem}.{hash}{extension}";
        return directory.Length == 0 ? fingerprinted : $"{directory}/{fingerprinted}";
    }

    private static string EscapeRoutePath(string path) =>
        string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    private sealed record RegisteredAsset(SiteAsset Asset, byte[] Bytes, string Fingerprint, SiteRoute Route)
    {
        public string Integrity => "sha256-" + Convert.ToBase64String(Convert.FromHexString(Fingerprint));
    }
}
