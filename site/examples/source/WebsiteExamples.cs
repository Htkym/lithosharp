namespace LithoSharp.Website.Examples;

/// <summary>Functions shared by the published snippets and their explicitly mapped tests.</summary>
public static class WebsiteExamples
{
    /// <summary>Checks an explicitly supplied supported version for published content.</summary>
    /// <param name="draft">Whether publication is disabled.</param>
    /// <param name="supportedVersion">The declared product version.</param>
    /// <returns>True when a draft or a document with a nonblank version is supplied.</returns>
    public static bool HasPublishedVersion(bool draft, string? supportedVersion)
        => draft || !string.IsNullOrWhiteSpace(supportedVersion);
}
