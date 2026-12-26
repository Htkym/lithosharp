---
name: verify-watch-ordering
description: Check LithoSharp watch queue loss, barriers, shutdown, and generation witnesses when changing admission, rebuild scheduling, cache reuse, or watch progress.
---

# Verify watch ordering

## Coverage

- In `src/LithoSharp.Tool/WatchEventQueue.cs` check `Enqueue`, `FlushAsync`, `ConsumeAsync`, `ReportLoss`, `Dispatch`, `Stop`, and `CompleteAsync`.
- In `src/LithoSharp.Tool/DevServer.cs` check `CreateWatcher`. In `DevServer.Preview.cs` check the watch callback, capacity-one rebuild channel, initial generation, `/_lithosharp/watch-barrier` and rebuild loop in `RunPreviewAsync`.
- In `src/LithoSharp.Tool/WatchBuildProgress.cs` check `Invalidate`, `BeginBuild`, `Witness`, `Complete`, and `BarrierAsync`. Verify that stage reuse in `src/LithoSharp/Publishing/SiteBuild.cs` leaves the current batch in control of the witness.

Compare the covered code with source sync commit `46495911c17a5df442b39e6c381ae9cc143001d8` and the [source map](../../../eng/verification/source-map.md). After a squash merge, if the sync commit is unavailable, look for identical covered source blobs in main. Also match the delivery blobs for `WatchLossFence.spock`, `Test-Formal.ps1`, `source-map.md`, and this skill. If a reference is missing, record `blocked` and retain the recorded sync. Advance it only after confirming source correspondence and checking the model.

## Run and interpret

Run the canonical command from the repository root.

```powershell
pwsh -NoProfile -NonInteractive -File eng/verification/Test-Formal.ps1
```

Spock checks one native slot, up to four enqueue attempts, one fence request and a capacity-one wake channel. It explores cached and uncached completions. The check covers graceful queue shutdown while callbacks accept work. Consult the source map for exclusions and action boundaries.

Expect `fixed` to pass and `bug_cached_witness` to violate `witness_matches_batch`. Record the distinct state counts, depth and any unchecked rules. For unexpected counterexamples, use `statechart` with the failing model and replay the shortest trace against the mapped locks and callback order. If the trace can occur, record `bug` with the source steps and stop the release handoff for a decision. Otherwise correct the mismatched action and rerun the model. Report `in sync` or `updated` after checking the source correspondence and recording the Spock result.

Review new comments in the base-to-candidate diff independently, including changed sources, the model and the driver. Record this review separately from the property results.
