using System.Text;
using LithoSharp.Searching;
using LithoSharp.Quality;

namespace LithoSharp;

internal sealed record Reference(string Value, int Offset, bool Embedded = false, string? Position = null);
internal readonly record struct MarkdownDestination(int Start, int Length);

internal class PageReferences(string source)
{
    internal HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
    internal List<Reference> Links { get; } = [];

    internal string? Capture(HtmlNode node, GuidePage? document = null)
    {
        var id = node.Attribute("id");
        if (id is not null && (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace) || id == "docs-main" || !Ids.Add(id)))
        {
            var where = document?.Position(Math.Max(0, node.Offset)) ?? source;
            throw new InvalidDataException($"{where}: LMD004 Invalid or duplicate id '{id}'.");
        }
        foreach (var (name, value) in node.Attributes ?? [])
        {
            if (value is null)
                continue;
            switch (name.ToLowerInvariant())
            {
                case "href" or "src" or "poster" or "action" or "formaction":
                    Links.Add(new(value, node.Offset, node.Tag is "img" or "source"));
                    break;
                case "srcset":
                    foreach (var image in SrcsetUrlScanner.Read(value, default))
                        Links.Add(new(image, node.Offset, true));
                    break;
                case "style":
                    foreach (var asset in CssUrlScanner.Read(value, default))
                        Links.Add(new(asset, node.Offset, true));
                    break;
            }
        }
        return id;
    }
}

internal sealed class ArticleFacts(GuidePage page, RouteGraph routes) : PageReferences(page.Path)
{
    private readonly StringBuilder section = new();
    private readonly StringBuilder markdown = new();
    private readonly Stack<string> destinations = new();
    private readonly HashSet<string> inlineSymbols = new(StringComparer.Ordinal);
    private readonly List<(string? Id, string Text)>? exportedHeadings = routes.ExportKnowledge && page.ApiSymbols is null ? [] : null;
    private int headingStart;
    private string? anchor;
    private string heading = page.Title;
    private int headingLevel;
    private bool capturing;
    private bool inCode;
    private bool tableCell;
    private StringBuilder? code;
    internal List<Heading> Toc { get; } = [];
    internal List<SearchSection> Sections { get; } = [];
    internal List<MarkdownDestination>? Destinations { get; set; }
    internal Dictionary<string, string>? MarkdownAnchors { get; set; }
    internal Dictionary<string, string> Related { get; init; } = new(StringComparer.Ordinal);
    internal byte[] MarkdownUtf8
    {
        get
        {
            if (field is null)
            {
                while (markdown.Length != 0 && char.IsWhiteSpace(markdown[^1]))
                    markdown.Length--;
                field = Encoding.UTF8.GetBytes(markdown.Append('\n').ToString());
            }
            return field;
        }
        init;
    }

    internal void Enter(HtmlNode node)
    {
        var id = Capture(node, page);
        if (code is not null)
            return;
        switch (node.Tag)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                var level = node.Tag[1] - '0';
                if (level <= 3)
                {
                    Flush();
                    anchor = id;
                    headingLevel = level;
                    capturing = true;
                }
                headingStart = section.Length;
                markdown.Append('\n').Append('#', level).Append(' ');
                break;
            case "pre":
                inCode = true;
                markdown.Append('\n');
                code = new();
                break;
            case "code":
                code = new();
                break;
            case "a" when node.Attribute("href") is { } href:
                destinations.Push(Destination(href));
                markdown.Append('[');
                break;
            case "img":
                markdown.Append("![").Append(node.Attribute("alt")?.Replace("]", "\\]", StringComparison.Ordinal))
                    .Append("](").Append(Destination(node.Attribute("src") ?? "")).Append(')');
                break;
            case "br":
                markdown.Append("  \n");
                section.Append(' ');
                break;
            case "tr":
                markdown.Append("| ");
                break;
            case "th" or "td":
                tableCell = true;
                break;
            case "li":
                markdown.Append("- ");
                break;
            case "button" when node.Attribute("role") == "tab":
                markdown.Append("\n**");
                break;
            case "blockquote" or "aside":
                markdown.Append("\n> ");
                break;
            case "strong":
                markdown.Append("**");
                break;
            case "em":
                markdown.Append('*');
                break;
        }
        if (node.Tag == "code" && !inCode && node.Value is { } symbol && routes.Symbol(symbol) is not null)
            inlineSymbols.Add(symbol);
    }

    internal void Text(string value)
    {
        section.Append(value);
        if (code is not null)
            code.Append(value);
        else
        {
            foreach (var c in value)
            {
                if (c is '\\' or '[' or ']' or '*' or '_' or '<' or '>' or (char)96 || tableCell && c == '|')
                    markdown.Append('\\');
                markdown.Append(c);
            }
        }
    }

    private string Destination(string value)
    {
        var published = new Uri(routes.Origin, routes[page].PublicPath);
        var destination = Uri.TryCreate(published, value, out var url) ? url.AbsoluteUri : value;
        return destination.Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);
    }

    private void CloseCode(StringBuilder content)
    {
        var longest = 0;
        var count = 0;
        foreach (var chunk in content.GetChunks())
            foreach (var c in chunk.Span)
            {
                count = c == (char)96 ? count + 1 : 0;
                longest = Math.Max(longest, count);
            }
        var delimiter = new string((char)96, Math.Max(inCode ? 3 : 1, longest + 1));
        if (inCode)
        {
            markdown.Append(delimiter).Append('\n').Append(content);
            if (content.Length == 0 || content[^1] != '\n')
                markdown.Append('\n');
            markdown.Append(delimiter).Append("\n\n");
        }
        else
        {
            var pad = content.Length > 0 && (content[0] == (char)96 || content[^1] == (char)96) ? " " : "";
            markdown.Append(delimiter).Append(pad).Append(content).Append(pad).Append(delimiter);
        }
        inCode = false;
        code = null;
    }

    internal void Exit(HtmlNode node)
    {
        if (code is not null)
        {
            if (inCode ? node.Tag == "pre" : node.Tag == "code")
                CloseCode(code);
            return;
        }
        if (exportedHeadings is not null && node.Tag is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            exportedHeadings.Add((node.Attribute("id"), section.ToString(headingStart, section.Length - headingStart)));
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
                var destination = destinations.Pop();
                markdown.Append("](");
                if (exportedHeadings is not null)
                    (Destinations ??= []).Add(new(markdown.Length, destination.Length));
                markdown.Append(destination).Append(')');
                break;
            case "strong":
                markdown.Append("**");
                break;
            case "em":
                markdown.Append('*');
                break;
            case "th" or "td":
                tableCell = false;
                markdown.Append(" | ");
                section.Append(' ');
                break;
            case "button" when node.Attribute("role") == "tab":
                markdown.Append("**\n");
                break;
            case "tr":
                markdown.Append('\n');
                if (node.Children is { Length: > 0 } cells && cells.All(c => c.Tag == "th"))
                    markdown.Append('|').Append(string.Concat(cells.Select(_ => " --- |"))).Append('\n');
                section.Append(' ');
                break;
            case "li":
                markdown.Append('\n');
                section.Append(' ');
                break;
            case "dt" or "dd" or "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "aside" or "blockquote" or "div":
                markdown.Append("\n\n");
                section.Append(' ');
                break;
        }
    }

    internal void Complete()
    {
        Flush();
        if (exportedHeadings is not null)
        {
            var slugs = Syntamark.MarkdownSlug.Assign([.. exportedHeadings.Select(h => h.Text)]);
            MarkdownAnchors = new(StringComparer.Ordinal);
            for (var i = 0; i < slugs.Count; i++)
                if (exportedHeadings[i].Id is { } id && slugs[i].Length > 0)
                    MarkdownAnchors[id] = slugs[i];
            foreach (var alias in page.AliasIds)
                if (page.AliasTarget(alias) is { } target && MarkdownAnchors.TryGetValue(target, out var slug))
                    MarkdownAnchors.TryAdd(alias, slug);
        }
        if (page.ApiSymbols is not null)
        {
            var names = page.ApiSymbols.ToLookup(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
            for (var i = 0; i < Sections.Count; i++)
            {
                var item = Sections[i];
                var fragment = item.Url[(item.Url.IndexOf('#') + 1)..];
                var symbols = i == 0 ? names[fragment].Concat(names[""]) : names[fragment];
                Sections[i] = item with { Symbols = string.Join(' ', symbols) };
            }
            return;
        }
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
