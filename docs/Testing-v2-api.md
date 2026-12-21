# Testing v2 snapshot and query contract

[日本語](Testing-v2-api.ja.md)

The `LithoSharp.Testing` snapshot API exposes a read-only view of HTML. For a whole site, start with [site tests](testing.md). For a single component, render the node directly.

```csharp
using LithoSharp;
using LithoSharp.Testing;

using var document = SiteTestDocument.Render(
    new HtmlNode("a", "Read & write").With(("href", "/guide/")));
document.AssertAttribute("a", "href", "/guide/");
document.AssertText("a", "Read & write");
```

## Ownership and data

A `SiteTestDocument` owns its snapshot and all elements acquired from it. Keep queries inside its `using` scope. Dispose the document after asserting results. Disposed views throw `ObjectDisposedException`.

`Snapshot.Title` reports the document title. `TextContent` returns decoded text, including script and style text. Query the article itself when you want to exclude the rest of the page. A node can lack a source position if the parser created it while recovering HTML.

## Declared selectors and errors

`Query("article h1")` returns the first matching element or `null`. `QueryAll("main > article a[href]")` returns unique matches in tree order. Use `GetAttribute("href")` to inspect an attribute and `Children` to traverse child elements.

The selector language is bounded. Invalid syntax and unsupported features have separate exceptions, `HtmlSelectorSyntaxException` and `HtmlSelectorUnsupportedException`. An assertion with no match throws `SiteTestException`. Parsing a string does not run scripts or establish the page's layout in a browser.

## Migration

Move callers from a mutable DOM to `page.Snapshot.Query` and `QueryAll`. For a v6 component use `SiteTestDocument.Render(HtmlNode)`, or generate the containing page and call `OpenPageAsync`. Use `lithosharp verify-dist` to inspect a completed directory.

## Choose a query for a navigation test

Use `Snapshot.Query("article h1")` to inspect the first title. To detect duplicate titles, inspect the count returned by `Snapshot.QueryAll("article h1")`. A test for a single matching element can miss a second heading.
