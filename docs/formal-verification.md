# Verify watch event ordering

[日本語](formal-verification.ja.md)

Spock checks how LithoSharp handles file changes, queue overflow, and shutdown. A watch barrier must return a completed revision that covers any overflow recorded before the queue accepted the barrier. After the queue stops, late producers cannot record new losses. The consumer must finish accepted work and report pending loss before exiting.

A rebuild may reuse cached output. Its `WatchGeneration` must still identify the current input revision, and the generation must advance.

## Run the check

From the repository root, run this command in PowerShell 7.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/verification/Test-Formal.ps1
```

The script uses [Spock 0.20.0](https://github.com/leostera/spock/releases/tag/v0.20.0). For offline use, set `SPOCK` to the executable path. Otherwise the script checks `~/.agents/tools/spock/` and the repository's `.tmp/formal-tools/` cache. If neither contains Spock, it downloads the release for your platform. It verifies the archive and executable against pinned SHA-256 hashes. Linux and macOS need `tar` for extraction.

## Read the result

The `fixed` model must pass. The `bug_cached_witness` control deliberately returns an old revision on a cache hit. Spock must find a `witness_matches_batch` violation in that control. The script fails if either result differs or a check remains incomplete.

The model allows four enqueue attempts, one native queue slot, one barrier request and one pending rebuild wake. It checks ordering and deadlocks within those bounds. Watcher delivery, cancellation and consumer faults are outside the model. [Model and source map](../eng/verification/source-map.md)

For an unexpected failure, compare the trace with the locks and callback order in the source map. The **Formal verification (ubuntu-latest)** job runs the same command on pushes and pull requests. Follow the [project verification skill](../.agents/skills/verify-watch-ordering/SKILL.md) when you change the covered code.

## Check the running preview as well

In a project with generated routes, delete a page during a rebuild. Once the watch queue drains, compare the catalog and HTTP response with a clean build. A body-only edit should reuse the compiled factory. See [incremental builds](incremental-builds.md) for the distinction between these inputs.
