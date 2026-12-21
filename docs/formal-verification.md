# Verify watch event ordering

[日本語](formal-verification.ja.md)

TLC checks the order in which LithoSharp handles file-watch events, reports queue overflow, and returns a watch barrier. When a request reaches the queue after an overflow, its barrier must report a completed build revision that covers that loss. When the queue stops, late producers cannot record new loss, and the consumer must drain admitted queue work and report pending loss before it exits.

## Run the check

Run this command from the repository root with PowerShell 7 and Java 21.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/verification/Test-Formal.ps1
```

The script looks for Java under `JAVA_HOME`, then on `PATH`. On Windows it also checks the Android OpenJDK 21.0.8 location. It looks for TLC 1.7.4 at `TLA2TOOLS`, in `~/.agents/tools/tlc-1.7.4/`, or in the repository's `.tmp/formal-tools/tlc-1.7.4/` cache. If the JAR is absent, the script downloads it to the cache. It checks the pinned SHA-256 before running TLC and keeps model-checking output in a temporary directory.

## Read the result

The model checks up to four native enqueue attempts, one native queue slot, one barrier request, and a capacity-one rebuild wake channel. It follows the callback's invalidation and the build's completed revision during active service, plus graceful shutdown of the queue. The model assumes the callbacks and builds reach completion. Watcher delivery, cancellation, and consumer faults are outside the model. [Model and source map](../eng/verification/source-map.md)

An invariant failure prints a trace of the actions that led to it. Compare those actions with the cited locks and callback order before recording a code defect. The same command runs in the **Formal verification (ubuntu-latest)** job on pushes and pull requests. When changing the covered code, follow the project verification skill. [Project verification skill](../.agents/skills/verify-watch-ordering/SKILL.md)

## Check the running preview as well

In a project with generated routes, delete a page during a rebuild. Once the watch queue drains, compare the catalog and HTTP response with a clean build. A body-only edit should reuse the compiled factory. See [incremental builds](incremental-builds.md) for the distinction between these inputs.
