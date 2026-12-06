using LithoSharp;
using LithoSharp.Content;
using LithoSharp.Pages;

namespace @union.@with;

public sealed class @field
{
    public int @union { get; set; }
    public string @closed = "";
    public string @value { get; set; } = "";
    public string @with { get; init; } = "";
    public string @args = "";
    public string @nint = "";
    public string @notnull = "";
    public string @nuint = "";
    public string @safe = "";
}

public sealed class @closed<T>;

[StaticContentCollection(typeof(@field), typeof(@closed<@field>), "guides", Site = "docs", Variant = "ja", EmitStaticSiteManifest = true)]
public static partial class @union;

[StaticContentCollection(typeof(@field), typeof(@closed<@field>), "other")]
public static partial class @dynamic;

[FixedHtmlSite("https://fixed.example/")]
public static partial class @event
{
    [FixedHtmlPage("index.html")]
    private static IHtmlContent @closed() => Html.UnsafeRaw("<h1 id='ready'>Ready</h1>");

    [FixedHtmlPage("links.html")]
    private static IHtmlContent Links() => Html.UnsafeRaw("<a href='/index.html#ready'>Go</a>");
}

internal static class GeneratedReferences
{
    internal static PageRef<@closed<@field>> Intro => @union.Pages.Intro;
    internal static FixedHtmlSitePlan HtmlPlan => @event.FixedHtmlPlan;
}
