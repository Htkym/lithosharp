using System.Buffers;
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
    internal Sidebar Sidebar { get; } = new(site, routes.Entries);

    internal Article Render(GuidePage page, StringBuilder writer)
    {
        var warnings = page.Headings.Where(h => h.Value.Level == 1 && !ReferenceEquals(h.Key, page.Blocks.FirstOrDefault()))
            .Select(h => $"{page.Position(h.Key.Span.Start)}: LMD101 Use a level-two heading inside the article.")
            .Concat((page.Document?.Diagnostics ?? []).Where(d => d.Id is "LMD030" or "LMD031")
                .Select(d => $"{page.Position(d.RawSpan!.Value.Start)}: {d.Id} {d.Message}")).ToArray();
        var strip = page.MainId is not null && (site.StripLeadingH1 && site.Template.DeduplicateLeadingH1 || page.Headings[(MarkdownHeadingNode)page.Blocks[0]].Text == page.Title);
        var top = strip ? page.MainId! : "page-title";
        writer.Clear();
        var facts = new ArticleFacts(page, routes);
        new HtmlNode("h1", page.Title).With(("id", top)).Write(writer, facts);
        foreach (var alias in page.Aliases.Concat(page.AliasesFor(top)).Select(a => a.TrimStart('#')).Where(a => a != top).Distinct(StringComparer.Ordinal))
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

    internal byte[] Document(Article article, IEnumerable<NavigationEntry> guides, ArrayBufferWriter<byte> output)
    {
        var page = article.Source;
        var facts = article.Facts;
        var path = routes[page].PublicPath;
        StringBuilder? content = null;
        if (facts.Related.Count != 0)
            Related(japanese ? "関連 API リファレンス" : "Related APIs", facts.Related.Select(pair => (pair.Value, pair.Key)));
        if (page.ApiSymbols is not null && guides.Any())
            Related(japanese ? "関連ガイド" : "Conceptual Guides", guides.Select(g => (g.Url, g.Title)));
        var pager = Sidebar.Pager(path);
        var language = page.Source?.Language ?? routes.Language(path);
        var localized = (language ?? site.Site.Language).StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var toc = facts.Toc.Count == 0 ? "" : Element("nav", facts.Toc.Select(h =>
            new HtmlNode("a", h.Text).With(("href", "#" + h.Id), ("class", "level-" + h.Level))).ToArray())
            .With(("class", "docs-toc"), ("aria-label", localized ? "目次" : "On this page")).ToHtml();
        var afterBody = content?.Append(pager).ToString() ?? pager;
        return Layout(output, path, page.Title, page.Description, article.Body, afterBody, toc, language, routes[page].RelativeOutputPath);

        void Related(string label, IEnumerable<(string Url, string Text)> items) =>
            (content ??= new StringBuilder()).Append(Element("aside", [new("strong", label), .. items.Select(i => new HtmlNode("a", i.Text)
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
        return Layout(new(), name == "index.html" ? root : root + name, title, site.Site.Description, body.ToString(), afterBody: "", toc: "");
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

    private byte[] Layout(ArrayBufferWriter<byte> output, string url, string title, string description,
        string body, string afterBody, string toc, string? language = null, string? article = null)
    {
        language ??= site.Site.Language;
        var home = root;
        string nav;
        if (site.Navigation is not null)
        {
            var writer = new StringBuilder();
            var path = article ?? (url == root ? "index.html" : url[root.Length..]);
            var references = new PageReferences(path);
            site.Navigation(new(url, language, routes.Entries)).Write(writer, null, references);
            Menus![path] = references;
            nav = writer.ToString();
        }
        else
            nav = Sidebar.MenuFor(url);
        var alternates = routes.Alternates(url).ToArray();
        var social = new Uri(site.BaseUri, Path.ChangeExtension(Cards.Path(url), site.Cards?.Format ?? "svg")).AbsoluteUri;
        var canonical = new Uri(site.BaseUri, url).AbsoluteUri;
        var styles = string.Concat(site.Theme.CssFiles.Select(css => new HtmlNode("link")
            .With(("rel", "stylesheet"), ("href", root + css)).ToHtml()));
        var japanese = language.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var search = url == root + "search.html" ? "" : site.Template.EnableHeaderSearch ? Search(true, japanese)
            : new HtmlNode("a", japanese ? "検索" : "Search").With(("href", root + "search.html")).ToHtml();
        output.ResetWrittenCount();
        void Write(string value) => Encoding.UTF8.GetBytes(value, output);
        void WriteLine(string value)
        {
            Write(value);
            output.Write("\n"u8);
        }
        WriteLine("""<!doctype html>""");
        WriteLine($"""<html lang="{Html.Encode(language)}"><head>""");
        WriteLine("""<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">""");
        WriteLine($"""<title>{Html.Encode(title)} | {Html.Encode(site.Site.Title)}</title>""");
        WriteLine($"""<link rel="canonical" href="{Html.Encode(canonical)}">{KnowledgeIndex.Discovery(site, article)}""");
        if (alternates.Length > 1)
            foreach (var (locale, target) in alternates)
                WriteLine(new HtmlNode("link").With(("rel", "alternate"), ("hreflang", locale.Code),
                    ("href", new Uri(site.BaseUri, target).AbsoluteUri)).ToHtml());
        WriteLine($"""<meta name="description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">""");
        WriteLine($"""<meta property="og:description" content="{Html.Encode(string.IsNullOrWhiteSpace(description) ? site.Site.Description : description)}">""");
        WriteLine($"""<meta property="og:url" content="{Html.Encode(canonical)}">""");
        WriteLine($"""{(url == root + "404.html" ? "<meta name=robots content=\"noindex,follow\">" : "")}""");
        WriteLine($"""<meta property="og:title" content="{Html.Encode(title)}"><meta property="og:image" content="{Html.Encode(social)}">""");
        WriteLine($"""<script src="{Html.Encode(root)}assets/theme.js"></script>""");
        WriteLine($"""<link rel="stylesheet" href="{Html.Encode(root)}assets/site.css">{styles}""");
        WriteLine($"""<script type="module" data-ls-navigation src="{Html.Encode(root + BrowserAssets.NavigationPath)}"></script>""");
        WriteLine($"""<script defer src="{Html.Encode(root)}assets/search.js"></script></head>""");
        WriteLine($"""<body class="docs-body"><a class="skip" href="#docs-main">{(japanese ? "本文へ移動" : "Skip to content")}</a>""");
        WriteLine($"""<header class="docs-header"><a class="docs-brand" href="{Html.Encode(home)}">{Html.Encode(site.Site.Title)}</a>""");
        foreach (var (locale, target) in alternates)
            if (target != url)
                WriteLine(new HtmlNode("a", locale.Label).With(("href", target), ("lang", locale.Code), ("hreflang", locale.Code)).ToHtml());
        WriteLine($"""<button hidden type="button" data-docs-menu-toggle aria-controls="docs-sidebar" aria-expanded="false">{(japanese ? "メニュー" : "Menu")}</button>""");
        WriteLine($"""{search}<button hidden type="button" data-site-theme-toggle data-ls-theme>{(japanese ? "テーマ" : "Theme")}</button></header>""");
        Write("""<main class="docs-shell">""");
        Write(nav);
        Write("""<article class="docs-content" id="docs-main">""");
        Write(body);
        Write(afterBody);
        Write("</article>");
        Write(toc);
        WriteLine("</main>");
        Write($"""<footer class="docs-footer">{Html.Encode(site.Footer)}</footer></body></html>""");
        return output.WrittenSpan.ToArray();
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
