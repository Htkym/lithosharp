using LithoSharp;
using static LithoSharp.HtmlNode;

internal sealed class WebsiteMenu(string root, IReadOnlyDictionary<string, string> parents, IReadOnlyDictionary<string, string> archive)
{
    private static readonly (string English, string Japanese, string[] Documents)[] Guides =
    [
        ("Start here", "まずはここから", ["introduction", "quickstart", "features"]),
        ("Write content", "コンテンツ作成", ["typed-content", "profiles", "documentation"]),
        ("Reference and extensions", "リファレンスと拡張", ["api", "images", "knowledge", "extended"]),
        ("Develop and operate", "開発と運用", ["tooling", "operations", "migration"])
    ];

    private static readonly (string Path, string English, string Japanese)[] Collections =
    [
        ("overview", "Overview", "概要"),
        ("examples", "Examples", "実例"),
        ("knowledge", "Knowledge", "ナレッジ"),
        ("reference", "Reference", "リファレンス"),
        ("samples", "Samples", "サンプル"),
        ("packages", "Packages", "パッケージ"),
        ("history", "Archive", "過去の資料")
    ];

    private sealed class Index(string root, IReadOnlyList<NavigationEntry> entries, IReadOnlyDictionary<string, string> parents,
        IReadOnlyDictionary<string, string> archive)
    {
        internal Dictionary<string, string> Titles { get; } = entries.ToDictionary(e => e.Url[root.Length..], e => e.Title);
        internal ILookup<string, string> Collections { get; } = entries.Where(e => e.Group is not ("content" or "api"))
            .Select(e => e.Url[root.Length..])
            .ToLookup(path => archive.GetValueOrDefault(path) ?? string.Join('/', path.Split('/').Take(2)));
        internal ILookup<string, string> Children { get; } = parents.ToLookup(p => p.Value, p => p.Key);
    }

    private Index? index;

    internal HtmlNode Render(NavigationContext context)
    {
        var pages = LazyInitializer.EnsureInitialized(ref index, () => new Index(root, context.Entries, parents, archive));
        var current = context.Url[root.Length..];
        var locale = context.Language;
        var ja = locale == "ja";
        var other = ja ? "en" : "ja";
        var peer = string.Join('/', current.Split('/').Select(part => part == locale ? other : part));
        if (current == peer || !pages.Titles.ContainsKey(peer))
            peer = $"{other}/introduction/";
        var nav = new List<HtmlNode>
        {
            Element("div",
                new HtmlNode("span", "v" + WebsiteVersion.Display).With(("class", "website-version")),
                new HtmlNode("a", ja ? "English" : "日本語").With(("class", "website-language"),
                    ("href", root + peer), ("lang", other), ("hreflang", other))).With(("class", "edition")),
            Link("index.html", ja ? "ホーム" : "Home")
        };
        var guides = Guides.SelectMany(g => g.Documents).Select(id => $"{locale}/{id}/").ToArray();
        foreach (var group in Guides)
        {
            var paths = group.Documents.Select(id => $"{locale}/{id}/").ToArray();
            nav.Add(Folder(ja ? group.Japanese : group.English, paths, paths.Contains(current)
                || current == "index.html" && paths[0] == guides[0]));
        }
        foreach (var (collection, english, japanese) in Collections)
        {
            var paths = pages.Collections[collection + "/" + locale].OrderBy(path => pages.Titles[path], StringComparer.Ordinal).ToList();
            if (collection == "knowledge")
                paths.Insert(0, "knowledge/index.html");
            if (paths.Count > 0)
                nav.Add(Folder(ja ? japanese : english, paths, paths.Contains(current)));
        }
        var api = $"api/{locale}/";
        var pathToRoot = new Stack<string>();
        for (var path = current; parents.TryGetValue(path, out var parent); path = parent)
            pathToRoot.Push(parent);
        var active = current.StartsWith(api, StringComparison.Ordinal);
        var apiPaths = new List<string> { api };
        if (active)
            foreach (var path in pathToRoot.Append(current))
                apiPaths.AddRange(pages.Children[path].OrderBy(child => pages.Titles[child], StringComparer.Ordinal));
        nav.Add(Folder("API", apiPaths, active));
        var position = Array.IndexOf(guides, current);
        if (position >= 0)
        {
            if (position > 0)
                nav.Add(Adjacent("prev", "← " + pages.Titles[guides[position - 1]], guides[position - 1]));
            if (position + 1 < guides.Length)
                nav.Add(Adjacent("next", pages.Titles[guides[position + 1]] + " →", guides[position + 1]));
        }
        nav.Add(new HtmlNode("a", "GitHub ↗").With(("href", "https://github.com/Htkym/lithosharp")));
        return Element("nav", nav.ToArray()).With(("id", "docs-sidebar"), ("class", "docs-nav"),
            ("aria-label", ja ? "ドキュメントナビゲーション" : "Documentation navigation"));

        HtmlNode Link(string path, string? label = null) =>
            new HtmlNode("a", label ?? pages.Titles[path]).With(("href", root + path),
                ("aria-current", current == path ? "page" : null));
        HtmlNode Adjacent(string rel, string label, string path) =>
            new HtmlNode("a", label).With(("href", root + path), ("rel", rel));
        HtmlNode Folder(string label, IEnumerable<string> children, bool open) =>
            Element("details", [new("summary", label), .. children.Select(path => Link(path))])
                .With(("open", open ? "" : null));
    }
}
