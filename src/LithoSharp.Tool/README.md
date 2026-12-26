# LithoSharp.Tool

English | [日本語](https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Tool/README.ja.md)

Build and preview static documentation. The native distribution runs `init`, Markdown `build`, `serve` and `lsp` in a single executable. Keep its companion directories alongside the executable for C# factories, API extraction, additional commands, MDX and optional raster cards.

## Start a guide

With the .NET 10 or 11 SDK, run the following commands from a new directory. On Windows the local executable is `.tools/lithosharp.exe`.

```sh
dotnet tool install LithoSharp.Tool --version 6.1.0 --tool-path .tools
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

See the [command reference](https://github.com/Htkym/lithosharp/blob/main/docs/cli.md), [JSON Schema](https://github.com/Htkym/lithosharp/blob/main/schemas/lithosharp.schema.json), [upgrade guide](https://github.com/Htkym/lithosharp/blob/main/docs/migration-6.0.md) and [distribution details](https://github.com/Htkym/lithosharp/blob/main/docs/distribution.md).

## Preflight checks

```sh
.tools/lithosharp preflight --mode static --input Guide/content/welcome.md --format json
```

Static preflight checks the named file without evaluating a project. Use `.tools/lithosharp preflight Guide.csproj --mode trusted` only for a project you trust. It compiles the project and runs its factory. Both modes report partial coverage. Use `build --dry-run` to check the rendered site.

## Search a local site

Configure your MCP client to run `lithosharp mcp Guide/dist`. A generated site needs no SDK for queries.

Clients that support Skills over MCP can load `lithosharp-query`. To use the tools directly, pass a URL from `search_docs` to `get_section`.
