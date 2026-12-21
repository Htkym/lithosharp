using LithoSharp.Content;

[StaticContentCollection(typeof(ArticleFrontMatter), typeof(ContentEntry<ArticleFrontMatter, string>), "articles", InputRoot = "typed-content", EmitStaticSiteManifest = true)]
public static partial class GeneratedArticles
{
}

public sealed class ArticleFrontMatter
{
    public required string Title { get; init; }
    public string Summary { get; init; } = string.Empty;
    public int Order { get; init; }
    public DateTimeOffset PublishedFrom { get; init; }
    public bool Draft { get; init; }
    public List<string> Tags { get; init; } = [];
    public List<string> Environments { get; init; } = [];
}

[StaticContentCollection(typeof(VersionBadgeProps), typeof(string), "version-badges")]
public static partial class GeneratedVersionBadges
{
}

public enum ReleaseStability { Preview, Stable }

public sealed class VersionBadgeProps
{
    public required string Version { get; init; }
    public ReleaseStability Stability { get; init; }
}
