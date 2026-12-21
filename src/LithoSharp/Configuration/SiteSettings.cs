namespace LithoSharp.Configuration;

/// <summary>
/// Core information about the generated web site.
/// </summary>
public sealed class SiteSettings
{
    /// <summary>Site name.</summary>
    public string Title { get; set; } = "My Site";

    /// <summary>Site description.</summary>
    public string Description { get; set; } = "A static site built with LithoSharp.";

    /// <summary>Base URL the site is published at (for example on GitHub Pages).</summary>
    public string BaseUrl { get; set; } = "https://example.com/";

    /// <summary>Language code for the site.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Default time zone used when rendering post dates.</summary>
    public string TimeZone { get; set; } = "UTC";
}
