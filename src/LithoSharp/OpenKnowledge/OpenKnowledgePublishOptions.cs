using LithoSharp.Content;
using LithoSharp.OpenKnowledge;
using LithoSharp.Quality;

namespace LithoSharp;

/// <summary>Controls which documents and files from an Open Knowledge Format bundle appear on a site.</summary>
public class OpenKnowledgePublishOptions
{
    /// <summary>Gets or sets the site-relative route prefix. The default is <c>knowledge</c>.</summary>
    public string RoutePrefix { get; set; } = "knowledge";
    /// <summary>Limits publication to exact filenames or directory prefixes ending in <c>/</c>. An empty list permits all paths before exclusions.</summary>
    public string[] IncludePaths { get; set; } = [];
    /// <summary>Excludes files and directory prefixes even when included. The defaults are <c>raw/</c> and <c>archive/</c>.</summary>
    public string[] ExcludePaths { get; set; } = ["raw/", "archive/"];
    /// <summary>Excludes concepts by type. The default list contains <c>raw-source</c>.</summary>
    public string[] ExcludeTypes { get; set; } = ["raw-source"];
    /// <summary>Gets or sets whether to publish drafts. Defaults to false.</summary>
    public bool IncludeDrafts { get; set; }
    /// <summary>Gets or sets whether to publish deprecated concepts. Defaults to true.</summary>
    public bool IncludeDeprecated { get; set; } = true;
    /// <summary>Gets or sets whether to publish <c>log.md</c> histories. Defaults to false.</summary>
    public bool IncludeLogs { get; set; }
    /// <summary>Gets or sets whether to copy auxiliary files as public assets. Defaults to false.</summary>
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

/// <summary>Adds a bundle to the site build under a unique route prefix.</summary>
public sealed class OpenKnowledgeBundleMount : OpenKnowledgePublishOptions
{
    /// <summary>Specifies a required bundle directory relative to the site project, such as <c>../knowledge</c>.</summary>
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
