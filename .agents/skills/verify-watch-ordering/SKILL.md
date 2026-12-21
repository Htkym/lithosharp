---
name: verify-watch-ordering
description: Check LithoSharp watch queue loss, barrier ordering, and queue shutdown when changing watch admission, rebuild scheduling, or publication of watch progress.
---

# Verify watch ordering

## Coverage

- In `src/LithoSharp.Tool/WatchEventQueue.cs` the model covers `Enqueue`, `FlushAsync`, `ConsumeAsync`, `ReportLoss`, `Dispatch`, `Stop`, and `CompleteAsync`.
- In `src/LithoSharp.Tool/DevServer.cs` it covers `CreateWatcher`. In `src/LithoSharp.Tool/DevServer.Preview.cs` it covers `RunPreviewAsync` (watch callback, capacity-one rebuild channel, initial generation, `/_lithosharp/watch-barrier` and the immediate rebuild loop).
- In `src/LithoSharp.Tool/WatchBuildProgress.cs` it covers `Invalidate`, `BeginBuild`, `Complete`, and `BarrierAsync`.

The source sync commit is `1d255c2b38d6f84bd6f6884c2891e15b5c665a1c`. Compare changes to these functions against the locked actions and callback order in the [source map](../../../eng/verification/source-map.md).

After a squash merge, if the recorded sync commit is absent from `main` history, find a `main` commit with identical Git blobs for all covered source and verification files. Match `WatchLossFence.tla`, `WatchLossFence.cfg`, `Test-Formal.ps1`, `source-map.md`, and this skill alongside the three source files. For the initial sync, take the verification blobs from the LS-14 delivery commit in its coordination receipt because the source sync commit precedes those files. Use the recorded delivery blobs for later updates as well when the sync commit precedes them. If the matching commit or the reference blobs are unavailable, record `blocked` and keep the recorded sync. Advance it only after confirming the model describes the candidate source and the check passes.

## Run and interpret

Run the canonical command from the repository root.

```powershell
pwsh -NoProfile -NonInteractive -File eng/verification/Test-Formal.ps1
```

TLC checks one native slot, up to four enqueue attempts, one fence request, and a capacity-one rebuild wake channel. The model assumes ordinary native callbacks, a single consumer and rebuild loop, an open rebuild channel, and callbacks and build attempts that reach completion. Queue shutdown covers draining and reporting at the callback boundary. See the [source map](../../../eng/verification/source-map.md) for the action boundaries and omitted effects.

Read each TLA+ result with `/statechart`. For a counterexample, follow the shortest trace against the mapped source, checking whether each action can occur under the same lock and in the same order. If it can, record `bug` with the source steps and stop the release handoff for a decision. If an action crosses a real lock boundary or has an impossible precondition, correct the model and rerun it. Report `in sync` or `updated` after checking the source correspondence and recording the TLC result.

For every change, invoke `no-comments` by name and obtain an independent review of comments in the base-to-candidate diff, including the changed sources, model, and driver. Record the comment review separately from the property results.
