---
title: CLI, editor and language server
supported_version: "6.0"
---

Run `lithosharp init MyDocs` to create a project. From the project directory, `lithosharp build` writes the site, `lithosharp build --dry-run` validates without publishing, and `lithosharp serve` starts the preview.

The [VS Code extension](/packages/en/extensions-lithosharp-vscode/) runs `lithosharp lsp`. Install the CLI on `PATH` or set `lithosharp.cliPath` to its executable. Open the project directory to get link and front matter diagnostics. Follow a heading link or rename a heading to check references across files.

For Japanese proofreading, configure the Python executable and Yomiyasu script explicitly. Review the suggested replacement before applying a quick fix. The command-line `proofread` command also supports `--format sarif`. See the [proofreading guide](/reference/en/proofreading/).
