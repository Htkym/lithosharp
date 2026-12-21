# Distribution and installation

[日本語](distribution.ja.md)

This guide describes the 6.0 distribution. Check [GitHub Releases](https://github.com/Htkym/lithosharp/releases) and [NuGet](https://www.nuget.org/packages/LithoSharp.Tool) before pinning a version. A tag in source code alone does not establish publication.

## NuGet packages

| Package | When to use it |
|---|---|
| `LithoSharp.Tool` | Install the CLI with `dotnet tool install` |
| `LithoSharp` | Reference the C# authoring API, image support and compiler extensions |
| `LithoSharp.Mdx` | Add the optional MDX renderer to a C# consumer |
| `LithoSharp.Testing` | Exercise a site or query generated HTML in tests |

```sh
dotnet tool install LithoSharp.Tool --version 6.0.0 --tool-path .tools
.tools/lithosharp --version
.tools/lithosharp init MyDocs
.tools/lithosharp build MyDocs
```

For native Linux x64 distribution, unpack `LithoSharp.Tool.6.0.0.linux-x64.zip` and keep the companion directories beside `lithosharp`. If the archive utility did not retain the executable bit, set it on the CLI. Use `./lithosharp init MyDocs` and `./lithosharp build MyDocs` for a Markdown site. C# compilation, API projects and verified C# snippets still need their SDK or managed companion. Keep the full installation together.

## VS Code extension

Install the LithoSharp VSIX in VS Code. The extension launches the CLI found on `PATH` or at `lithosharp.cliPath`. A local installation under `.tools` requires an explicit path if that directory is absent from `PATH`.

## MDX worker restore

A Markdown-only build needs no Node.js. For trusted MDX inputs use Node.js 24.13.0 and restore the [worker dependencies](mdx.md). Keep the lock file and worker sources from one release.

## Manual language-server use

Configure an LSP client to run `lithosharp lsp` over standard input and output. For initialization options and diagnostics, see [the language-server guide](language-server.md).
