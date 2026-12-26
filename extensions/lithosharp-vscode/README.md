# LithoSharp for VS Code

[日本語](https://github.com/Htkym/lithosharp/blob/main/extensions/lithosharp-vscode/README.ja.md)

Build and preview LithoSharp sites in VS Code. Navigate headings and references, complete Markdown metadata and fix Markdown or MDX diagnostics.

**MCP and Skills over MCP** connect an assistant to a trusted project. The extension supplies the server configuration. LithoSharp.Tool 6.1.0 supplies the search tools and the `lithosharp-query` skill.

This guide covers extension 0.8.0 and LithoSharp 6.1.0. Install a Tool version that matches the site.

## Install and get started

Check the Marketplace for published extension versions.

Install [LithoSharp for VS Code](https://marketplace.visualstudio.com/items?itemName=htkym.lithosharp) from the Marketplace, or run:

```sh
code --install-extension htkym.lithosharp
```

Requirements:

- VS Code `^1.139.0`.
- LithoSharp.Tool 6 on PATH, in a local tool manifest, or at `lithosharp.cliPath`. The extension starts `lithosharp lsp`. C# sites also require an SDK for their target framework.
- Node.js 24.13.0 for MDX analysis. Markdown-only diagnostics do not require Node.js.

Create a site using the [Quick Start](https://github.com/Htkym/lithosharp/blob/main/docs/quickstart.md), open its folder in VS Code, and trust the workspace if you trust its code. Run `LithoSharp: Select Project`, then `LithoSharp: Build` and `LithoSharp: Open Preview`.
For MDX diagnostics, also run `LithoSharp: Restore MDX Worker` to install the bundled worker's locked dependencies.

## Project selection and commands

- The extension finds projects from static files, including `lithosharp.json`, `*.csproj` references, tool manifests and central package settings. Detection does not evaluate MSBuild.
- `LithoSharp: Select Project` selects a project explicitly. Multi-root workspaces keep selections per folder and distinguish projects with the same name.
- `LithoSharp: Build` builds and verifies the site. `LithoSharp: Validate Without Publishing` runs `build --dry-run`. `LithoSharp: Inspect Site` shows CLI inspection results.
- `LithoSharp: Start Server` and `LithoSharp: Stop Server` control the selected project's development server. Each project has its own server; stopping one does not stop another project's processes.
- The Output channel identifies the CLI. The status bar shows the selected project and short analysis, operation and serve states.

## Inspection status and diagnostic help

Click the status bar or run `LithoSharp: Show Inspection Status` to read details in Output and choose an existing explicit operation. The hover separates four facts:

- Current document analysis: not analysed, pending, analysis complete, or unavailable, for its current Markdown/MDX version. Analysis complete does not mean zero diagnostics or publication readiness.
- Project information: not acquired, acquired, or needs refresh, with the document's reported resolution state and applied context identity. Inspect or Build acquires a context. Its acquisition time does not establish that all inputs are current.
- Schema inspection scope: built-in binding, an acquired generated schema projection, custom types requiring Build, or unknown. Scope is reported by the actual inspection path. A schema name alone proves neither binding support nor binding success; MDX does not inherit Markdown binding scope.
- Last explicit operation: command, target, time and outcome. Preflight retains its reported stage, Partial coverage and deferred reasons.

Edits, close/reopen, rename, project selection and server replacement invalidate old document status. Detected changes to project inputs mark the context as needing refresh and withdraw it from live inspection. Only detected changes are covered; unmonitored inputs are not guaranteed current. The extension does not execute a factory or build merely to refresh the display.

While a project input is unsaved, a successful disk-based Build or Inspect does not acquire a context and the status shows needs-refresh, including on the first operation. Any previous context is withdrawn from live inspection. Save the input and rerun the operation to acquire a context; the extension does not save buffers automatically.

CLI responses must use the supported schema major and valid required fields. Process exit, envelope `success` and `exitCode` must agree. Failed, cancelled, invalid, unsupported and contradictory responses remain distinct; usable diagnostics and the original structured details stay in Output. Late operation results do not replace another selected project's status.

Registered Problems codes open the [diagnostic reference](https://github.com/Htkym/lithosharp/blob/main/docs/diagnostics.md), which explains the detection stage, edit target and remaining checks. Unknown codes remain plain codes. Generator and Analyzer diagnostics stay with their existing host and are not copied into this extension's collection.

## Preflight and capability reporting

`LithoSharp: Preflight` is an explicit trusted-workspace command. It probes the selected CLI's compatible capability report before offering **Static inputs** (the saved active Markdown/MDX file only) or **Trusted project catalog** (compilation and trusted factory/catalog execution). Missing capabilities, including the published Core/Tool 1.1 report, disable this operation with an explanation. Existing Build, Inspect and live diagnostics remain available. Versions alone never enable preflight, and unsaved buffers must be saved before this explicit file operation. Preflight never renders or publishes; a successful snapshot does not authorize later rendering.

The Output channel distinguishes the language server's bundled Core from the selected project's Core reference. Initialize does not acquire project capabilities. MDX worker availability is reported after actual analysis; an unavailable worker preserves Markdown diagnostics and points to `LithoSharp: Restore MDX Worker`. Restore and Restart replay already-open buffers. C# diagnostics and CodeFix remain with the Roslyn host; this extension does not implement a second C# server, `LSA1402`/`LSA1403` or FixAll.

## Editing and preview

Markdown/MDX diagnostics retain their original IDs. The extension sends UTF-16 range changes immediately and discards stale results. The server indexes local Markdown headings and updates referencing documents after edits. Markdown Outline entries use section ranges for the whole symbol and the original heading range for navigation. Hierarchy comes from Syntamark section parent keys; unavailable section information falls back to the known heading range. MDX retains its separate heading-based path. Typing does not run a full site build, SSR, or user modules.

Without project context (`NoContext`), syntax diagnostics and navigation remain available, but project-bound schema and route checks are unavailable. Acquired generated schemas provide static field, required-value, enum and nested-shape checks without executing user constructors, setters or factories during typing. Custom binding code remains a compiler/build check. Known Markdown text edits retain static schema and input classifications while withdrawing route and semantic evidence until explicit refresh. Partial analysis exposes only available facts. If input or resource limits leave no reliable range, the extension shows a separate analysis-unavailable status instead of inventing a Problems location. Corrected input clears that status. See the [typed-content walkthrough](https://github.com/Htkym/lithosharp/blob/main/samples/LithoSharp.DocsSample/README.md#from-a-c-model-to-checked-output) and [migration guide](https://github.com/Htkym/lithosharp/blob/main/docs/migration-3.0.md).

`LithoSharp: Open Preview`, `LithoSharp: Refresh Preview`, and `LithoSharp: Open in Browser` show the site's served output. Preview uses routes from site inspection. Unknown, draft, or unbuilt documents show an explanation. If an update fails, the last successful result remains labeled. A server started for preview stops when its last preview panel closes; a server started with `LithoSharp: Start Server` keeps running.

Preview shows saved, built documents; unsaved buffers have no preview. The MDX worker transpiles TypeScript without type-checking.

## References and guarded changes

Acquire project context with an explicit Inspect or Build before resolving
Markdown documents, headings or xrefs. Definition and reference results use the
selected collection, version and language. Choose the scope when one source
belongs to several variants; incomplete catalogs remain incomplete.

`LithoSharp: Preview Markdown Rename` displays the proposed changes and manual
scopes in Output. `LithoSharp: Rename Markdown References` adds an explicit
confirmation, then checks document versions, raw hashes, expected text and the
current project context before applying a text-only workspace transaction.
The commands cover proven static Markdown references. C#, generated C# and
dynamic MDX require separate review; see [C# reference previews](https://github.com/Htkym/lithosharp/blob/main/docs/csharp-reference-rename.md).

F2 uses the same confirmation and checks as the rename command. Any change
to the captured documents invalidates the transaction. Explorer moves show
a preview. Refresh project information after moving a file.

## Proofread Japanese Markdown

Set `lithosharp.yomiyasuScript` to the absolute path of `yomiyasu_lint.py` and select `lithosharp.pythonExecutable`.
Run `LithoSharp: Restart Language Server`, then `LithoSharp: Proofread with Yomiyasu`.
Open Quick Fix on a highlighted match. Only one exact, unchanged source range can receive an edit.
Ambiguous matches and decoded entities remain review-only. The script runs only on request.
In CI, use `lithosharp proofread guide.md --python python --yomiyasu /path/to/yomiyasu_lint.py --format sarif`.

MDX preflight passes `lithosharp.nodeExecutable` to the CLI as `--node-executable`, using the same configured Node as live analysis. A waiting preflight capability probe is cancelled when it is superseded, the workspace/settings change, or the extension is disposed; its owned process tree is stopped.

## Workspace trust

Project detection works in untrusted workspaces. Building, serving, language-server execution and worker installation require workspace trust. Workspace-provided executable paths are ignored until the workspace is trusted. The extension collects no telemetry.

## Settings

| Setting | Purpose |
| --- | --- |
| `lithosharp.cliPath` | CLI executable. Empty resolves a project-local dotnet tool, then the global PATH. |
| `lithosharp.projectPath` | Selected project file. |
| `lithosharp.languageServerPath` | Language server executable or DLL. Empty runs `lithosharp lsp`. |
| `lithosharp.workerDirectory` | MDX worker directory. Empty uses extension storage. Changing it requires `LithoSharp: Restart Language Server`. |
| `lithosharp.nodeExecutable` | Node.js executable for MDX analysis and Windows worker restoration. Empty uses environment defaults. Changing it requires `LithoSharp: Restart Language Server`. |
| `lithosharp.diagnosticDebounceMs` | Delay in milliseconds from 0 to 1000. The default is 0. |

## Troubleshooting

- Missing diagnostics: check the LithoSharp output channel, workspace trust, and whether the selected CLI supports `lsp`. Use `LithoSharp: Restart Language Server` after changing server or worker settings.
- MDX diagnostics unavailable: check Node.js 24.13.0 and run `LithoSharp: Restore MDX Worker`. Markdown diagnostics work without that restore.
- Site build or serving unavailable: install an SDK and Tool that support the site, then check the selected project and CLI path in the output channel.
- Preview unavailable: build the document and check its route, draft status and server output.

See [known limitations](https://github.com/Htkym/lithosharp/blob/main/docs/known-limitations.md) for Markdown compatibility, execution boundaries and supported platforms.

## Upgrade an existing workspace to v6

Run `lithosharp --version` in the workspace terminal. If you installed the CLI into `.tools`, set `lithosharp.cliPath` to the actual executable. Restart the language server and open two linked Markdown files. Change a target heading and confirm the referring file reports the broken fragment. Undo the edit to clear the diagnostic.

## Connect an MCP client

When VS Code trusts the workspace and the extension finds a LithoSharp project, the extension registers a local MCP server for the project. If several projects appear, use **LithoSharp: Select Project** to choose one. To reuse the settings, run **LithoSharp: Copy MCP Server Configuration**. The command copies JSON to the clipboard. Merge its `servers` entry into `.vscode/mcp.json` if needed. In an untrusted workspace, both registration and copying are disabled.

The configuration leaves `verify_csharp_snippet` disabled. Project builds can still run build targets, C# factories and MDX. For read-only access to an existing build, configure the client to run `lithosharp mcp Guide/dist` instead. See [local MCP queries](https://github.com/Htkym/lithosharp/blob/main/docs/agent-ready.md).

Ask the assistant to find a section and cite its URL. Clients with Skills over MCP can load `lithosharp-query`. Other MCP clients can use `search_docs` and `get_section` directly.
