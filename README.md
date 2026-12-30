# LithoSharp 6 for Markdown and .NET API documentation

[![build](https://github.com/Htkym/lithosharp/actions/workflows/build.yml/badge.svg)](https://github.com/Htkym/lithosharp/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/LithoSharp.svg)](https://www.nuget.org/packages/LithoSharp)

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/README.ja.md)

LithoSharp builds a searchable static site from Markdown, .NET APIs and OpenAPI 3.0 / 3.1 JSON, including output from `Microsoft.AspNetCore.OpenApi`.

- **Find the guide that needs an edit.** Compare an API with its previous contract using `api-diff`. The report points to the source files and lines that reference changed members, including C# examples.
- **Query the site offline.** `lithosharp mcp dist/` reads `llms-index.json` and offers the built-in `lithosharp-query` skill over MCP. An assistant can cite a section or inspect an API definition.
- **Check code before publishing.** Roslyn compiles `csharp verify` fences against your .NET project and maps diagnostics back to the Markdown source.
- **Publish Markdown with one native CLI.** Copy the generated files to a static host. No Node.js or application server is required.

This guide covers **LithoSharp 6.3.0** with **Syntamark 4.1.0**. [Install](https://github.com/Htkym/lithosharp/blob/main/docs/distribution.md) · [Upgrade from 6.2](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.3.md) · [All guides](https://github.com/Htkym/lithosharp/blob/main/docs/README.md) · [AI guide](https://github.com/Htkym/lithosharp/blob/main/llms.txt)

| I want to… | Start here |
| --- | --- |
| Publish Markdown on GitHub Pages or another static host | [Quick start](https://github.com/Htkym/lithosharp/blob/main/docs/quickstart.md) · [Base URL and deployment checks](https://github.com/Htkym/lithosharp/blob/main/docs/generated-output-checks.md) |
| Generate .NET API reference pages and compile C# examples | [`api.projects` and `csharp verify`](https://github.com/Htkym/lithosharp/blob/main/docs/code-example-verification.md) |
| Check broken links and preview changes in VS Code | [Language server](https://github.com/Htkym/lithosharp/blob/main/docs/language-server.md) · [Diagnostic codes](https://github.com/Htkym/lithosharp/blob/main/docs/diagnostics.md) |
| Connect an AI assistant to a local guide | [MCP, Skills over MCP and Markdown mirrors](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.md) · [JSON index fields](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready-metadata.md) |
| Connect design notes to .NET API pages | [Use OKF, SharpDeps and LithoSharp together](https://github.com/Htkym/lithosharp/blob/main/docs/knowledge-network.md) |

## Publish a guide

Use the native `lithosharp` executable for Markdown, or install the .NET tool with the .NET 10 or 11 SDK. The example uses a local .NET tool.

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide
.tools/lithosharp serve Guide --port 4317
```

Open [the preview](http://localhost:4317/welcome.html). On Windows, the executable is `.tools/lithosharp.exe`. Edit `Guide/content/welcome.md` and save to refresh the preview. The leading H1 supplies the title and keeps its anchor. Link to another article with `[Setup](./setup.md#install)`. LithoSharp resolves it to the published URL and reports a missing heading at the source line and column.

The starter created `Guide/lithosharp.json`. To deploy a Japanese guide under `/help/`, replace the file with the following settings.

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": { "title": "操作ガイド", "baseUrl": "https://example.org/help/", "language": "ja", "timeZone": "Asia/Tokyo" },
  "template": { "compactHome": true, "showTopicCards": true, "collapseTopics": true, "enableHeaderSearch": true },
  "footer": "Guide team"
}
```

Upload the contents of `Guide/dist/`. State lives in `Guide/.lithosharp/`. A validation failure leaves the previous publication in place.

Stop the preview with Ctrl+C and rebuild after changing the configuration.

| Task | Command |
| --- | --- |
| Validate a candidate without publishing | `.tools/lithosharp build Guide --dry-run` |
| Record paths, sizes, MIME types and SHA-256 | `.tools/lithosharp build Guide --emit-deploy-manifest deploy.json` |
| Audit an existing deployment directory | `.tools/lithosharp verify-dist -o Guide/dist --base-url https://example.org/help/` |

## Query your guide with MCP and Skills over MCP

Have your client start `.tools/lithosharp mcp Guide/dist`. It reads the built site and communicates over standard I/O. You can stop the preview server. The native CLI searches this directory offline without a .NET SDK.

For example, open the folder containing `.tools/` and `Guide/` in VS Code. Add this server to [`.vscode/mcp.json`](https://code.visualstudio.com/docs/agents/reference/mcp-configuration). On Windows, append `.exe` to the command path.

```json
{
  "servers": {
    "lithosharp": {
      "type": "stdio",
      "command": "${workspaceFolder}/.tools/lithosharp",
      "args": ["mcp", "${workspaceFolder}/Guide/dist"]
    }
  }
}
```

Ask “What should I do after editing the Welcome page? Cite the First steps section.” The starter guide tells you to run `lithosharp build`. The source link ends in `welcome.html#first-steps`.

A client with Skills over MCP can load `lithosharp-query` from the server. The skill tells the assistant to open the matching section before citing it and to use the full API ID for an overload. Clients without skill support can call `search_docs`, `get_section` and `get_api_symbol` directly. See [tool examples and project permissions](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.md).

## Connect a .NET library

Add `"api": { "projects": ["../src/Library/Library.csproj"] }` to the configuration. A trusted `.slnx` solution works too. The compiler groups overloaded methods, preserves nullable annotations and resolves inherited documentation. Use a `csharp verify` fence to compile an example against the library. See [code example verification](https://github.com/Htkym/lithosharp/blob/main/docs/code-example-verification.md).

The guide and API pages link to each other when an article declares `sharpdeps.symbols` or mentions a known type in inline code. A [typed collection](https://github.com/Htkym/lithosharp/blob/main/docs/typed-markdown-collections.md) can also supply pages and navigation through a C# factory.

For an OpenAPI 3.0 or 3.1 document, set `"api": { "openapi": ["spec/store.json"] }`. Refer to operations and schemas by ID, for example `O:GET /items`, `O:POST webhook:orderCreated` or `S:Item`. Run `.tools/lithosharp api-diff Guide --baseline previous.json` to locate articles and lines affected by a change.

For an English and Japanese site, run `.tools/lithosharp translation verify Guide --strict` to find missing translations and differences in headings, examples and symbols. The [CLI guide](https://github.com/Htkym/lithosharp/blob/main/docs/cli.md) shows how to set up sidebar groups and language links.

## Boundaries and non-goals

- The output is static. There is no per-request server-side rendering.
- OpenAPI `$ref` targets must be local to the JSON document. The reader never fetches external URLs.
- `csharp verify` compiles examples. Execution requires an explicit `test-examples` command on trusted code. `mcp dist/` reads the published files. Only build trusted projects or use trusted MDX and C# factories, which can run code.
- Docusaurus migration support is frozen at its current feature set.

## Choose the integration

| Distribution | Use |
| --- | --- |
| [LithoSharp](https://github.com/Htkym/lithosharp/blob/main/docs/source-generators.md) | C# site definitions, social cards, source generation, analyzers and code fixes |
| [LithoSharp.Tool](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Tool/README.md) | Build, preview, inspect and run the MCP or language server |
| [LithoSharp.Mdx](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.md) | Render trusted MDX and React components with the optional Node.js worker |
| [LithoSharp.Testing](https://github.com/Htkym/lithosharp/blob/main/docs/testing.md) | Inspect pages, diagnostics and artifacts in isolated site tests |
| [VS Code extension](https://github.com/Htkym/lithosharp/blob/main/extensions/lithosharp-vscode/README.md) | Navigate links, apply fixes and connect trusted projects to MCP |

Local search opens the matching section and supports Japanese terms. Larger sites load index chunks on demand.

## Find LithoSharp documentation with an AI assistant

Start with the [documentation map](https://github.com/Htkym/lithosharp/blob/main/docs/README.md) in this repository. On the [published site](https://htkym.github.io/lithosharp/), use [llms.txt](https://htkym.github.io/lithosharp/llms.txt) to browse Markdown links or [llms-index.json](https://htkym.github.io/lithosharp/llms-index.json) to select an article by `title` or `headings`. On this site, look up API names such as `WebsiteExamples.HasPublishedVersion` in `title`. Check the version on the published site when working from a development branch.

For example, to answer “How do I validate a site without replacing it?”, find [CLI and site factories](https://htkym.github.io/lithosharp/reference/en/cli/index.md) in the index, fetch its `url` and look up `build MyDocs --dry-run`. Cite the guide and the matching section. The index includes `bytes` and `estimatedTokens` so a client can choose individual pages before loading the entire `llms-full.txt` export.

Your own sites publish the same files by default. Set `"agentReady": false` to omit them. Review the Markdown output before deploying.

Mount an OKF vault from knowledge-compiler or another authoring tool with `bundles`. [Connect notes to .NET APIs](https://github.com/Htkym/lithosharp/blob/main/docs/knowledge-network.md) shows how to check references with SharpDeps and publish selected notes with links in both directions.

Enable `"okf": true` for a separate OKF 0.3 knowledge bundle. When importing an existing [Open Knowledge Format bundle](https://github.com/Htkym/lithosharp/blob/main/docs/open-knowledge-format.md), declare `okf_version: "0.2"` or `okf_version: "0.3"` in the root `index.md`. Review auxiliary files and the publication policy before serving a bundle.

## More examples

- [Quick start](https://github.com/Htkym/lithosharp/blob/main/docs/quickstart.md) and [CLI reference](https://github.com/Htkym/lithosharp/blob/main/docs/cli.md)
- [Typed documentation](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.md), [blog](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.Sample/README.md) and [MDX](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md)
- [Official site source](https://github.com/Htkym/lithosharp/blob/main/site/README.md), [documentation index](https://github.com/Htkym/lithosharp/blob/main/docs/README.md) and [changelog](https://github.com/Htkym/lithosharp/blob/main/CHANGELOG.md)
