namespace LithoSharp.Configuration;

/// <summary>
/// Core information about the generated web site.
/// </summary>
public sealed class SiteSettings
{
    /// <summary>Site name.</summary>
    public string Title { get; init; } = "My Site";

    /// <summary>Site description.</summary>
    public string Description { get; init; } = "A static site built with LithoSharp.";

    /// <summary>Base URL the site is published at (for example on GitHub Pages).</summary>
    public string BaseUrl { get; init; } = "https://example.com/";

    /// <summary>Language code for the site.</summary>
    public string Language { get; init; } = "en";

    /// <summary>Default time zone used when rendering post dates.</summary>
    public string TimeZone { get; init; } = "UTC";
}
