# Distribution and installation

[日本語](distribution.ja.md)

This guide describes the 6.3 distribution. Check [GitHub Releases](https://github.com/Htkym/lithosharp/releases) and [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) before pinning a version. A tag in source code alone does not establish publication.

## NuGet packages

| Package | When to use it |
|---|---|
| `LithoSharp.Tool` | Install the CLI with `dotnet tool install` |
| `LithoSharp` | Reference the C# authoring API, image support and compiler extensions |
| `LithoSharp.Mdx` | Add the optional MDX renderer to a C# consumer |
| `LithoSharp.Testing` | Exercise a site or query generated HTML in tests |

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp --version
.tools/lithosharp init MyDocs
.tools/lithosharp build MyDocs
```

The .NET tool includes a compiler and a card renderer for each target framework. A .NET 10 installation runs both on .NET 10. A .NET 11 installation uses the .NET 11 builds. Keep the SDK required by your API projects available.

For a Windows x64 package, extract `LithoSharp.Tool.6.3.0.win-x64.zip` into a new directory. From that directory, run `.\lithosharp.exe --version` in PowerShell. Keep the companion files from the same archive. Check which assets are available for the selected release.

For native Linux x64 distribution, unpack `LithoSharp.Tool.6.3.0.linux-x64.zip` and keep the companion directories beside `lithosharp`. If the archive utility did not retain the executable bit, set it on the CLI. Use `./lithosharp init MyDocs` and `./lithosharp build MyDocs` for a Markdown site. C# compilation, API projects and verified C# snippets still need their SDK or managed companion. Keep the full installation together.

## Use MCP with a built site

Both the .NET tool and the native CLI serve [MCP and Skills over MCP](agent-ready.md). Start with `.tools/lithosharp mcp MyDocs/dist` for the local .NET tool above. With the native CLI, use its executable path in place of `.tools/lithosharp`. A native query against a built site needs no SDK or Node.js.

The server embeds the `lithosharp-query` skill and its API examples. For clients that only load skills from disk, the native archive also includes `skills/lithosharp-query/`. Keep its `references/` directory with `SKILL.md`.

## VS Code extension

Install the LithoSharp VSIX in VS Code. The extension launches the CLI found on `PATH` or at `lithosharp.cliPath`. A local installation under `.tools` requires an explicit path if that directory is absent from `PATH`.

## MDX worker restore

A Markdown-only build needs no Node.js. For trusted MDX inputs use Node.js 24.13.0 and restore the [worker dependencies](mdx.md). Keep the lock file and worker sources from one release.

## Manual language-server use

Configure an LSP client to run `lithosharp lsp` over standard input and output. For initialization options and diagnostics, see [the language-server guide](language-server.md).

## Check the executable before upgrading

Run `.tools/lithosharp capabilities --format json`. For v6.3.0, expect `tool.version` and `core.version` to be `6.3.0`. The schema can still be `1.0`. Use that executable in CI and in VS Code with extension 0.8.1. Remove v5 component references using the [upgrade table](migration-6.0.md).
