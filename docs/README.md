# LithoSharp documentation

[日本語](README.ja.md)

LithoSharp 6.3 publishes documentation from Markdown and a small JSON file. Start with the [quick start](quickstart.md) or use the [adoption guide](adoption-guide.md) to assess an existing site.

## Find an answer by input or output

| What you have | What to do with it |
|---|---|
| `lithosharp.json` and Markdown | [Build and preview](quickstart.md), then [configure navigation and search](docs-template.md) |
| A `.csproj` or `.slnx` | [Generate .NET API pages](code-example-verification.md) or [implement a C# site factory](cli.md) |
| An MCP client | [Search a site, cite a section and load `lithosharp-query` with Skills over MCP](agent-ready.md) |
| OpenAPI 3.0 or 3.1 JSON | [Publish operations, webhooks and schemas](cli.md#publish-an-openapi-reference) and [find affected articles with `api-diff`](code-example-verification.md) |
| Translated articles | [Check revisions and structure](cli.md) and [proofread the Git diff](proofreading.md) |
| C# examples | [Compile fences and run trusted examples with `test-examples`](code-example-verification.md) |
| A 6.2 site | [Update the tool, check API references and refresh MCP](migration-6.3.md) |
| A 6.1 site | [Check bundle and API settings](migration-6.2.md) |
| A 6.0 site | [Update the CLI and check published files](migration-6.1.md) |
| A v5 site with inbound links | [Map old packages, commands and URLs](migration-6.0.md) |
| A diagnostic such as `LMD005` or `LSM013` | [Find the failing stage and repair the source](diagnostics.md) |
| A built `dist/` directory | [Check links and compare a deployment baseline](generated-output-checks.md) |
| `llms-index.json` | [Find the Markdown URL for an article or symbol](agent-ready-metadata.md) |
| Design notes and C# code | [Check notes with SharpDeps and publish them beside the .NET API](knowledge-network.md) |
| A local OKF bundle | [Inspect and validate the bundle](open-knowledge-format.md) |

## Build your first site

- [Create, build and preview a site](quickstart.md) in a fresh directory.
- [Try the complete editing workflow](golden-path.md) with a deliberately broken link.
- [Update a 6.0 project](migration-6.1.md) or [migrate from 5.x](migration-6.0.md) while retaining published URLs.
- Browse the [C# example](../samples/LithoSharp.DocsSample/README.md#from-a-c-model-to-checked-output).

## Choose the content and presentation

- [Docs settings](docs-template.md) and [CSS](layout-css-contract.md) control navigation and presentation.
- [Typed Markdown](typed-markdown-collections.md), [typed YAML](typed-yaml-collections.md) and [source generators](source-generators.md) describe the C# content pipeline.
- [MDX](mdx.md) adds React components. [Assets and images](assets-and-images.md) covers files and social cards.
- [API documentation and code examples](code-example-verification.md) connects reference pages to guides.
- [Markdown mirrors](agent-ready.md), [machine-readable metadata](agent-ready-metadata.md) and [Open Knowledge Format](open-knowledge-format.md) cover tool access to published articles.
- For an existing site, review [Docusaurus migration](docusaurus-migration.md).

## Configure Markdown and editing

- [Markdown syntax](markdown-profiles.md), [Syntamark contracts](syntamark-contracts.md) and [metadata constraints](semantic-constraints.md)
- [VS Code](../extensions/lithosharp-vscode/README.md), [the language server](language-server.md), [reference edits](reference-editing.md) and [C# rename previews](csharp-reference-rename.md)
- [Japanese proofreading](proofreading.md) with source ranges, quick fixes and SARIF

## Diagnose, test and operate

- [CLI commands](cli.md), [diagnostic reference](diagnostics.md) and [tool capabilities](tooling-capabilities.md)
- [Generation checks](site-quality.md), [existing output checks](generated-output-checks.md) and [compatibility](compatibility-contract.md)
- [Tests](testing.md), [snapshot queries](Testing-v2-api.md) and [watch verification](formal-verification.md)
- [Build stages](build-graph.md), [incremental work](incremental-builds.md), [performance](performance.md) and [limitations](known-limitations.md)

## Select packages

[Distribution and installation](distribution.md) describes the CLI, three runtime packages and the editor extension. Keep package and tool versions aligned.

## Languages and historical material

Use the language link at the top of a guide to change languages. For older projects, consult the upgrade notes for [5.0](migration-5.0.md), [3.0](migration-3.0.md) and [2.2](migration-2.0.md).
