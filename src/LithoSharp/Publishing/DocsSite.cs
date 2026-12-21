using System.Text.Json.Serialization;
using LithoSharp.Configuration;

namespace LithoSharp;

internal sealed record DocsSite
{
    [JsonPropertyName("$schema")] public string? Schema { get; init; }
    public SiteSettings Site { get; init; } = new();
    public DocsSiteTemplate Template { get; init; } = new();
    public string Footer { get; init; } = "";
    public SiteStyles Theme { get; init; } = new();
    public string ContentDir { get; init; } = "content";
    public string PublicDir { get; init; } = "public";
    public string OutputDir { get; init; } = "dist";
    public string RoutePrefix { get; init; } = "";
    public string UrlStyle { get; init; } = "html";
    public bool StripLeadingH1 { get; init; } = true;
    public bool RewriteRelativeMarkdownLinks { get; init; } = true;
    public ApiProjects Api { get; init; } = new();
    public bool AgentReady { get; init; } = true;
    public bool Blog { get; init; }
    public bool Okf { get; init; }
    [JsonIgnore] public IReadOnlyList<GuideSource> Pages { get; init; } = [];
    [JsonIgnore] public Func<NavigationContext, HtmlNode>? Navigation { get; init; }
    [JsonIgnore] internal Uri BaseUri => new(Site.BaseUrl.TrimEnd('/') + "/");

    internal void Validate()
    {
        if (Site is null || string.IsNullOrWhiteSpace(Site.Title) || string.IsNullOrWhiteSpace(Site.Language)
            || !Uri.TryCreate(Site.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Query != "" || uri.Fragment != "" || uri.UserInfo != "")
            throw new InvalidDataException("Provide site.title, site.language and an absolute HTTP(S) site.baseUrl.");
        if (Template is null || Theme?.CssFiles is null || Api?.Projects is null || Footer is null || RoutePrefix is null
            || string.IsNullOrWhiteSpace(ContentDir) || string.IsNullOrWhiteSpace(PublicDir) || string.IsNullOrWhiteSpace(OutputDir))
            throw new InvalidDataException("Invalid or null site configuration.");
        if (UrlStyle is not ("html" or "clean"))
            throw new InvalidDataException("urlStyle must be html or clean.");
        if (RoutePrefix.Length != 0)
            RouteGraph.ValidatePath(RoutePrefix.Trim('/'));
    }
}

internal sealed record SiteStyles
{
    public string[] CssFiles { get; init; } = [];
}

internal sealed record ApiProjects
{
    public string[] Projects { get; init; } = [];
}

internal sealed record GuideSource(string Path, string Markdown);
internal sealed record NavigationEntry(string Url, string Title, string Group);
internal sealed record NavigationContext(string Url, string Language, IReadOnlyList<NavigationEntry> Entries);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(DocsSite))]
[JsonSerializable(typeof(BuildState))]
[JsonSerializable(typeof(DeployFile[]))]
[JsonSerializable(typeof(CompilerRequest))]
[JsonSerializable(typeof(CompilerResponse))]
internal partial class SiteJson : JsonSerializerContext;
