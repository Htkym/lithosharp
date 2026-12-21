using System.Text;
using LithoSharp.Searching;
using Syntamark.Compilation;
using static LithoSharp.HtmlNode;

namespace LithoSharp;

internal sealed record Article(GuidePage Source, string Body, ArticleFacts Facts, string[] Warnings);

internal sealed class RenderPipeline(DocsSite site, RouteGraph routes, IReadOnlyDictionary<LithoCode, string> excerpts)
{
    private readonly string root = site.BaseUri.AbsolutePath;
    private readonly bool japanese = site.Site.Language.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
    private readonly string menu = routes.Entries.Count <= 100 ? Navigation(site, routes.Entries) :
        Element("nav", new HtmlNode("a", site.Site.Title).With(("href", site.BaseUri.AbsolutePath))).ToHtml();

    internal Article Render(GuidePage page)
    {
        var warnings = page.Headings.Keys.Where(h => h.Level == 1 && !ReferenceEquals(h, page.Blocks.FirstOrDefault()))
            .Select(h => $"{page.Position(h.Span.Start)}: LMD101 Use a level-two heading inside the article.").ToArray();
        var strip = page.MainId is not null && (site.StripLeadingH1 && site.Template.DeduplicateLeadingH1 || page.Headings[(LithoHeading)page.Blocks[0]].Text == page.Title);
        var top = strip ? page.MainId! : "page-title";
        var writer = new StringBuilder();
        var facts = new ArticleFacts(page, routes);
        new HtmlNode("h1", page.Title).With(("id", top)).Write(writer, facts);
        var topAliases = page.Source?.AnchorAliases.Where(pair => pair.Value == top).Select(pair => pair.Key) ?? [];
        foreach (var alias in page.Aliases.Concat(topAliases).Concat(page.OldIds.Where(pair => pair.Value == top).Select(pair => pair.Key)).Select(a => a.TrimStart('#')).Where(a => a != top).Distinct(StringComparer.Ordinal))
            new HtmlNode("span").With(("id", alias), ("aria-hidden", "true")).Write(writer, facts);
        if (page.Component is { } component)
            component.Write(writer, facts);
        else
            foreach (var node in new MarkdownNodes(site, page, routes, excerpts).Convert(page.Blocks, strip))
                node.Write(writer, facts);
        page.Source?.Appendix?.Write(writer, facts);
        facts.Complete();
        return new(page, writer.ToString(), facts, warnings);
    }

    internal byte[] Document(Article article, IEnumerable<NavigationEntry> guides)
    {
        var page = article.Source;
        var facts = article.Facts;
        var path = routes[page].PublicPath;
        var content = new StringBuilder(article.Body);
        if (facts.Related.Count != 0)
            Related(japanese ? "関連 API リファレンス" : "Related APIs", facts.Related.Select(pair => (pair.Value, pair.Key)));
        if (page.ApiSymbols is not null && guides.Any())
            Related(japanese ? "関連ガイド" : "Conceptual Guides", guides.Select(g => (g.Url, g.Title)));
        var localized = (page.Source?.Language ?? site.Site.Language).StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var toc = facts.Toc.Count == 0 ? "" : Element("nav", facts.Toc.Select(h =>
            new HtmlNode("a", h.Text).With(("href", "#" + h.Id), ("class", "level-" + h.Level))).ToArray())
            .With(("class", "docs-toc"), ("aria-label", localized ? "目次" : "On this page")).ToHtml();
        return Layout(path, page.Title, page.Description, content.ToString(), toc, page.Source?.Language);

        void Related(string label, IEnumerable<(string Url, string Text)> items) =>
            content.Append(Element("aside", [new("strong", label), .. items.Select(i => new HtmlNode("a", i.Text)
                .With(("href", i.Url), ("class", "badge")))]).With(("class", "related")).ToHtml());
    }

    internal byte[] Utility(string name)
    {
        var title = name switch
        {
            "search.html" => japanese ? "検索" : "Search",
            "404.html" => japanese ? "ページが見つかりません" : "Page not found",
            _ => site.Site.Title
        };
        var body = new StringBuilder(new HtmlNode("h1", title).ToHtml());
        if (name == "search.html")
            body.Append(Search(false, japanese));
        else if (name == "index.html")
        {
            if (!site.Template.CompactHome)
                body.Append(new HtmlNode("p", site.Site.Description).ToHtml());
            if (site.Template.ShowStartLink && routes.Entries.FirstOrDefault() is { } first)
                body.Append(new HtmlNode("a", first.Title).With(("class", "start"), ("href", first.Url)).ToHtml());
            if (site.Template.ShowTopicCards || site.Blog || site.Template is BlogSiteTemplate || routes.Entries.Count > 100)
                body.Append(Element("section", routes.Entries.Select(e => new HtmlNode("a", e.Title)
                    .With(("href", e.Url))).ToArray()).With(("class", "topics")).ToHtml());
        }
        return Layout(name == "index.html" ? root : root + name, title, site.Site.Description, body.ToString(), "");
    }

    private static string Navigation(DocsSite site, IReadOnlyList<NavigationEntry> entries)
    {
        var groups = entries.GroupBy(e => e.Group).Select(group =>
        {
            var links = group.Select(e => new HtmlNode("a", e.Title).With(("href", e.Url))).ToArray();
            return site.Template.CollapseTopics
                ? Element("details", [new("summary", group.Key), .. links])
                : Element("section", [new("strong", group.Key), .. links]);
        });
        return Element("nav", groups.ToArray()).With(("class", "docs-nav"), ("aria-label", site.Site.Title)).ToHtml();
    }

    private string Search(bool header, bool japanese)
    {
        var results = new[] { new HtmlNode("p").With(("role", "status"), ("aria-live", "polite")),
            new HtmlNode("div").With(("data-results", "")) };
        return Element("form", [new HtmlNode("input").With(("type", "search"), ("name", "q"),
            ("placeholder", japanese ? "検索" : "Search"), ("aria-label", japanese ? "検索" : "Search")),
            .. header ? new[] { Element("div", results).With(("data-autocomplete-panel", ""), ("hidden", "")) } : results])
            .With(("role", "search"), (header ? "data-site-autocomplete" : "data-site-search", ""),
                ("action", root + "search.html"), ("data-index", root + "search-index.json")).ToHtml();
    }

    private byte[] Layout(string url, string title, string description, string body, string toc, string? language = null)
    {
        language ??= site.Site.Language;
        var home = root;
        var nav = site.Navigation?.Invoke(new(url, language, routes.Entries)).ToHtml() ?? menu;
        var social = new Uri(site.BaseUri, Path.ChangeExtension(Cards.Path(url), site.Cards?.Format ?? "svg")).AbsoluteUri;
        var canonical = new Uri(site.BaseUri, url).AbsoluteUri;
        var styles = string.Concat(site.Theme.CssFiles.Select(css => new HtmlNode("link")
            .With(("rel", "stylesheet"), ("href", root + css)).ToHtml()));
        var japanese = language.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var search = url == root + "search.html" ? "" : site.Template.EnableHeaderSearch ? Search(true, japanese)
            : new HtmlNode("a", japanese ? "検索" : "Search").With(("href", root + "search.html")).ToHtml();
        return Encoding.UTF8.GetBytes($"""
            <!doctype html>
            <html lang="{Html.Encode(language)}"><head>
            <meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{Html.Encode(title)} | {Html.Encode(site.Site.Title)}</title>
            <link rel="canonical" href="{Html.Encode(canonical)}">
            <meta name="description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">
            <meta property="og:description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">
            <meta property="og:url" content="{Html.Encode(canonical)}">
            {(url == root + "404.html" ? "<meta name=robots content=\"noindex,follow\">" : "")}
            <meta property="og:title" content="{Html.Encode(title)}"><meta property="og:image" content="{Html.Encode(social)}">
            <link rel="stylesheet" href="{Html.Encode(root)}assets/site.css">{styles}
            <script defer src="{Html.Encode(root)}assets/search.js"></script></head>
            <body><a class="skip" href="#docs-main">{(japanese ? "本文へ移動" : "Skip to content")}</a><header><a href="{Html.Encode(home)}">{Html.Encode(site.Site.Title)}</a>{search}</header>
            <main>{nav}<article id="docs-main">{body}</article>{toc}</main><footer>{Html.Encode(site.Footer)}</footer></body></html>
            """.ReplaceLineEndings("\n"));
    }

    internal static Dictionary<string, byte[]> BaseAssets() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["assets/search.js"] = Encoding.UTF8.GetBytes(SearchIndexer.Script.ReplaceLineEndings("\n")),
        ["assets/site.css"] = Encoding.UTF8.GetBytes(Style.ReplaceLineEndings("\n"))
    };

    private const string Style = """
        :root{color-scheme:light dark;font:16px/1.75 system-ui,sans-serif;--rule:#8591a64a;--link:light-dark(#155ca2,#8ac4ff)}
        .skip:not(:focus){position:absolute;clip-path:inset(100%)}
        *{box-sizing:border-box}body{margin:auto;max-width:100rem;padding-inline:clamp(1rem,4vw,4rem)}
        header,footer{display:flex;align-items:center;justify-content:space-between;gap:1rem;padding:1.25rem 0}
        header{border-bottom:1px solid var(--rule);font-weight:700}header>a:first-child{font-size:1.25rem;color:inherit}
        footer{border-top:1px solid var(--rule)}a{color:var(--link);text-underline-offset:3px}
        nav a,header a{text-decoration:none}a:hover{text-decoration:underline}summary{cursor:pointer}
        main{display:grid;grid-template-columns:16rem minmax(0,1fr) 13rem;gap:3vw;padding:2.5rem 0}
        article{max-width:52rem;overflow-wrap:anywhere}nav{font-size:.91rem;position:sticky;top:1rem;max-height:92vh;overflow:auto}
        nav{align-self:start}nav a{display:block;padding:.25rem 0}.docs-toc{border-left:1px solid var(--rule);padding-left:1rem}
        .level-3{margin-left:1em}h1,h2,h3{line-height:1.35;letter-spacing:-.02em;text-wrap:balance}h1{margin-top:0}
        h2{margin-top:2.2em;border-bottom:1px solid var(--rule);padding-bottom:.3em}img{max-width:100%;height:auto}
        code,pre{background:#8297aa1c;border-radius:.35rem}pre{overflow:auto;padding:1em}pre code{background:none}
        table{border-collapse:collapse;display:block;overflow:auto}th,td{border:1px solid var(--rule);padding:.45rem .8rem}
        aside,blockquote{margin-inline:0;padding:1rem;border-left:3px solid var(--link);background:#8297aa12}
        .topics{display:grid;gap:1rem;margin-top:1.5rem;grid-template-columns:repeat(auto-fit,minmax(12rem,1fr))}
        .topics a,.badge,input{padding:.6rem .9rem;border:1px solid var(--rule);border-radius:.4rem;font:inherit;max-width:100%}
        .badge{display:inline-block;margin:.4rem}form{position:relative}form input{width:100%}
        [data-autocomplete-panel]{position:absolute;z-index:1;right:0;width:min(32rem,90vw);max-height:70vh;overflow:auto;background:Canvas;border:1px solid var(--rule)}
        [data-results] a{display:block;padding:1em;border-bottom:1px solid var(--rule)}[aria-selected=true]{background:#8297aa33}
        @media(max-width:70rem){main{grid-template-columns:14rem minmax(0,1fr)}.docs-toc{position:static;grid-column:2}}
        @media(max-width:48rem){main{display:flex;flex-direction:column}.docs-nav{position:static;max-height:10rem}article{width:100%}}
        """;
}
