using System.Text.Json.Serialization;
using LithoSharp.Configuration;

namespace LithoSharp;

public sealed class DocsSite
{
    [JsonInclude, JsonPropertyName("$schema")] internal string? Schema { get; set; }
    public SiteSettings Site { get; set; } = new();
    public DocsSiteTemplate Template { get; set; } = new();
    public string Footer { get; set; } = "";
    public SiteStyles Theme { get; set; } = new();
    public string ContentDir { get; set; } = "content";
    public string PublicDir { get; set; } = "public";
    public string OutputDir { get; set; } = "dist";
    public string RoutePrefix { get; set; } = "";
    public string UrlStyle { get; set; } = "html";
    public bool StripLeadingH1 { get; set; } = true;
    public bool RewriteRelativeMarkdownLinks { get; set; } = true;
    public ApiProjects Api { get; set; } = new();
    public SidebarGroup[] Sidebar { get; set; } = [];
    public SiteLocale[] Locales { get; set; } = [];
    public bool AgentReady { get; set; } = true;
    public SocialCards? Cards { get; set; }
    public bool Blog { get; set; }
    public bool Okf { get; set; }
    /// <summary>Gets or sets the OKF bundles to publish alongside the site's Markdown files. Defaults to an empty array.</summary>
    public OpenKnowledgeBundleMount[] Bundles { get; set; } = [];
    [JsonIgnore] public IReadOnlyList<GuideSource> Pages { get; init; } = [];
    [JsonIgnore] public IReadOnlyDictionary<string, byte[]> Assets { get; init; } = new Dictionary<string, byte[]>();
    [JsonIgnore] public Func<string, IReadOnlyDictionary<string, object?>, HtmlNode>? Component { get; init; }
    [JsonIgnore] public Func<NavigationContext, HtmlNode>? Navigation { get; init; }
    [JsonIgnore] internal Uri BaseUri => new(Site.BaseUrl.TrimEnd('/') + "/");

    public static async Task<DocsSite> FromOpenKnowledgeAsync(string inputDirectory, SiteSettings site,
        DateTimeOffset? asOf = null, bool includeDrafts = true, CancellationToken cancellationToken = default)
    {
        var bundle = await OpenKnowledge.OkfBundle.ReadAsync(inputDirectory,
            new() { AsOf = asOf, BaseUrl = site.BaseUrl }, cancellationToken);
        return bundle.CreateSite(site, includeDrafts);
    }

    /// <summary>Creates a site from a captured OKF bundle using the supplied route prefix and publication filters.</summary>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static async Task<DocsSite> FromOpenKnowledgeAsync(string inputDirectory, SiteSettings site,
        OpenKnowledgePublishOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var bundle = await OpenKnowledge.OkfBundle.ReadAsync(inputDirectory,
            new() { BaseUrl = site.BaseUrl }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return bundle.Project(new DocsSite { Site = site }, options);
    }

    public async Task<IReadOnlyList<string>> BuildAsync(string projectDirectory, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath("lithosharp.json", projectDirectory);
        var output = await new SiteBuild(mdx: Renderer).RunAsync(new(path, Definition: this), cancellationToken);
        return output.Files;
    }

    [JsonIgnore] public IMarkdownRenderer? Renderer { get; init; }

    internal void Validate()
    {
        if (Site is null || Site.Description is null || string.IsNullOrWhiteSpace(Site.TimeZone)
            || string.IsNullOrWhiteSpace(Site.Title) || string.IsNullOrWhiteSpace(Site.Language)
            || !Uri.TryCreate(Site.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Query != "" || uri.Fragment != "" || uri.UserInfo != "")
            throw new InvalidDataException("Provide site.title, site.language, site.timeZone and an absolute HTTP(S) site.baseUrl.");
        if (Template is null || Theme?.CssFiles is null || Api?.Projects is null || Api.OpenApi is null || Locales is null || Sidebar is null || Footer is null || RoutePrefix is null || Bundles is null
            || string.IsNullOrWhiteSpace(ContentDir) || string.IsNullOrWhiteSpace(PublicDir) || string.IsNullOrWhiteSpace(OutputDir))
            throw new InvalidDataException("Invalid or null site configuration.");
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mount in Bundles)
        {
            if (mount is null || string.IsNullOrWhiteSpace(mount.Path) || Path.IsPathRooted(mount.Path)
                || mount.Path.Contains(':') || mount.Path.StartsWith('\\'))
                throw new InvalidDataException("Provide a relative bundles.path for each OKF bundle.");
            mount.Validate();
            if (!prefixes.Add(mount.RoutePrefix))
                throw new InvalidDataException("Each OKF bundle requires a unique routePrefix.");
        }
        if (Theme.CssFiles.Any(string.IsNullOrWhiteSpace) || Theme.CssFiles.Distinct(StringComparer.Ordinal).Count() != Theme.CssFiles.Length)
            throw new InvalidDataException("theme.cssFiles must contain unique stylesheet paths.");
        if (Api.Projects.Any(p => string.IsNullOrWhiteSpace(p) || Path.GetExtension(p).ToLowerInvariant() is not (".csproj" or ".slnx"))
            || Api.Projects.Distinct(StringComparer.Ordinal).Count() != Api.Projects.Length)
            throw new InvalidDataException("api.projects must contain unique .csproj or .slnx paths.");
        if (Api.OpenApi.Any(p => string.IsNullOrWhiteSpace(p) || !p.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            || Api.OpenApi.Distinct(StringComparer.Ordinal).Count() != Api.OpenApi.Length)
            throw new InvalidDataException("api.openapi must contain unique JSON paths.");
        if (Sidebar.Any(g => g is null || string.IsNullOrWhiteSpace(g.Title) || g.Pages is null || g.Pages.Any(string.IsNullOrWhiteSpace))
            || Sidebar.Select(g => g.Title).Distinct(StringComparer.Ordinal).Count() != Sidebar.Length)
            throw new InvalidDataException("Provide unique sidebar titles and valid pages.");
        if (Locales.Any(l => l is null || string.IsNullOrWhiteSpace(l.Code) || l.Code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
                || string.IsNullOrWhiteSpace(l.Label) || l.Prefix is null)
            || Locales.Select(l => l.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Locales.Length
            || Locales.Select(l => l.Prefix.Trim('/')).Distinct(StringComparer.Ordinal).Count() != Locales.Length)
            throw new InvalidDataException("Provide unique locale codes and prefixes with nonempty labels.");
        foreach (var prefix in Locales.Select(l => l.Prefix).Concat(Sidebar.Select(g => g.Prefix)))
            if (prefix?.Trim('/') is { Length: > 0 } path)
                RouteGraph.ValidatePath(path);
        if (Cards is not null && (Cards.Format is not ("png" or "webp") || string.IsNullOrWhiteSpace(Cards.Font)))
            throw new InvalidDataException("Raster cards require a font and a png or webp format.");
        if (UrlStyle is not ("html" or "clean"))
            throw new InvalidDataException("urlStyle must be html or clean.");
        if (RoutePrefix.Length != 0)
            RouteGraph.ValidatePath(RoutePrefix.Trim('/'));
    }
}

public sealed class SiteStyles
{
    public string[] CssFiles { get; set; } = [];
}

public sealed class ApiProjects
{
    public string[] Projects { get; set; } = [];
    [JsonPropertyName("openapi")]
    public string[] OpenApi { get; set; } = [];
}

public sealed class SidebarGroup
{
    public string Title { get; set; } = "";
    public string? Prefix { get; set; }
    public string[] Pages { get; set; } = [];
    public bool Collapsed { get; set; }
}

public sealed class SiteLocale
{
    public string Code { get; set; } = "";
    public string Label { get; set; } = "";
    public string Prefix { get; set; } = "";
}

public sealed class SocialCards(string Font, string Format)
{
    public string Font { get; } = Font;
    public string Format { get; } = Format;
}
public sealed class GuideSource(string Path, string Markdown)
{
    public string Path { get; } = Path;
    public string Markdown { get; } = Markdown;
    internal IReadOnlyDictionary<string, string?>? LinkTargets { get; init; }
    internal int? OkfBodyStartLine { get; init; }
    internal HtmlNode? Appendix { get; init; }
    public string? Route { get; init; }
    public string? Title { get; init; }
    /// <summary>Supplies the guide description in place of the Markdown header's description.</summary>
    public string? Description { get; init; }
    /// <summary>Adds .NET or OpenAPI identifiers to the guide's <c>sharpdeps.symbols</c> references.</summary>
    public IReadOnlyList<string> Symbols { get; init; } = [];
    public string? Language { get; init; }
    public IReadOnlyDictionary<string, string> AnchorAliases { get; init; } = new Dictionary<string, string>();
}

public interface IMarkdownRenderer
{
    void Configure(string basePath, IReadOnlyDictionary<string, NavigationEntry> routes);
    Task<HtmlNode> RenderAsync(string root, string path, string body, CancellationToken token);
    IReadOnlyDictionary<string, byte[]> Assets { get; }
}

public sealed class NavigationEntry(string Url, string Title, string Group)
{
    public string Url { get; } = Url;
    public string Title { get; } = Title;
    public string Group { get; } = Group;
    public string Description { get; init; } = "";
}
public sealed class NavigationContext(string Url, string Language, IReadOnlyList<NavigationEntry> Entries)
{
    public string Url { get; } = Url;
    public string Language { get; } = Language;
    public IReadOnlyList<NavigationEntry> Entries { get; } = Entries;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(DocsSite))]
[JsonSerializable(typeof(Dictionary<string, SidebarLink[]>), TypeInfoPropertyName = "SidebarLinks")]
[JsonSerializable(typeof(BuildState))]
[JsonSerializable(typeof(Searching.SearchSnapshot))]
[JsonSerializable(typeof(StageCacheIndex))]
[JsonSerializable(typeof(CachedArticle))]
[JsonSerializable(typeof(MdxStage))]
[JsonSerializable(typeof(Dictionary<string, byte[]>), TypeInfoPropertyName = "Artifacts")]
[JsonSerializable(typeof(DeployFile[]))]
[JsonSerializable(typeof(CompilerRequest))]
[JsonSerializable(typeof(CompilerResponse))]
[JsonSerializable(typeof(SortedDictionary<string, string>), TypeInfoPropertyName = "DocMap")]
[JsonSerializable(typeof(SortedDictionary<string, bool>), TypeInfoPropertyName = "FlagMap")]
[JsonSerializable(typeof(Dictionary<string, System.Text.Json.JsonElement>), TypeInfoPropertyName = "ElementMap")]
[JsonSerializable(typeof(System.Text.Json.JsonElement[]), TypeInfoPropertyName = "Elements")]
internal partial class SiteJson : JsonSerializerContext;
