# LithoSharp

[![build](https://github.com/Htkym/lithosharp/actions/workflows/build.yml/badge.svg)](https://github.com/Htkym/lithosharp/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/LithoSharp.svg)](https://www.nuget.org/packages/LithoSharp)

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/README.ja.md)

Build a static documentation site from Markdown and one configuration file. LithoSharp checks internal links and heading anchors before publishing. Add a .NET project to generate API pages and compile the C# examples in your guide.

These instructions target **LithoSharp 6.0.0**. Check [distribution and availability](https://github.com/Htkym/lithosharp/blob/main/docs/distribution.md) before installing. Existing users can follow the [v6 migration guide](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.md).

## Publish a guide

Use the native `lithosharp` executable for Markdown, or install the .NET tool with the .NET 10 or 11 SDK. The example uses a local .NET tool.

```sh
dotnet tool install LithoSharp.Tool --version 6.0.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide
.tools/lithosharp serve Guide
```

On Windows, the executable is `.tools/lithosharp.exe`. Edit `Guide/content/welcome.md` and save to refresh the preview. The leading H1 supplies the title and keeps its anchor. Link to another article with `[Setup](./setup.md#install)`. LithoSharp resolves it to the published URL and reports a missing heading at the source line and column.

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

| Task | Command |
| --- | --- |
| Validate a candidate without publishing | `lithosharp build Guide --dry-run` |
| Record paths, sizes, MIME types and SHA-256 | `lithosharp build Guide --emit-deploy-manifest deploy.json` |
| Audit an existing deployment directory | `lithosharp verify-dist -o Guide/dist --base-url https://example.org/help/` |

## Connect a .NET library

Add `"api": { "projects": ["../src/Library/Library.csproj"] }` to the configuration. A trusted `.slnx` solution works too. The compiler groups overloaded methods, preserves nullable annotations and resolves inherited documentation. Use a `csharp verify` fence to compile an example against the library. See [code example verification](https://github.com/Htkym/lithosharp/blob/main/docs/code-example-verification.md).

The guide and API pages link to each other when an article declares `sharpdeps.symbols` or mentions a known type in inline code. A [typed collection](https://github.com/Htkym/lithosharp/blob/main/docs/typed-markdown-collections.md) can also supply pages and navigation through a C# factory.

## Choose the integration

| Distribution | Use |
| --- | --- |
| [LithoSharp](https://github.com/Htkym/lithosharp/blob/main/docs/source-generators.md) | C# site definitions, social cards, source generation, analyzers and code fixes |
| [LithoSharp.Tool](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Tool/README.md) | Build, preview, inspect and run the language server |
| [LithoSharp.Mdx](https://github.com/Htkym/lithosharp/blob/main/docs/mdx.md) | Render trusted MDX and React components with the optional Node.js worker |
| [LithoSharp.Testing](https://github.com/Htkym/lithosharp/blob/main/docs/testing.md) | Inspect pages, diagnostics and artifacts in isolated site tests |
| [VS Code extension](https://github.com/Htkym/lithosharp/blob/main/extensions/lithosharp-vscode/README.md) | Navigate links and headings, inspect diagnostics and apply proofreading fixes |

Local search opens the matching section and supports Japanese terms. Larger sites load index chunks on demand. [Agent Ready](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.md) produces Markdown mirrors, `llms.txt`, `llms-full.txt` and a machine-readable index of sizes, estimated token counts, headings and symbols.

Enable `"okf": true` for a separate knowledge bundle. When importing an existing [Open Knowledge Format bundle](https://github.com/Htkym/lithosharp/blob/main/docs/open-knowledge-format.md), declare `okf_version: "0.2"` or `okf_version: "0.3"` in the root `index.md`. Review auxiliary files and the publication policy before serving a bundle.

## More examples

- [Quick start](https://github.com/Htkym/lithosharp/blob/main/docs/quickstart.md) and [CLI reference](https://github.com/Htkym/lithosharp/blob/main/docs/cli.md)
- [Typed documentation](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.md), [blog](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.Sample/README.md) and [MDX](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.MdxSample/README.md)
- [Official site source](https://github.com/Htkym/lithosharp/blob/main/site/README.md), [documentation index](https://github.com/Htkym/lithosharp/blob/main/docs/README.md) and [changelog](https://github.com/Htkym/lithosharp/blob/main/CHANGELOG.md)
