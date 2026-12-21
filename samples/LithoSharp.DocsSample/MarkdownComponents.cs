using LithoSharp;

public static class DocsSampleComponents
{
    public static HtmlNode Render(string name, IReadOnlyDictionary<string, object?> attributes)
    {
        if (name != "version-badge")
            throw new InvalidDataException($"Unknown component '{name}'.");
        var result = GeneratedVersionBadges.Binder.Bind(attributes);
        if (!result.IsSuccess || result.Value is not { } badge)
            throw new InvalidDataException(string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return new HtmlNode("span", "Version " + badge.Version).With(
            ("class", "version-badge"), ("data-stability", badge.Stability.ToString()));
    }
}
