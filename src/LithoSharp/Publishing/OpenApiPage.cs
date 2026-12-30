using System.Xml.Linq;
using LithoSharp.Documentation;

namespace LithoSharp;

internal static class OpenApiPage
{
    internal static string SourcePath(string id) =>
        ApiReferenceSite.RouteFor("api", id).RelativeOutputPath[..^"/index.html".Length] + ".md";

    internal static GuidePage Create(ApiMember member, DocsSite? site = null)
    {
        var path = SourcePath(member.Id);
        var heading = 0;
        var body = XElement.Parse("<div>" + member.BodyHtml + "</div>", LoadOptions.PreserveWhitespace);
        return new GuidePage(path, member.Title, null, member.Summary, "", 1, [],
            new Dictionary<Syntamark.MarkdownHeadingNode, Heading>(), [], [])
        {
            ApiSymbols = new(StringComparer.Ordinal) { [member.Id] = "" },
            Component = ConvertNode(body)
        };

        HtmlNode ConvertNode(XNode node)
        {
            if (node is XText text)
                return HtmlNode.Text(text.Value);
            var element = (XElement)node;
            var tag = element.Name.LocalName;
            var result = HtmlNode.Element(tag, element.Nodes().Select(ConvertNode).ToArray());
            if (tag == "a" && site is not null && element.Attribute("href") is { } href)
                return result.With(("href", RouteGraph.RouteFor(site, href.Value, null).PublicPath));
            return tag is "h2" or "h3" ? result.With(("id", "section-" + ++heading)) : result;
        }
    }
}
