using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.Pages;

namespace LithoSharp;

/// <summary>Renders a reusable site component.</summary>
internal interface ISiteComponent<TProps>
{
    /// <summary>Renders the component.</summary>
    IHtmlContent Render(TProps props, ComponentRenderingContext context);
}

internal sealed class ComponentRenderingContext
{
    internal ComponentRenderingContext(SiteSettings site) => Site = site;
    public SiteSettings Site { get; }
    public SiteText Text => SiteText.English;
    public SiteThemeOptions Theme { get; } = new();
    public AssetRegistry Assets { get; init; } = AssetRegistry.Empty;
    public DocumentSemanticDocument? Document { get; init; }
    public DocumentSemanticSnapshot? DocumentSemantics { get; init; }
    internal bool SuppressPublicMarkdown { get; init; }
    internal CancellationToken Cancellation { get; init; }
    public static ComponentRenderingContext Create(SiteSettings site) => new(site ?? throw new ArgumentNullException(nameof(site)));

    /// <summary>Renders a component with this context.</summary>
    /// <exception cref="ArgumentNullException">The component is null.</exception>
    /// <exception cref="InvalidOperationException">The component returns null.</exception>
    public IHtmlContent Render<TProps>(ISiteComponent<TProps> component, TProps props)
    {
        ArgumentNullException.ThrowIfNull(component);
        return component.Render(props, this)
            ?? throw new InvalidOperationException($"Site component '{component.GetType().FullName}' returned null.");
    }
}
