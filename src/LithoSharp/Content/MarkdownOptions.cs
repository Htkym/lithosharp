using Syntamark;

namespace LithoSharp.Content;

/// <summary>Selects Markdown interpretation independently of front matter binding and publication policy.</summary>
internal sealed record MarkdownOptions
{
    /// <summary>The CommonMark 0.31.2 profile without documentation extensions.</summary>
    public const string CommonMarkProfile = MarkdownProfile.CommonMark;

    /// <summary>The documentation profile with footnotes and structured directives.</summary>
    public const string DocumentationProfile = MarkdownProfile.Documentation;

    public string ProfileId { get; init; } = DocumentationProfile;

    /// <summary>Explicitly registered typed components. Only the documentation profile enables their syntax.</summary>
    public MarkdownComponentRegistry? Components { get; init; }

    internal string Fingerprint => ProfileId + "/components=" + (Components?.Fingerprint ?? "none");

    internal void Validate()
    {
        if (ProfileId is not (CommonMarkProfile or DocumentationProfile))
            throw new ArgumentException("Select a supported Markdown profile identifier.", nameof(ProfileId));
        if (Components is not null && ProfileId != DocumentationProfile)
            throw new ArgumentException("Registered Markdown components require the documentation profile.", nameof(Components));
    }
}
