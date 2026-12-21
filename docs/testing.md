# Testing sites

[日本語](testing.ja.md)

Reference `LithoSharp.Testing` in the test project. Use a temporary host when the test covers generation, and a document snapshot when the input is already an HTML string or an `HtmlNode`.

## Test a generated page

```csharp
using LithoSharp;
using LithoSharp.Testing;

var site = new DocsSite
{
    Pages = [new GuideSource("welcome.md", "# Welcome\n\n## Next steps\n\nRead the manual.")]
};
await using var host = await SiteTestHost.CreateAsync(site);
host.AssertSucceeded();
host.AssertRoute("/welcome.html", "welcome.html");
using var page = await host.OpenPageAsync("/welcome.html");
page.AssertText("article h1", "Welcome");
page.AssertLink("#next-steps");
```

A host generates into an isolated directory. Dispose it asynchronously after closing any opened pages. For a project with a factory, pass `SiteTestHost.CreateAsync(factory, new SiteFactoryContext(projectDirectory))`. The project must supply its source files, generated catalogs and any components required during generation.

A host can also check absent routes, artifacts and diagnostics. Assert success before reading generated files. Test a failed generation separately and inspect the actual diagnostic or exception.

## Test a component

```csharp
using LithoSharp;
using LithoSharp.Testing;

using var document = SiteTestDocument.Render(
    new HtmlNode("a", "Read & write").With(("href", "/guide/")));
document.AssertAttribute("a", "href", "/guide/");
document.AssertText("a", "Read & write");
```

To check existing HTML, use `SiteTestDocument.Parse(html)`. Query the current tree through `Snapshot`. See [the snapshot contract](Testing-v2-api.md) for ownership, selectors and migration.

## Cover the deployment

Add tests for a public subpath, missing articles, old fragments and a page in each language. Run [verify-dist](generated-output-checks.md) on the transferred files. Use a browser to exercise keyboard focus, local search and interactive components.

## Test the v6 publishing boundary

Build a valid page in a temporary project and save the published bytes. Introduce a broken fragment in the source and check the diagnostic and the previous output together. Restore the target, change the body and check that the new build publishes the edit. See the [CLI walkthrough](golden-path.md).
