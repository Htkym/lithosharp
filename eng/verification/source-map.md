# WatchLossFence source map

[WatchLossFence.spock](WatchLossFence.spock) models the queue and the rebuild loop at [4649591](https://github.com/Htkym/lithosharp/tree/46495911c17a5df442b39e6c381ae9cc143001d8). Each action represents a lock boundary or a point where another task can run.

## Bounds and assumptions

- The model starts with an empty queue and a running initial build. It allows four native enqueue attempts, including late producers after shutdown. Production holds 256 native records. The model holds one, plus one barrier in the same FIFO.
- A single consumer reports each group of losses before dispatching the captured record. A positive `pending_loss` stores the ordinal of the newest overflow. Overflow requires a full queue. The consumer clears that ordinal and takes a record under the same lock. The `bounded` invariant checks that pending loss always has a queued record.
- One token wakes the single rebuild loop. A second write leaves the channel full. An invalidation can arrive between draining the channel and taking the batch.
- Each rebuild can reuse a stage or compute it again. Either path must publish the current batch's input revision, even when the browser needs no reload. The model treats a failed attempt with a published witness like a completed attempt.
- The check covers graceful queue shutdown while callbacks still accept work. It excludes scheduler fairness, timing, watcher delivery, path contents, rename pairs, retained exception payloads, cancellation, and consumer faults. It checks ordering and deadlocks, with no liveness assumption.

## Rebuild order

```mermaid
stateDiagram-v2
    [*] --> Initial
    Initial --> Waiting: complete_initial_build
    Waiting --> Drain: read_rebuild_wake
    Drain --> Drain: another wake
    Drain --> Begin: channel empty
    Begin --> Building: snapshot admitted revision
    Building --> Waiting: publish fresh witness after computation
    Building --> Waiting: publish fresh witness after cache hit
```

## Model actions

| Actions | Source correspondence |
| --- | --- |
| `enqueue`, `flush_async`, `stop` | [CreateWatcher](../../src/LithoSharp.Tool/DevServer.cs) sends callbacks to [WatchEventQueue](../../src/LithoSharp.Tool/WatchEventQueue.cs). Under `gate`, check for shutdown, append the record or barrier, record overflow, or stop admission. A rejected flush awaits the consumer. |
| `take_loss_and_next_item`, `invalidate_loss`, `invalidate_native` | `ConsumeAsync` clears the loss flag and takes the first item under `gate`. Outside the lock, `ReportLoss` and `Dispatch` reach [Invalidate](../../src/LithoSharp.Tool/WatchBuildProgress.cs). The model tracks accepted and dispatched native records separately from coalesced losses. |
| `wake_after_loss`, `wake_after_native` | In [RunPreviewAsync](../../src/LithoSharp.Tool/DevServer.Preview.cs), the callback writes to the capacity-one channel after invalidation. |
| `signal_fence`, `return_from_flush`, `complete_consumer`, `reject_flush` | `ConsumeAsync` signals an accepted barrier after reporting loss. An empty, stopped queue lets the consumer exit. A declined `FlushAsync` then throws. |
| `complete_initial_build`, `read_rebuild_wake`, `drain_rebuild_wake` | The preview publishes revision zero before accepting requests. `ReadAllAsync` and `TryRead` consume rebuild tokens. |
| `begin_build`, `complete_build(cached)` | `WatchBuildProgress.BeginBuild` snapshots the input revision. `RunPreviewAsync` increments the generation, calls [SiteBuild.RunAsync](../../src/LithoSharp/Publishing/SiteBuild.cs), and uses `Witness(batch, ...)` and `Complete` regardless of cache reuse. |
| `return_watch_barrier` | After a successful flush, `BarrierAsync` returns the latest witness when no build is active and the admitted and completed revisions match. |
| `done` | A terminal state requires all attempts, a stopped consumer, a settled barrier, and a rebuild loop caught up with no pending wake. Other deadlocks fail the check. |

## Properties and negative control

| Rule | Required observation |
| --- | --- |
| `barrier_covers_earlier_queue_loss` | The completed revision returned by a barrier covers every overflow recorded before admission. |
| `no_post_stop_loss` | No late producer changes the overflow count after the queue stops. |
| `drains_before_exit` | The consumer dispatches all accepted native records, reports the last loss and leaves no queued barrier. |
| `witness_matches_batch`, `watch_generation_never_regresses` | The witness equals the completed batch's input revision. That revision never decreases and each completed rebuild advances the generation. |

The `bug_cached_witness` model restores the initial witness on a cache hit. This branch is intentionally disabled in `fixed`. The shortest counterexample admits one native change during startup. After the initial build, the next build reuses cached output for revision 1 but publishes witness 0. Spock must reject this variant on `witness_matches_batch`.
