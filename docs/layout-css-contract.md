# Layout and component CSS contract

[日本語](layout-css-contract.ja.md)

See [the Docs configuration](docs-template.md) for the complete setup. Use `theme.cssFiles` to load a project stylesheet after `assets/site.css`. A stylesheet can live under `publicDir` or in the project directory.

The default layout uses a header and footer, a `main` landmark, the `.docs-nav` menu, the `article#docs-main` content target and an optional `.docs-toc`. A page without eligible headings omits the table of contents. The header provides a search input when enabled. The search page has its own input.

```css
:root {
  --link: light-dark(#005b56, #87e1ce);
  --rule: light-dark(#ceddd8, #405a55);
}
.docs-nav a[aria-current="page"] { font-weight: 700; }
article h2 { scroll-margin-top: 1.5rem; }
article pre { overflow-x: auto; }
:focus-visible {
  outline: 3px solid var(--link);
  outline-offset: 3px;
}
```

A custom `DocsSite.Navigation` callback is responsible for accessible labels and current-page markers. The [website menu](../site/WebsiteMenu.cs) shows grouped links, language selection and adjacent guide links. Use ordinary anchors so readers can navigate even when JavaScript is unavailable.

## Theme switching

The default styles use `color-scheme: light dark`. Define both colors for borders, links, inputs and code backgrounds. Check keyboard focus, long headings and the mobile menu with the system set to each theme. Test in a browser after deployment because CSS and content policies can differ from local previews.

## Check an anchor below a sticky header

Open a URL that ends in a heading fragment, then reach the same section from search and the table of contents. At narrow widths, check that the header leaves the heading visible and that the next Tab reaches a visible control.
