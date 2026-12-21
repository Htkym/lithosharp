using System.Reflection;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp;

internal sealed class SiteAsset
{
    public SiteAsset(string id, string inputRoot, string relativeInputPath, string relativeOutputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputRoot);
        ArgumentNullException.ThrowIfNull(relativeInputPath);
        ArgumentNullException.ThrowIfNull(relativeOutputPath);
        Id = new BuildNodeId(id).Value;
        InputRoot = Path.GetFullPath(inputRoot);
        RelativeInputPath = SiteRoute.NormalizeRelativeOutputPath(relativeInputPath);
        RelativeOutputPath = SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
    }

    public SiteAsset(string id, string inputRoot, string relativeInputPath, string relativeOutputPath, ImageMetadata imageMetadata)
        : this(id, inputRoot, relativeInputPath, relativeOutputPath)
    {
        ArgumentNullException.ThrowIfNull(imageMetadata);
        if (imageMetadata.Provenance != ImageMetadataProvenance.Declared)
            throw new ArgumentException("Source declarations must use Declared image metadata.", nameof(imageMetadata));
        ImageMetadata = imageMetadata;
    }

    public string Id { get; }
    public string InputRoot { get; }
    public string RelativeInputPath { get; }
    public string RelativeOutputPath { get; }
    public ImageMetadata? ImageMetadata { get; }
}

internal sealed class AssetUrl
{
    internal AssetUrl(SiteAsset asset, SiteRoute route)
    {
        Asset = asset;
        Route = route;
    }

    public SiteAsset Asset { get; }
    public SiteRoute Route { get; }
    public string Value => Route.PublicPath;
    public string Fingerprint { get; internal init; } = string.Empty;
    public string Integrity { get; internal init; } = string.Empty;
    public HtmlAttributeValue ToAttributeValue() => new(Value);
    public override string ToString() => Value;
}

internal sealed class AssetRegistryException : InvalidOperationException
{
    internal AssetRegistryException(SiteDiagnostic diagnostic) : base(diagnostic.Message) => Diagnostic = diagnostic;
    public SiteDiagnostic Diagnostic { get; }
}
