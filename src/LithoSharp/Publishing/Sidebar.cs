using System.Text.Json;
using static LithoSharp.HtmlNode;

namespace LithoSharp;

internal sealed record SidebarLink(string Url, string Title);

internal sealed class Sidebar
{
    private readonly Dictionary<string, (string Group, int Index)> positions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> menus = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<NavigationEntry> entries;
    internal readonly string? Path;
    internal readonly byte[]? Data;

    internal Sidebar(DocsSite site, IReadOnlyList<NavigationEntry> entries)
    {
        this.entries = entries;
        if (site.Navigation is not null)
            return;
        var groups = new Dictionary<string, SidebarLink[]>(StringComparer.Ordinal);
        var large = entries.Count > 100;
        var labels = new Dictionary<string, string>();
        var collapsed = new Dictionary<string, bool?>();
        var groupFor = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in entries.GroupBy(entry => entry.Group))
        {
            var definition = site.Sidebar.FirstOrDefault(g => g.Title == group.Key);
            var offset = 0;
            var count = group.Count();
            foreach (var batch in group.Chunk(definition is null ? 100 : count))
            {
                var id = groups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                collapsed[id] = definition?.Collapsed;
                labels[id] = definition is not null || count <= 100 ? group.Key : $"{group.Key} ({offset + 1}–{offset + batch.Length})";
                offset += batch.Length;
                groups[id] = batch.Select(entry => new SidebarLink(entry.Url, entry.Title)).ToArray();
                foreach (var entry in batch)
                    groupFor.Add(entry.Url, id);
            }
        }
        for (var i = 0; i < entries.Count; i++)
            positions[entries[i].Url] = (groupFor[entries[i].Url], i);
        if (large)
        {
            Data = JsonSerializer.SerializeToUtf8Bytes(groups, SiteJson.Default.SidebarLinks);
            Path = "assets/nav-" + AtomicPublisher.Hash(Data)[..16] + ".json";
        }

        var links = groups.ToDictionary(pair => pair.Key, pair => pair.Value.Select(link =>
            new HtmlNode("a", link.Title).With(("href", link.Url))).ToArray());
        menus[""] = Menu("");
        if (large)
            foreach (var id in groups.Keys)
                menus[id] = Menu(id);

        string Menu(string current)
        {
            var items = groups.Keys.Select(id =>
            {
                var visible = !large || id == current || collapsed[id] == false;
                var children = visible ? links[id] : [];
                if (!large && collapsed[id] is null && !site.Template.CollapseTopics)
                    return Element("section", [new("strong", labels[id]), .. children]);
                return Element("details", [new("summary", labels[id]), .. children])
                    .With(("data-nav-group", large ? id : null), ("open", collapsed[id] == false || large && id == current && collapsed[id] is null ? "" : null));
            });
            return Element("nav", items.ToArray()).With(("id", "docs-sidebar"), ("data-docs-sidebar", ""),
                ("class", "docs-nav"), ("aria-label", site.Site.Title),
                ("data-nav-src", large ? site.BaseUri.AbsolutePath + Path : null)).ToHtml();
        }
    }

    internal string MenuFor(string url) => menus[Path is not null && positions.TryGetValue(url, out var position) ? position.Group : ""];

    internal string Pager(string url)
    {
        if (Path is null)
            return "";
        var index = positions[url].Index;
        var links = new List<HtmlNode>();
        if (index > 0)
            links.Add(new HtmlNode("a", "← " + entries[index - 1].Title).With(("href", entries[index - 1].Url), ("rel", "prev")));
        if (index + 1 < entries.Count)
            links.Add(new HtmlNode("a", entries[index + 1].Title + " →").With(("href", entries[index + 1].Url), ("rel", "next")));
        return Element("nav", [.. links]).With(("class", "docs-pager")).ToHtml();
    }
}
