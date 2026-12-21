# Generated site compatibility contract

[日本語](compatibility-contract.ja.md)

The public contract consists of documented package APIs, configured routes, output formats and editor or CLI protocols. Keep a verified output baseline when upgrading.

## API compatibility

Version 6.0 consolidates site generation in `DocsSite`. Use the current [C# factory](cli.md) and [package list](distribution.md). A major upgrade can require changes to C# code. Review [migration from 5.x](migration-6.0.md) before restoring packages.

## Markdown analysis and validation boundaries

Markdown uses Syntamark 4.0.1. The renderer determines public IDs, links and HTML. A leading H1 normally supplies or matches the page title. Later H1 headings report `LMD101`. An editor diagnostic and a deployment inspection cover different inputs.

## URL model

Set an absolute HTTP or HTTPS `site.baseUrl`, including the deployment path. Use source-relative Markdown links. The default mapping removes the source extension and adds `.html`. The `clean` style writes directory indexes. Set `routePrefix` to keep an existing path prefix.

## Route value contract

Use the resolved public URL for navigation and the relative output path for the file system. Preserve path case. Do not depend on a host resolving case differences, missing files or ambiguous variants. A source route and an asset cannot share an output path.

## Docs artifacts

The site includes articles, a home page, `404.html`, `search.html`, `sitemap.xml`, local search data, styles and social cards. A page may have a table of contents. Default navigation and search are supplied by the template.

## Blog artifacts

A site can opt into blog presentation through `blog` in JSON or `BlogSiteTemplate` in C#. Article routing still uses the same settings. To keep an older `/posts/` deployment set `routePrefix` explicitly.

## Shared optional artifacts

[Markdown mirrors](agent-ready.md), [knowledge bundles](open-knowledge-format.md), [MDX assets](mdx.md) and [raster cards](assets-and-images.md) depend on their selected settings and inputs. The deployment manifest lists the actual files for each build.

## Atomic-output and portability boundaries

Publish from the generated output directory. Keep output and private state on the same volume so the staged directory can be moved. Unmanaged files require review. A machine interruption still requires checking the current state before a new deployment.

## HTML compatibility

Use semantic elements and [documented CSS hooks](layout-css-contract.md) for customization. Changes to whitespace, attribute order or generated asset names can occur across releases. Test URL compatibility, navigation, accessibility and interactive behavior with the actual candidate.

## Compare a v5 publication with v6

Keep one old URL with a fragment for each routing style you use. Test the URL against a candidate under the same base path, including any trailing slash. Use [publication compatibility checks](generated-output-checks.md) to compare a larger set. A deployment manifest describes files, while a publication baseline records public addresses.
