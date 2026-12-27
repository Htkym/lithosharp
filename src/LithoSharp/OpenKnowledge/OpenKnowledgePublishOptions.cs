using LithoSharp.Content;
using LithoSharp.OpenKnowledge;
using LithoSharp.Quality;

namespace LithoSharp;

public class OpenKnowledgePublishOptions
{
    public string RoutePrefix { get; set; } = "knowledge";
    public string[] IncludePaths { get; set; } = [];
    public string[] ExcludePaths { get; set; } = ["raw/", "archive/"];
    public string[] ExcludeTypes { get; set; } = ["raw-source"];
    public bool IncludeDrafts { get; set; }
    public bool IncludeDeprecated { get; set; } = true;
    public bool IncludeLogs { get; set; }
    public bool IncludeAuxiliary { get; set; }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(RoutePrefix) || IncludePaths is null || ExcludePaths is null
            || ExcludeTypes is null || ExcludeTypes.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("An OKF bundle requires a routePrefix and valid publication filters.");
        RouteGraph.ValidatePath(RoutePrefix);
        foreach (var path in IncludePaths.Concat(ExcludePaths))
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException("OKF path filters must be relative files or directory prefixes.");
            RouteGraph.ValidatePath(path.EndsWith('/') ? path[..^1] : path);
        }
    }

    internal bool Includes(string path)
    {
        bool Matches(string filter, StringComparison comparison) => filter.EndsWith('/')
            ? path.StartsWith(filter, comparison)
            : path.Equals(filter, comparison);
        return (IncludePaths.Length == 0 || IncludePaths.Any(filter => Matches(filter, StringComparison.Ordinal)))
            && !ExcludePaths.Any(filter => Matches(filter, StringComparison.OrdinalIgnoreCase));
    }

    internal bool Includes(OkfDocument document) =>
        Includes(document.Path) && (IncludeLogs || document.Kind != ContentInputKind.Log)
        && (document.Metadata is not { } metadata || !ExcludeTypes.Contains(metadata.Type, StringComparer.OrdinalIgnoreCase)
            && metadata.Status switch
            {
                "stable" => true,
                "draft" => IncludeDrafts,
                "deprecated" => IncludeDeprecated,
                _ => false
            });
}

public sealed class OpenKnowledgeBundleMount : OpenKnowledgePublishOptions
{
    public string Path { get; set; } = "";

    internal string DirectoryFor(string root)
    {
        var directory = AtomicPublisher.Normalize(System.IO.Path.GetFullPath(Path, root));
        if (!AtomicPublisher.Contains(System.IO.Path.GetDirectoryName(root) ?? root, directory)
            || AtomicPublisher.Contains(directory, root))
            throw new InvalidDataException($"The OKF bundle must be inside the project or a sibling directory: {Path}");
        GeneratedSiteInspector.EnsureSafeAncestors(directory);
        return directory;
    }
}
