# CLI and site factories

[日本語](cli.ja.md)

The v6 CLI accepts a directory, a JSON configuration file or a C# project. A directory containing `lithosharp.json` selects that file. To use a C# factory in the same directory, pass its `.csproj` explicitly.

## Inspection and migration

`lithosharp inspect MyDocs --format json` validates the selected site and reports its output paths. Selecting a C# project builds and loads the factory. Use [static preflight](tooling-capabilities.md) for source-only checks.

For a project created before v6, review the [upgrade steps](migration-6.0.md). Docusaurus users can inspect a source directory with `lithosharp migrate docusaurus directory`.

## One definition for both hosts

Create a library project referencing `LithoSharp`. Provide exactly one public, concrete `ISiteFactory` with a public parameterless constructor. This example uses the default `content` and `public` directories.

```csharp
using System.Threading;
using System.Threading.Tasks;
using LithoSharp;

public sealed class ManualFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new DocsSite
        {
            Site = new() { Title = "Manual", BaseUrl = "https://example.org/manual/" },
            Template = new() { EnableHeaderSearch = true }
        });
    }
}
```

Use `context.ProjectDirectory` for files read by the factory. A nonempty `Pages` collection replaces Markdown file discovery. To generate with the library, call `await site.BuildAsync(projectDirectory, cancellationToken)`.

## Commands

| Command | Result |
|---|---|
| `init [directory]` | Creates settings and a welcome page |
| `build [project]` | Validates and publishes output |
| `build [project] --dry-run` | Validates without replacing the output |
| `serve [project] --port 4317` | Starts the development preview |
| `verify-dist -o dist --base-url https://example.org/manual/` | Inspects files already on disk |
| `mcp MyDocs/dist` | Lets a local client [search and cite sections with MCP or Skills over MCP](agent-ready.md) |
| `lsp` | Starts the editor server over standard I/O |
| `capabilities -f json` | Reports the installed tool and contract versions |

`--output` overrides the destination. `--state-dir` selects the private state directory. `--emit-deploy-manifest` writes the file inventory and cannot be used with `--dry-run`. For C# builds, `-c Release` is the default. Use `--no-restore` after restoring the project explicitly. Use `--help` for the remaining commands.

## Structured output and 1.x compatibility

Machine clients can request `--format json` on build, inspect and serve. Check `schemaVersion`, `success`, `exitCode` and `diagnostics`. Build results include `generatedFiles`, `siteBasePath` and `cached`. See [the tooling contract](tooling-capabilities.md) before consuming a command-specific response.

## Troubleshooting

A missing local document or fragment stops the build. Fix the source location in the message and build again. If a directory contains several projects, pass one explicit project path. Use separate directories for output and state. See [diagnostics](diagnostics.md).

## Distribution boundaries

The native CLI handles ordinary Markdown builds. A C# project executes user code, and MDX can execute JavaScript. Build only trusted projects. Read [the installation guide](distribution.md) before distributing the tool.

## Run the CLI from a script

Use the same executable for discovery and the build. The following commands assume the local installation from the [quick start](quickstart.md).

```sh
.tools/lithosharp capabilities --format json
.tools/lithosharp build MyDocs --dry-run --format json
.tools/lithosharp build MyDocs --emit-deploy-manifest deploy.json
```

Check each exit code before continuing. The tool version identifies the installed product. `schemaVersion` identifies the response format. Keep `deploy.json` outside `MyDocs/dist/` and use it only after the publishing build succeeds.

## Configure the site

Add OpenAPI 3 JSON files, ordered sidebar groups and locale prefixes to `lithosharp.json`. Paths are relative to the project. The empty prefix selects pages outside the other locales.

```json
{
  "api": { "openapi": ["spec/store.json"] },
  "sidebar": [
    { "title": "Start", "pages": ["guide.md"] },
    { "title": "API", "prefix": "api", "collapsed": true }
  ],
  "locales": [
    { "code": "en", "label": "English", "prefix": "" },
    { "code": "ja", "label": "日本語", "prefix": "ja/" }
  ],
  "okf": true
}
```

The language switcher and `hreflang` links appear when both `guide.md` and `ja/guide.md` exist. Name operations and schemas in `sharpdeps.symbols` or inline code, for example `O:GET /items` and `S:Item`. Bundle external references in the JSON file before building.

## Check documentation changes

| Command | Purpose |
| --- | --- |
| `build MyDocs --verify-hashes` | Check the actual input and output bytes, including files whose timestamps were preserved. |
| `build MyDocs --no-build` | Read existing Release assemblies and XML comments without invoking MSBuild. |
| `mcp MyDocs --allow-compile` | Enable compiler diagnostics for snippets in a trusted project when the compiler is available. |
| `translation status MyDocs --format json` | Compare English and Japanese revisions and structure. |
| `translation record MyDocs` | Save reviewed source and target SHA-256 pairs. |
| `translation verify MyDocs --strict` | Fail on stale or missing translations and structural differences. |
| `proofread docs --git-diff main --python python --yomiyasu lint.py` | Check changed Markdown files with a local Yomiyasu script. |
| `api-diff MyDocs --baseline previous.dll --fail-on-breaking` | Find articles that refer to breaking changes. |
| `test-examples MyDocs --filter "guide*.md" --timeout-seconds 30` | Run explicitly marked examples from trusted sources. |

Prefix each command with `lithosharp`. Translation commands default to `--source-locale en --target-locale ja`. Without locale prefixes, use `guide.md` and `guide.ja.md`. Pass `--ledger` to override `.lithosharp/translation-reviews.json`. `status` reports differences. Use `verify --strict` for a CI check. Without a review record, a pair can pass the structural checks and still be `Unreviewed`. After reviewing the translations, use `record` to save the current hashes. Keep the ledger available to subsequent CI runs to detect changes to the source alone.

`LSTR001` reports a missing translation or a source-only change since review. `LSTR002` checks heading levels and explicit IDs. Both become errors with `--strict`. Fence attributes (`LSTR003`) and API symbols (`LSTR004`) must always agree. Use `--format json` or `--format sarif` for machine-readable reports.
