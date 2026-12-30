# Upgrade from LithoSharp 6.2 to 6.3

[日本語](migration-6.3.ja.md)

Keep your existing `lithosharp.json`. Update `LithoSharp` and any `LithoSharp.Mdx` or `LithoSharp.Testing` references to 6.3.0. The runtime and compiler extensions use [Syntamark 4.1.0](syntamark-contracts.md).

## Update the CLI and rebuild

For an existing [local tool installation](distribution.md) in `.tools`, run these commands from the parent directory of `MyDocs`.

```sh
dotnet tool update LithoSharp.Tool --version 6.3.0 --tool-path .tools
.tools/lithosharp capabilities --format json
.tools/lithosharp build MyDocs --verify-hashes
```

Check that `tool.version` and `core.version` both report `6.3.0`.

The .NET tool now includes a compiler and a card renderer for each runtime. On a .NET 10 host, both run on .NET 10. Keep the SDK required by your API projects.

The first build can recreate [cached page snapshots](incremental-builds.md). Keep the ownership manifest in the private state directory.

## Check the published API

For [OpenAPI 3.1](cli.md#publish-an-openapi-reference), review the new webhook pages and links to component schemas. Compare the previous JSON with the files in `api.openapi` using `.tools/lithosharp api-diff MyDocs --baseline previous.json --format json`. Review the source locations in [`impacts`](code-example-verification.md).

If you serve `MyDocs/dist` over [MCP](agent-ready.md), restart the server after rebuilding. Clients reading `get_api_symbol` can now use the optional Markdown fields `requestBody`, `responses` and `properties`. For an ambiguous name, retry with a full documentation ID from the error.
