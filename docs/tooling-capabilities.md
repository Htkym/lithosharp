# Tooling capability contract (schema 1.0)

[日本語](tooling-capabilities.ja.md)

The LithoSharp 6.3.0 CLI reports its own version, the bundled library and the operations available to an integration. The report schema is `1.0`. A client can read it without executing project code.

## Invocation and exit code

```sh
lithosharp capabilities --format json
```

Read stdout as one JSON document. A successful call exits with 0. Processing errors exit with 1, usage errors with 2. Check the process exit code and `success` before reading `capabilities`. A failed call can return an error envelope instead.

## Report fields

| field | Type | Meaning |
| --- | --- | --- |
| `schemaVersion` | string | Report schema version. Currently `1.0`. Compatible on matching major |
| `success` | bool | Whether the report was generated successfully |
| `exitCode` | int | 0 or 1 (on report generation failure) |
| `tool` | identity | Running tool (`LithoSharp.Tool`) |
| `core` | identity | Core bundled with the tool (`LithoSharp`) |
| `project` | object | Resolution status of project context: `resolved`, `coreVersion`, `reason` |
| `contracts` | array | Known Tooling contracts (name / maturity / schemaVersion / description) |
| `capabilities` | array | Provided capabilities (name / maturity / schemaVersion / description / scope) |
| `error` | string? | Description on failure |

Compare `tool.version` with the CLI you intended to launch. A standalone capability query leaves `project.resolved` false and `project.coreVersion` null. To learn about a specific project, request an explicit inspection. Use `lithosharp inspect MyDocs --format json` for a fresh source-to-output map. Inspect a C# project only if you trust its build and factory code.

When a site discovers its articles from disk, `buildPlan` connects `content.inputRoot` and `content.sourcePath` to each artifact’s `path` and `publicPath`. For example, a preview can resolve `content/welcome.md` to `/welcome.html`. The `projectCoreVersion` field identifies the library referenced by the factory or the one used for a JSON site. A cached build can omit the plan. A factory that supplies virtual pages does not establish a disk path for each page. Do not guess those paths from the output names.

## Core capability list (schema 1.0)

The CLI reports ten stable capabilities. Match each feature by name and check its scope.

| name | scope | Meaning | Client behavior when capability is missing |
| --- | --- | --- | --- |
| `document-inspection` | `markdown`, `mdx`, `syntax`, `front-matter`, `project-resolution`, `generated-output`, `runtime` | Inspection of unsaved documents. `syntax` and `front-matter` can be executed without a project, and the remainder require explicit project operations | Disable unsaved analysis and display only built results |
| `versioned-snapshot` | `syntax`, `project-resolution` | Snapshots have document version and project generation, allowing stale results to be discarded | Explain the risk of displaying stale results and disable automatic updates |
| `serve-shutdown` | (none) | Structured serve shutdown via stdin. Shutdown requests that are duplicate, in-progress, or during startup are idempotent | Limit shutdown to Ctrl+C only, and display that limitation in the UI |
| `source-route-lookup` | `project-resolution` | Source-to-route lookup preserving project / collection / variant identification. Returns multiple candidates when multiple exist | Do not guess file extensions; report the route as unavailable |
| `mcp-stdio` | `mcp` | Local documentation and API queries | Skip server registration |
| `openapi-reference` | `api.openapi` | Publish OpenAPI 3.0 and 3.1 operations, 3.1 webhooks and schemas | Disable OpenAPI configuration |
| `translation-verification` | `translation` | Review revisions and structure | Check translations manually |
| `api-diff` | `api-diff` | Find affected guides for API changes | Report that impact analysis is unavailable |
| `test-examples` | `test-examples` | Run selected examples and tests | Disable example execution |
| `incremental-stage-cache` | `build` | Reuse unchanged build stages | Use a regular build |

### Tool-only Preview capabilities

| name | schemaVersion | scope | Meaning |
| --- | --- | --- | --- |
| `csharp-reference-rename` | `1.0` | `preview-csharp-rename` | Roslyn previews for explicit caller sources and metadata; incomplete scopes remain manual and no files are written. |
| `proofreading` | `1.0` | `proofread` | Explicit optional Yomiyasu execution with source-mapped findings and guarded edit previews; no project evaluation or document writes. |
| `open-knowledge-format` | `0.3` | `okf inspect`, `okf validate`, `okf export` | Standalone OKF 0.2 and 0.3 bundle inspection, validation and export; no project evaluation or computation execution. |
| `publication-compatibility` | `1.0` | `verify-dist` | Explicit published URL/anchor comparison against a verified manifest; no project evaluation or automatic baseline promotion. |
| `preflight-static-inputs` | `1.0` | `markdown`, `mdx` | Explicit source-only preflight without project evaluation. MDX requires an explicitly restored analysis worker. |
| `preflight-trusted-catalog` | `1.0` | `trusted-catalog` | Explicit compilation and trusted factory/catalog inspection without rendering. The capability report itself does not resolve project support. |

Run [static preflight](../src/LithoSharp.Tool/README.md#preflight-checks) to inspect named inputs. Trusted preflight compiles a project and runs its factory. Both cover only a phase of the build. Use `build --dry-run` to validate the staged site.

## Negotiation rules

Accept a newer minor schema version within a supported major version. Ignore unknown fields, scopes and capability names. If a required capability is missing, disable that feature and explain why. Read maturity as a string.

For the editor, inspect `capabilities.experimental.lithosharp` in the LSP initialization response. The server advertises `markdownInspection: true`, `mdxInspection: "on-demand-worker"` and `false` for both preflight flags. Invoke preflight through the CLI.

## Snapshot identity and validation state

Keep the URI, document version and project generation with a request. Discard a response for a superseded snapshot. A closed document can receive an empty diagnostic list without a version.

The [language server](language-server.md) sends `lithosharpOpenGeneration` and `lithosharpContextGeneration` with diagnostics and `lithosharp/analysisStatus`. The status includes `uri`, `version`, `language`, `state` and `message`. Optional `projectStatus`, `schemaName`, `schemaScope`, `projectId`, `projectGeneration` and `contextAcquiredAt` describe the context used.

`ready` means syntax analysis was available. `NoContext` leaves project routes and schema checks unresolved. A partial result, unavailable analysis or `LSM013` requires further inspection. Run the site build for custom validators, generated output and cross-document checks.

## Diagnostics and position conversion contract

CLI diagnostics use one-based lines and columns. The language server uses zero-based UTF-16 positions. Preserve the original line endings and account for supplementary characters when converting ranges. Show diagnostics without a source position at project level. Map Info, Warning and Error to LSP Information, Warning and Error.
