---
title: CLI, editor and language server
supported_version: "6.0"
---

Run `lithosharp init MyDocs` to create a project. From the project directory, `lithosharp build` writes the site, `lithosharp build --dry-run` validates without publishing, and `lithosharp serve` starts the preview.

The [VS Code extension](/packages/en/extensions-lithosharp-vscode/) runs `lithosharp lsp`. Install the CLI on `PATH` or set `lithosharp.cliPath` to its executable. Open the project directory to get link and front matter diagnostics. Follow a heading link or rename a heading to check references across files.

Run `lithosharp capabilities --format json` and check `tool.version`. For extension 0.7.0, use LithoSharp.Tool 6.0.0. If you installed it in `.tools`, point the editor to the same executable and restart the language server.

For Japanese proofreading, configure the Python executable and Yomiyasu script explicitly. Review the suggested replacement before applying a quick fix. The command-line `proofread` command also supports `--format sarif`. See the [proofreading guide](/reference/en/proofreading/).

## Search articles over MCP

After building a site, configure your MCP client to launch `lithosharp mcp MyDocs/dist`. Clients that support Skills over MCP can load `lithosharp-query`. To query the tools directly, pass a URL with its anchor from `search_docs` to `get_section`. See [API lookup and snippet checks](/reference/en/agent-ready/).
