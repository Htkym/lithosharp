using LithoSharp.Routing;

namespace LithoSharp;

public sealed class SiteGenerationResult
{
    internal SiteGenerationResult(string outputDirectory, IReadOnlyList<string> files)
    {
        OutputDirectory = outputDirectory;
        GeneratedFiles = files;
    }

    public string OutputDirectory { get; }
    public IReadOnlyList<string> GeneratedFiles { get; }
    public IReadOnlyList<SiteRoute> Routes { get; internal init; } = [];
}
