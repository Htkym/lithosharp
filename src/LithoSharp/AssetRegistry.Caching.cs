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
    internal IReadOnlyList<BuildNode> CreateBuildNodes()
    {
        if (additionalNodes is not null)
            return additionalNodes;
        return Array.AsReadOnly(assets.Values.Select(CopyNode).ToArray());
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

    internal IEnumerable<(SiteAsset Asset, SiteRoute Route)> RegisteredRoutes =>
        assets.Values.Select(value => (value.Asset, value.Route));

    private sealed record RegisteredAsset(SiteAsset Asset, byte[] Bytes, string Fingerprint, SiteRoute Route, SiteAssetOutput? Output = null, ImageMetadata? Metadata = null)
    {
        public string Integrity => "sha256-" + Convert.ToBase64String(Convert.FromHexString(Fingerprint));
    }

    private sealed record CachedImageMetadata(int? Width, int? Height, string? MediaType, ImageMetadataProvenance? Provenance)
    {
        public static CachedImageMetadata? From(ImageMetadata? value) => value is null ? null
            : new(value.Width, value.Height, value.MediaType, value.Provenance);
        public ImageMetadata ToMetadata() => new(Width ?? throw new ArgumentException("Missing image width."),
            Height ?? throw new ArgumentException("Missing image height."), MediaType ?? throw new ArgumentException("Missing image media type."),
            Provenance ?? throw new ArgumentException("Missing image provenance."));
    }
    private sealed record CachedOutput(string Id, byte[] Bytes, string Hash, CachedImageMetadata? Metadata, string AssociationHash);
    private sealed record TransformCache(int Version, string Key, Dictionary<string, CachedOutput> Outputs);

    private static Dictionary<string, CachedOutput>? ReadTransformCache(string path, string key, SiteAssetTransform transform)
    {
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(path)!, path);
        try
        {
            using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(Path.GetDirectoryName(path)!, path);
            var cache = JsonSerializer.Deserialize<TransformCache>(stream);
            if (cache is null || cache.Version != 2 || cache.Key != key || cache.Outputs is null || cache.Outputs.Count != transform.Outputs.Count)
                return null;
            var result = new Dictionary<string, CachedOutput>(StringComparer.Ordinal);
            foreach (var output in transform.Outputs)
            {
                if (!cache.Outputs.TryGetValue(output.Id, out var entry) || entry is null || entry.Bytes is null || entry.Id != output.Id
                    || entry.Hash != Convert.ToHexStringLower(SHA256.HashData(entry.Bytes))
                    || output.MediaType is not null && entry.Metadata?.MediaType != output.MediaType
                    || entry.AssociationHash != AssociationHash(key, entry))
                    return null;
                _ = entry.Metadata?.ToMetadata();
                result.Add(output.Id, entry);
            }
            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static string AssociationHash(string key, CachedOutput output) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { Version = 2, Key = key, output.Id, output.Hash, output.Metadata })));

    private static void WriteTransformCache(string path, string key, IReadOnlyDictionary<string, CachedOutput> outputs)
    {
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(path)!, path);
        var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(path)!, temp);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new TransformCache(2, key, outputs.ToDictionary(pair => pair.Key,
                    pair => pair.Value with { AssociationHash = AssociationHash(key, pair.Value) }, StringComparer.Ordinal)));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}
