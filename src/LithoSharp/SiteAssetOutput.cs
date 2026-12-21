namespace LithoSharp;

internal sealed class SiteAssetOutput
{
    public SiteAssetOutput(string id, string relativeOutputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = new Build.BuildNodeId(id).Value;
        RelativeOutputPath = Routing.SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
    }
    public string Id { get; }
    public string RelativeOutputPath { get; }
}
