using System.Collections.Concurrent;
using System.Text;
using LithoSharp.Searching;
using Syntamark;
using static LithoSharp.HtmlNode;

namespace LithoSharp;

internal sealed record Article(GuidePage Source, string Body, ArticleFacts Facts, string[] Warnings);

internal sealed class RenderPipeline(DocsSite site, RouteGraph routes, IReadOnlyDictionary<MarkdownCodeNode, string> excerpts)
{
    internal ConcurrentDictionary<string, PageReferences>? Menus { get; } = site.Navigation is null ? null : new();
    private readonly string root = site.BaseUri.AbsolutePath;
    private readonly bool japanese = site.Site.Language.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
    private readonly string menu = routes.Entries.Count <= 100 ? Navigation(site, routes.Entries) :
        Element("nav", new HtmlNode("a", site.Site.Title).With(("href", site.BaseUri.AbsolutePath))).With(("id", "docs-sidebar"), ("data-docs-sidebar", "")).ToHtml();

    internal Article Render(GuidePage page)
    {
        var warnings = page.Headings.Keys.Where(h => h.Level == 1 && !ReferenceEquals(h, page.Blocks.FirstOrDefault()))
            .Select(h => $"{page.Position(h.Span.Start)}: LMD101 Use a level-two heading inside the article.")
            .Concat((page.Document?.Diagnostics ?? []).Where(d => d.Id is "LMD030" or "LMD031")
                .Select(d => $"{page.Position(d.RawSpan!.Value.Start)}: {d.Id} {d.Message}")).ToArray();
        var strip = page.MainId is not null && (site.StripLeadingH1 && site.Template.DeduplicateLeadingH1 || page.Headings[(MarkdownHeadingNode)page.Blocks[0]].Text == page.Title);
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
        return Layout(path, page.Title, page.Description, content.ToString(), toc, page.Source?.Language, routes[page].RelativeOutputPath);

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
        else if (name == "404.html")
            body.Append(new HtmlNode("a", site.Site.Title).With(("href", root + "index.html")).ToHtml());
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
        return Element("nav", groups.ToArray()).With(("id", "docs-sidebar"), ("data-docs-sidebar", ""), ("class", "docs-nav"), ("aria-label", site.Site.Title)).ToHtml();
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

    private byte[] Layout(string url, string title, string description, string body, string toc, string? language = null, string? article = null)
    {
        language ??= site.Site.Language;
        var home = root;
        var nav = menu;
        if (site.Navigation is not null)
        {
            var writer = new StringBuilder();
            var path = article ?? (url == root ? "index.html" : url[root.Length..]);
            var references = new PageReferences(path);
            site.Navigation(new(url, language, routes.Entries)).Write(writer, null, references);
            Menus![path] = references;
            nav = writer.ToString();
        }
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
            <link rel="canonical" href="{Html.Encode(canonical)}">{KnowledgeIndex.Discovery(site, article)}
            <meta name="description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">
            <meta property="og:description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">
            <meta property="og:url" content="{Html.Encode(canonical)}">
            {(url == root + "404.html" ? "<meta name=robots content=\"noindex,follow\">" : "")}
            <meta property="og:title" content="{Html.Encode(title)}"><meta property="og:image" content="{Html.Encode(social)}">
            <script src="{Html.Encode(root)}assets/theme.js"></script>
            <link rel="stylesheet" href="{Html.Encode(root)}assets/site.css">{styles}
            <script type="module" data-ls-navigation src="{Html.Encode(root + BrowserAssets.NavigationPath)}"></script>
            <script defer src="{Html.Encode(root)}assets/search.js"></script></head>
            <body class="docs-body"><a class="skip" href="#docs-main">{(japanese ? "本文へ移動" : "Skip to content")}</a>
            <header class="docs-header"><a class="docs-brand" href="{Html.Encode(home)}">{Html.Encode(site.Site.Title)}</a>
            <button hidden type="button" data-docs-menu-toggle aria-controls="docs-sidebar" aria-expanded="false">{(japanese ? "メニュー" : "Menu")}</button>
            {search}<button hidden type="button" data-site-theme-toggle data-ls-theme>{(japanese ? "テーマ" : "Theme")}</button></header>
            <main class="docs-shell">{nav}<article class="docs-content" id="docs-main">{body}</article>{toc}</main>
            <footer class="docs-footer">{Html.Encode(site.Footer)}</footer></body></html>
            """.ReplaceLineEndings("\n"));
    }

    internal static Dictionary<string, byte[]> BaseAssets()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["assets/search.js"] = Encoding.UTF8.GetBytes(SearchIndexer.Script.ReplaceLineEndings("\n"))
        };
        BrowserAssets.AddTo(files);
        return files;
    }
}
