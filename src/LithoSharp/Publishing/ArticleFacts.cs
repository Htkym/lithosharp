using System.Text;
using LithoSharp.Searching;

namespace LithoSharp;

internal sealed record Reference(string Value, int Offset);

internal sealed class ArticleFacts(GuidePage page, RouteGraph routes)
{
    private readonly StringBuilder section = new();
    private readonly StringBuilder markdown = new();
    private readonly Stack<string> destinations = new();
    private readonly HashSet<string> inlineSymbols = new(StringComparer.Ordinal);
    private string? anchor;
    private string heading = page.Title;
    private int headingLevel;
    private bool capturing;
    private bool inCode;
    internal HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
    internal List<Reference> Links { get; } = [];
    internal List<Heading> Toc { get; } = [];
    internal List<SearchSection> Sections { get; } = [];
    internal Dictionary<string, string> Related { get; } = new(StringComparer.Ordinal);
    internal string Markdown => markdown.ToString().TrimEnd() + "\n";

    internal void Enter(HtmlNode node)
    {
        var id = node.Attribute("id");
        if (id is not null && (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace) || !Ids.Add(id)))
            throw new InvalidDataException($"{page.Position(Math.Max(0, node.Offset))}: LMD004 Invalid or duplicate id '{id}'.");
        foreach (var (name, value) in node.Attributes ?? [])
            if (name is "href" or "src" or "poster" && value is not null)
                Links.Add(new(value, node.Offset));
        switch (node.Tag)
        {
            case "h1" or "h2" or "h3":
                Flush();
                anchor = id;
                headingLevel = node.Tag[1] - '0';
                capturing = true;
                markdown.Append('\n').Append('#', headingLevel).Append(' ');
                break;
            case "h4" or "h5" or "h6":
                markdown.Append('\n').Append('#', node.Tag[1] - '0').Append(' ');
                break;
            case "pre":
                inCode = true;
                markdown.Append("\n\u0060\u0060\u0060\n");
                break;
            case "code" when !inCode: markdown.Append((char)96); break;
            case "a" when node.Attribute("href") is { } href:
                destinations.Push(href);
                markdown.Append('[');
                break;
            case "img":
                markdown.Append("![").Append(node.Attribute("alt")).Append("](").Append(node.Attribute("src")).Append(')');
                break;
            case "br": markdown.Append("  \n"); section.Append(' '); break;
            case "tr": markdown.Append("| "); break;
            case "li": markdown.Append("- "); break;
            case "button" when node.Attribute("role") == "tab": markdown.Append("\n**"); break;
            case "blockquote" or "aside": markdown.Append("\n> "); break;
            case "strong": markdown.Append("**"); break;
            case "em": markdown.Append('*'); break;
        }
        if (node.Tag == "code" && !inCode && node.Value is { } symbol && routes.Symbol(symbol) is not null)
            inlineSymbols.Add(symbol);
    }

    internal void Text(string value)
    {
        section.Append(value);
        markdown.Append(value);
    }

    internal void Exit(HtmlNode node)
    {
        if (capturing && node.Tag is "h1" or "h2" or "h3")
        {
            heading = section.ToString().Trim();
            section.Clear();
            capturing = false;
            if (headingLevel > 1 && anchor is not null)
                Toc.Add(new(heading, anchor, headingLevel));
        }
        switch (node.Tag)
        {
            case "a" when node.Attribute("href") is not null:
                markdown.Append("](").Append(destinations.Pop()).Append(')');
                break;
            case "code" when !inCode: markdown.Append((char)96); break;
            case "pre":
                inCode = false;
                markdown.Append("\n\u0060\u0060\u0060\n\n");
                break;
            case "strong": markdown.Append("**"); break;
            case "em": markdown.Append('*'); break;
            case "th" or "td": markdown.Append(" | "); section.Append(' '); break;
            case "button" when node.Attribute("role") == "tab": markdown.Append("**\n"); break;
            case "tr":
                markdown.Append('\n');
                if (node.Children is { Length: > 0 } cells && cells.All(c => c.Tag == "th"))
                    markdown.Append('|').Append(string.Concat(cells.Select(_ => " --- |"))).Append('\n');
                section.Append(' ');
                break;
            case "li": markdown.Append('\n'); section.Append(' '); break;
            case "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "aside" or "blockquote" or "div":
                markdown.Append("\n\n");
                section.Append(' ');
                break;
        }
    }

    internal void Complete()
    {
        Flush();
        if (page.ApiSymbols is not null)
            return;
        foreach (var symbol in page.Symbols.Concat(inlineSymbols).Distinct(StringComparer.Ordinal))
        {
            if (routes.Symbol(symbol) is { } url)
            {
                Related.Add(symbol, url);
                Links.Add(new(url, -1));
            }
            else if (routes.SiteHasApi)
                throw new InvalidDataException($"{page.Path}: Unknown or ambiguous API symbol '{symbol}'.");
        }
    }

    private void Flush()
    {
        if (anchor is null)
            return;
        var text = section.ToString().Trim();
        if (headingLevel > 1 || text.Length != 0)
            Sections.Add(new(routes[page].PublicPath + "#" + anchor, page.Title, heading, text));
        section.Clear();
    }
}
