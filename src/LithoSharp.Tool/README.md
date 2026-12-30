# LithoSharp.Tool

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Tool/README.ja.md)

Build searchable documentation from Markdown, .NET APIs and OpenAPI 3.0 or 3.1 JSON. **The CLI includes an MCP server and the `lithosharp-query` skill for Skills over MCP.** An assistant can search a local build, read the exact section it cites and check an API signature.

The native executable handles `init`, Markdown builds, `serve`, `lsp` and queries against a built site. Keep its matching companion directories for C# factories, API extraction, MDX, raster cards and the other commands.

## Start a guide

The .NET tool runs the compiler and card renderer on the same runtime as the CLI. With the .NET 10 or 11 SDK, run the following commands from a new directory. On Windows the local executable is `.tools/lithosharp.exe`.

```sh
dotnet tool install LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp init Guide
.tools/lithosharp build Guide --dry-run
.tools/lithosharp build Guide --emit-deploy-manifest deploy.json
.tools/lithosharp serve Guide
```

Edit `Guide/content/welcome.md` during preview. A successful save updates the preview. If validation fails, the previous page remains available and the preview reports the error.

Set `site.baseUrl` in `Guide/lithosharp.json` before deploying. Publish `Guide/dist/` and keep `Guide/.lithosharp/` private. Use `--state-dir` for a separate state directory. The optional deploy manifest lists file sizes, MIME types and SHA-256 digests.

## Existing sites

- Use `lithosharp build MySite.csproj` with a trusted `ISiteFactory`. The build evaluates the project and runs its code.
- Run `lithosharp verify-dist -o Guide/dist --base-url https://example.com/` to audit an existing directory. Use the actual deployment base URL.
- Use `lithosharp --help` for preflight, proofread, Open Knowledge Format and migration commands.

See the [command reference](https://github.com/Htkym/lithosharp/blob/main/docs/cli.md), [JSON Schema](https://github.com/Htkym/lithosharp/blob/main/schemas/lithosharp.schema.json), [update from 6.0](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.1.md), [migrate from 5.x](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.md) and [distribution details](https://github.com/Htkym/lithosharp/blob/main/docs/distribution.md).

## Preflight checks

```sh
.tools/lithosharp preflight --mode static --input Guide/content/welcome.md --format json
```

Static preflight checks the named file without evaluating a project. Use `.tools/lithosharp preflight Guide.csproj --mode trusted` only for a project you trust. It compiles the project and runs its factory. Both modes report partial coverage. Use `build --dry-run` to check the rendered site.

## Search a local site

Set the client's stdio command to the absolute path of `.tools/lithosharp` and pass `mcp` and the absolute path of `Guide/dist` as separate arguments. From the working directory above, this is equivalent to `.tools/lithosharp mcp Guide/dist`. The preview can be stopped.

Try asking “Which command does the First steps section recommend? Cite the section.” A client with Skills over MCP can load `lithosharp-query` from the server. Clients can also call `search_docs`, `get_section` and `get_api_symbol` directly. See the [MCP guide](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.md) for examples and the optional compiler check.
