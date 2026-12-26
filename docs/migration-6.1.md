# Upgrade to LithoSharp 6.1

[日本語](migration-6.1.ja.md)

A 6.0 project can keep its existing `lithosharp.json`, routes and Markdown. For older sites, first follow the [5.x to 6.0 upgrade guide](migration-6.0.md).

## Check the installed tools

Update the CLI and the LithoSharp packages your site uses to 6.1.0. Use extension 0.8.0 in VS Code. Check the [distribution guide](distribution.md) for availability. Keep the native executable with its matching companion directories. In an MDX project, restore the worker dependencies for the new installation.

```sh
lithosharp capabilities --format json
lithosharp build MyDocs --verify-hashes
```

Check that `tool.version` and `core.version` both report `6.1.0`. Keep the state directory separate from the published files. The first build refreshes the cache. Use `--verify-hashes` when a copy or restore could preserve file sizes and timestamps.

Allow extra disk space for `.lithosharp/pages/` and `.lithosharp/stages/`. A first build of a large site can take longer than in 6.0. Subsequent builds can reuse page bodies and stage results. See [measurements and storage costs](performance.md).

## Compare the published files

Check inbound links and anchors against the previous site. Deploy the whole output directory together. Large sites need the current `assets/nav-*.json` file, `search-index.json` and matching `search/` chunks. Review custom code block styles in both themes. Markdown mirrors contain the original code.

If you set `"okf": true`, the generated bundle uses OKF 0.3. Read concept paths from `knowledge/index.md`. A clean URL such as `guide/` can point to `knowledge/guide.md`. Validate the bundle with `lithosharp okf validate --input MyDocs/dist/knowledge --strict-lint`.

## Choose what a client can access

To share a local copy with an MCP client, use `lithosharp mcp MyDocs/dist` on an [Agent Ready](agent-ready.md) build. A client that supports Skills over MCP can load `lithosharp-query`. Snippet compilation requires explicit opt-in on a trusted project. Run [executable examples](code-example-verification.md) separately with `test-examples`.
