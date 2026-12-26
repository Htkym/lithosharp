# Configure the Docs template

[日本語](docs-template.ja.md)

Start with `lithosharp init MyDocs`. Replace `MyDocs/lithosharp.json` with the configuration below. Add a stylesheet at `MyDocs/public/manual.css` before building.

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": {
    "title": "Field manual",
    "baseUrl": "https://example.org/manual/",
    "language": "en",
    "timeZone": "UTC"
  },
  "template": {
    "compactHome": true,
    "showTopicCards": true,
    "collapseTopics": true,
    "enableHeaderSearch": true
  },
  "footer": "Field manual",
  "theme": { "cssFiles": ["manual.css"] },
  "contentDir": "content",
  "publicDir": "public"
}
```

## Typed content and the Docs shell

A JSON project discovers Markdown below `contentDir`. A C# project can set `DocsSite.Pages` to a list of `GuideSource` values returned by [a typed collection](typed-markdown-collections.md). Both use the same page template and route validation.

## Shared site navigation

For a JSON project, use the [`sidebar` and `locales` example](cli.md). Groups appear in the order you specify. Within each group, `pages` lists individual sources in order, then `prefix` adds the remaining sources below that directory. Use each page only once. The language switcher pairs the same relative paths under different locale prefixes, such as `guide.md` and `ja/guide.md`.

With more than 100 pages, the default sidebar includes the current group's links and the page includes links to adjacent articles. Opening another group fetches a shared `assets/nav-*.json` file. Deploy it alongside the HTML.

Use `DocsSite.Navigation` in a C# factory to group entries across collections. The callback receives the resolved URLs, current page URL and language. Return a structured node. For example, use the following expression as a property initializer.

```csharp
Navigation = context => HtmlNode.Element("nav", context.Entries.Select(entry =>
    new HtmlNode("a", entry.Title).With(("href", entry.Url),
        ("aria-current", entry.Url == context.Url ? "page" : null))).ToArray())
    .With(("aria-label", "Manual"))
```

See [the bilingual website menu](../site/WebsiteMenu.cs) for grouping, language pairs and links between adjacent articles.

## Error pages and Content Security Policy

Configure your host to serve `404.html` for missing resources. Preserve the response's 404 status. Test script, stylesheet, font and image policies against the actual generated files. Local search fetches the index and its chunks from the site's origin.

## Standard presentation settings

| Setting | Effect |
|---|---|
| `compactHome` | Omits the long introduction on the generated home page |
| `showTopicCards` | Shows topic links on the home page |
| `showStartLink` | Includes the first guide as a starting link |
| `collapseTopics` | Uses collapsible topic groups in the default menu |
| `enableHeaderSearch` | Puts a search field in the header |
| `stripLeadingH1` | Uses the first H1 as the article title without a duplicate entry |
| `urlStyle` | Chooses `html` files or `clean` directory URLs |
| `routePrefix` | Adds a common path segment to article routes |

The last three settings belong at the root of the configuration. A custom `index.html` route replaces the generated home page.

## Choose the customization level

Start with the [CSS contract](layout-css-contract.md). Use a menu callback for navigation, `DocsSite.Component` for a registered content component and `GuideSource.AnchorAliases` to preserve legacy anchors.

### Theme preference across templates

The default styles honor the browser's color scheme. Check custom colors in light and dark modes.

### Extending the shared header

Use `enableHeaderSearch` to expose search. Put site-specific links in structured navigation so their destinations stay tied to the current route.

### Stable article layout and footer sizing

Test long translated titles, a narrow screen, keyboard focus and a page with no level-two headings. A missing table of contents should leave the article usable.

## Test navigation with two pages

Start with the [quick start](quickstart.md) pages. Open `welcome.html`, follow the link to the Install section and search for the same heading in the header. If a link works locally but fails after deployment, compare the generated path with `site.baseUrl` before editing the template.
