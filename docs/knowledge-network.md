# Connect knowledge notes to a .NET API

[日本語](knowledge-network.ja.md)

When `OrderStore.SaveAsync` changes, which design notes need an update? Use SharpDeps to find them. Publish the notes beside the API with LithoSharp so readers can follow the links in either direction.

This walkthrough uses [knowledge-compiler 1.4.6](https://github.com/GoogleCloudPlatform/knowledge-compiler/tree/v1.4.6), [SharpDeps 2.3.0](https://github.com/Htkym/sharpdeps) and LithoSharp.Tool 6.3.0. SharpDeps and LithoSharp read the same files independently. Both use Syntamark 4.1.0 to match OKF citations to source IDs. You can also use an existing [OKF 0.3 bundle](open-knowledge-format.md).

## Prepare a workspace

Start in a trusted repository with a .NET 11 SDK, Python 3.10 or later and PyYAML 6. Set `KC` to the absolute path of your knowledge-compiler checkout. Keep it outside the workspace. Run the shell commands from the repository root.

```sh
dotnet tool install --global SharpDeps --version 2.3.0
dotnet tool install --global LithoSharp.Tool --version 6.3.0
```

For a trial in an empty directory, create a solution and copy the [starter vault](https://github.com/GoogleCloudPlatform/knowledge-compiler/tree/v1.4.6/examples/starter-vault). Skip the copy if you already have notes.

```sh
dotnet new sln -n Shop --format slnx
dotnet new classlib -o src/Shop -f net11.0
dotnet sln Shop.slnx add src/Shop/Shop.csproj
cp -R "$KC/examples/starter-vault" knowledge
mkdir docs
```

Save the following as `src/Shop/Orders.cs`.

```csharp
using System.Threading.Tasks;

namespace Shop;

public interface IOrderStore
{
    Task SaveAsync();
}

public sealed class OrderStore : IOrderStore
{
    public Task SaveAsync() => Task.CompletedTask;
}
```

Keep the original sources in `knowledge/raw/`. Treat the generated site as build output. Exclude `docs/dist/` from version control and from any additional document scans.

| Path | Purpose |
| --- | --- |
| `Shop.slnx`, `src/Shop/Shop.csproj` | Solution for code analysis and project for API generation |
| `knowledge/index.md` | Bundle root with `okf_version: "0.3"` |
| `knowledge/wiki/` | Notes selected for publication in this example |
| `knowledge/raw/`, `knowledge/log.md` | Original sources and change log |
| `docs/lithosharp.json`, optional `docs/content/` | Site configuration and hand-written guides |

## Connect a note to the code

Use knowledge-compiler to ingest material or distill a session into notes. For everyday notes, mention `IOrderStore` or `OrderStore.SaveAsync` in backticks. Link to another note with an ordinary Markdown link such as `[Storage](Storage%20policy.md#retention)`. Only use paths and headings that exist.

For a contract that CI must enforce, add `sharpdeps.symbols` to the note's YAML header. Try this in a public note in your **working copy**. Keep the existing OKF fields.

```yaml
sharpdeps:
  symbols: [Shop.IOrderStore, OrderStore.SaveAsync]
```

A rename now leaves a detectable reference. `check-docs` reports missing explicit symbols as `unresolved_symbol`. Incidental code spans remain suggestions. Use a fully qualified name or a documentation ID to disambiguate overloads. In a repository document such as `design/adr/storage.md`, `[Orders.cs](../../src/Shop/Orders.cs)` lets SharpDeps detect a file move. In an OKF note, use symbols for code outside the bundle. A link that escapes the bundle fails strict OKF validation.

## Publish the selected notes

Save this as `docs/lithosharp.json`. Paths are relative to that file. Replace the base URL with your site's actual address.

```json
{
  "$schema": "https://raw.githubusercontent.com/Htkym/lithosharp/main/schemas/lithosharp.schema.json",
  "site": {
    "title": "Shop Architecture & API",
    "baseUrl": "https://example.org/docs/",
    "language": "ja",
    "timeZone": "Asia/Tokyo"
  },
  "api": { "projects": ["../src/Shop/Shop.csproj"] },
  "bundles": [{
    "path": "../knowledge",
    "routePrefix": "knowledge",
    "includePaths": ["index.md", "wiki/"],
    "includeDrafts": false
  }]
}
```

## Run the checks in CI

Use a trusted checkout. Restoring and analyzing the project can execute build logic. The example uses a POSIX shell and checks the document report even when the query itself succeeds.

```sh
set -eu
python "$KC/scripts/vault_lint.py" knowledge --strict
dotnet restore Shop.slnx
sharpdeps sync --trusted --require-complete
sharpdeps check-docs --json > check-docs.json
python -c 'import json,sys; r=json.load(open("check-docs.json",encoding="utf-8-sig")); print(r["text"]); sys.exit(r["truncated"] or not r["text"].strip().endswith("issues: 0"))'
lithosharp okf validate --input knowledge --strict-lint
lithosharp build docs
lithosharp verify-dist -o docs/dist --base-url https://example.org/docs/
```

Expect `issues: 0`, `Completed` and `Conformant`. A citation such as `[^design-brief]` can refer to a matching entry in `sources[].id`. A missing ID still produces `LMD031`. If SharpDeps reports `Partial`, inspect `indexDiagnostic.causes` in `sharpdeps sync --trusted --require-complete --json`. For example, `markdown.link-target-resolution-pending` refers to document links.

Open the note under `docs/dist/knowledge/` through your static server. Follow **Related APIs** to the method, then **Conceptual Guides** back to the note. The Japanese labels are **関連 API リファレンス** and **関連ガイド**. Check the note's `symbols` in `docs/dist/llms-index.json`.

After editing code, run `sharpdeps relations --impact --git-diff HEAD --json`. Follow `mentions_symbol` to direct references. Explore `links_doc` with `inspect` or `relations` to find related notes. Impact traversal stops at document links. If you saved a previous assembly, run `lithosharp api-diff docs --baseline previous/Shop.dll --fail-on-breaking`.

## Check what readers can see

Review the [publication filters](open-knowledge-format.md) and the selected note text. A link to an excluded file can still display its label. Never put secrets in a public note, link label, target or source title.

Before deployment, search **all** of `docs/dist/` for a distinctive test phrase from a private source. Check HTML, Markdown, search data, `llms.txt`, `llms-full.txt` and `llms-index.json`. Inspect the file list for drafts, logs and attachments. For example, with ripgrep installed, run `rg -uuu -F 'PRIVATE_TEST_MARKER' docs/dist` after placing the marker in a private fixture. Expect no match. Inspect read errors separately.

## Query all three servers in VS Code

Save this in `.vscode/mcp.json`. Replace `<kc-plugin-dir>` with the absolute path to the checkout. Use a Python environment with the required dependencies. Start the servers after syncing and building. Only grant `--trusted` to a workspace you trust.

```json
{
  "servers": {
    "knowledge-compiler": {
      "type": "stdio",
      "command": "python",
      "args": ["<kc-plugin-dir>/scripts/mcp_stdio.py"],
      "env": { "KC_VAULT_PATH": "${workspaceFolder}/knowledge" }
    },
    "sharpdeps": {
      "type": "stdio",
      "command": "sharpdeps",
      "args": ["mcp", "--root", "${workspaceFolder}", "--trusted"]
    },
    "lithosharp": {
      "type": "stdio",
      "command": "lithosharp",
      "args": ["mcp", "${workspaceFolder}/docs/dist"]
    }
  }
}
```

Ask `kc_query_vault` for the design rationale and `kc_read_note` for the original note. Use SharpDeps `check_docs` and `relations` to verify code references. Call LithoSharp `get_api_symbol` with `{"symbol":"M:Shop.OrderStore.SaveAsync"}` to retrieve the published declaration and its guides. The vault server can read private notes. Only connect it to clients authorized to read the whole vault.
