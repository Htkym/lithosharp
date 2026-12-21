namespace LithoSharp;

/// <summary>Declares one transformed asset output.</summary>
internal sealed class SiteAssetOutput
{
    /// <summary>Creates a named output with a contained relative path before fingerprinting.</summary>
    /// <exception cref="ArgumentException">The identifier or relative path is invalid.</exception>
    public SiteAssetOutput(string id, string relativeOutputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = new Build.BuildNodeId(id).Value;
        RelativeOutputPath = Routing.SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
    }
    public string Id { get; }
    public string RelativeOutputPath { get; }
}
