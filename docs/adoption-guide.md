# Decide whether LithoSharp fits

[日本語](adoption-guide.ja.md)

Choose LithoSharp when you can publish files to a static host and want Markdown editing, local search and checked references. Try the project with several real articles before moving the rest.

## Fit and operating cost

A Markdown-only project needs the CLI and a JSON file. C# factories add a build and allow generated inputs and custom menus. A React component adds a Node.js worker and a dependency restore. Budget for those steps independently.

## Choose from existing assets and use

| Existing material | Start with |
|---|---|
| Markdown files with relative links | [Quick start](quickstart.md) |
| Strongly typed article metadata | [Content collections](typed-markdown-collections.md) |
| A .NET library | [API and code examples](code-example-verification.md) |
| Docusaurus content | [Conversion report](docusaurus-migration.md) |
| React and MDX | [Worker requirements](mdx.md) |

## Evaluate an Open Knowledge Format bundle

Run `lithosharp okf inspect --input knowledge --format json` against a local bundle. Review the declared version, concepts and diagnostics. See [OKF](open-knowledge-format.md) before deciding which files to publish.

## Try the Docs sample

Open [the Docs sample](../samples/LithoSharp.DocsSample/README.md), change an article and generate the site. Include one broken link and one missing required field in your evaluation. Check both the diagnostic and the files left on disk.

## Choose the smallest project

Try the [two-page tutorial](quickstart.md) under your real deployment prefix. If you only need to add API pages, set `api.projects` in the same JSON file. Move to a [C# factory](cli.md) when you need to construct pages or menus in code.
