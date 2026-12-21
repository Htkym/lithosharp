using LithoSharp;
using LithoSharp.Content;

[StaticContentCollection(typeof(ExampleFrontMatter), typeof(ContentEntry<ExampleFrontMatter, string>),
    "website-examples", InputRoot = "examples", EmitJsonSchema = true, EmitStaticSiteManifest = true)]
public static partial class GeneratedExamples { }

public enum ExampleStatus { Draft, Published }

public sealed class ExampleFrontMatter
{
    public required string Title { get; init; }
    public required string Locale { get; init; }
    public ExampleStatus Status { get; init; }
    [ContentRequiredWhen("status", "Published")]
    public string? SupportedVersion { get; init; }
}

[StaticContentCollection(typeof(VersionBadgeProps), typeof(string), "website-badges", EmitJsonSchema = true)]
public static partial class GeneratedBadges { }

public sealed class VersionBadgeProps
{
    public required string Version { get; init; }
}

internal static class WebsiteComponents
{
    internal static HtmlNode Render(string name, IReadOnlyDictionary<string, object?> attributes)
    {
        if (name != "version-badge")
            throw new InvalidDataException($"Unknown component '{name}'.");
        var result = GeneratedBadges.Binder.Bind(attributes);
        if (!result.IsSuccess || result.Value is not { } badge)
            throw new InvalidDataException(string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return new HtmlNode("span", "v" + badge.Version).With(("class", "website-version"));
    }
}
