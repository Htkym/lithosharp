# LithoSharp.Testing

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Testing/README.ja.md)

Run `dotnet add package LithoSharp.Testing --version 6.1.0` in your test project. `SiteTestHost` builds a site in a temporary directory and removes the directory on disposal.

```csharp
using LithoSharp;
using LithoSharp.Testing;

var site = new DocsSite
{
    Pages = [new GuideSource("setup.md", "# Setup\n\n## Install\n\nRun the installer.")]
};
await using var host = await SiteTestHost.CreateAsync(site);
host.AssertSucceeded();
host.AssertRoute("/setup.html", "setup.html");
host.AssertArtifact("setup.md");
using var page = await host.OpenPageAsync("/setup.html");
page.AssertText("h1", "Setup");
page.AssertLink("#install");
```

Use `SiteTestHost.CreateAsync(factory, context)` to exercise a trusted project factory. For a single component, `SiteTestDocument.Render(node)` creates a snapshot from an `HtmlNode`. Snapshots do not execute JavaScript or fetch remote assets. See [testing sites](https://github.com/Htkym/lithosharp/blob/main/docs/testing.md).

## Choose a test boundary

Use `SiteTestDocument.Render` for an isolated component, `SiteTestDocument.Parse` for saved HTML and `SiteTestHost` for an actual build. For example, test the text of a navigation link in isolation and check its destination again on a generated page mounted below `/manual/`.
