----------------------------- MODULE WatchLossFence -----------------------------
EXTENDS Naturals, Sequences, FiniteSets

CONSTANTS NativeCapacity, NativeAttempts

VARIABLES queue, reader, fence, wake, progress, rebuild
vars == <<queue, reader, fence, wake, progress, rebuild>>

NativeCount == Cardinality({i \in 1..Len(queue.events) : queue.events[i] = "native"})

ReadyReader(reportedLoss) ==
    [phase |-> "take", item |-> "none", capturedLoss |-> 0, reportedLoss |-> reportedLoss]

IdleRebuild(phase) == [phase |-> phase, revision |-> 0, loss |-> 0]

Init ==
    /\ queue = [events |-> <<>>, attempts |-> 0, overflows |-> 0,
                pendingLoss |-> 0, stopped |-> FALSE, lossAtStop |-> 0]
    /\ reader = ReadyReader(0)
    /\ fence = [phase |-> "new", earlierLoss |-> 0, returnedLoss |-> 0]
    /\ wake = FALSE
    /\ progress = [admitted |-> 0, completed |-> 0, admittedLoss |-> 0, completedLoss |-> 0]
    /\ rebuild = IdleRebuild("initial")

Enqueue ==
    /\ queue.attempts < NativeAttempts
    /\ queue' =
         IF queue.stopped
         THEN [queue EXCEPT !.attempts = @ + 1]
         ELSE IF NativeCount < NativeCapacity
         THEN [queue EXCEPT !.attempts = @ + 1, !.events = Append(@, "native")]
         ELSE [queue EXCEPT !.attempts = @ + 1, !.overflows = @ + 1,
                            !.pendingLoss = queue.overflows + 1]
    /\ UNCHANGED <<reader, fence, wake, progress, rebuild>>

FlushAsync ==
    /\ fence.phase = "new"
    /\ rebuild.phase # "initial"
    /\ IF queue.stopped
       THEN /\ queue' = queue
            /\ fence' = [fence EXCEPT !.phase = "awaitConsumer"]
       ELSE /\ queue' = [queue EXCEPT !.events = Append(@, "fence")]
            /\ fence' = [fence EXCEPT !.phase = "queued", !.earlierLoss = queue.overflows]
    /\ UNCHANGED <<reader, wake, progress, rebuild>>

TakeLossAndNextItem ==
    /\ reader.phase = "take"
    /\ (queue.events # <<>> \/ queue.pendingLoss > 0)
    /\ reader' = [reader EXCEPT !.phase = IF queue.pendingLoss > 0 THEN "reportLoss" ELSE "dispatch",
                                !.item = IF queue.events = <<>> THEN "none" ELSE Head(queue.events),
                                !.capturedLoss = queue.pendingLoss]
    /\ queue' = [queue EXCEPT !.pendingLoss = 0, !.events = IF @ = <<>> THEN @ ELSE Tail(@)]
    /\ UNCHANGED <<fence, wake, progress, rebuild>>

InvalidateLoss ==
    /\ reader.phase = "reportLoss"
    /\ reader' = [reader EXCEPT !.phase = "wakeAfterLoss"]
    /\ progress' = [progress EXCEPT !.admitted = @ + 1, !.admittedLoss = reader.capturedLoss]
    /\ UNCHANGED <<queue, fence, wake, rebuild>>

WakeAfterLoss ==
    /\ reader.phase = "wakeAfterLoss"
    /\ wake' = TRUE
    /\ reader' = IF reader.item = "none"
                 THEN ReadyReader(reader.capturedLoss)
                 ELSE [reader EXCEPT !.phase = "dispatch", !.reportedLoss = reader.capturedLoss,
                                     !.capturedLoss = 0]
    /\ UNCHANGED <<queue, fence, progress, rebuild>>

InvalidateNative ==
    /\ reader.phase = "dispatch"
    /\ reader.item = "native"
    /\ reader' = [reader EXCEPT !.phase = "wakeAfterNative"]
    /\ progress' = [progress EXCEPT !.admitted = @ + 1]
    /\ UNCHANGED <<queue, fence, wake, rebuild>>

WakeAfterNative ==
    /\ reader.phase = "wakeAfterNative"
    /\ wake' = TRUE
    /\ reader' = ReadyReader(reader.reportedLoss)
    /\ UNCHANGED <<queue, fence, progress, rebuild>>

SignalFence ==
    /\ reader.phase = "dispatch"
    /\ reader.item = "fence"
    /\ reader' = ReadyReader(reader.reportedLoss)
    /\ fence' = [fence EXCEPT !.phase = "signaled"]
    /\ UNCHANGED <<queue, wake, progress, rebuild>>

ReturnFromFlush ==
    /\ fence.phase = "signaled"
    /\ fence' = [fence EXCEPT !.phase = "flushed"]
    /\ UNCHANGED <<queue, reader, wake, progress, rebuild>>

Stop ==
    /\ ~queue.stopped
    /\ queue' = [queue EXCEPT !.stopped = TRUE, !.lossAtStop = queue.overflows]
    /\ UNCHANGED <<reader, fence, wake, progress, rebuild>>

CompleteConsumer ==
    /\ queue.stopped
    /\ queue.pendingLoss = 0
    /\ queue.events = <<>>
    /\ reader.phase = "take"
    /\ reader' = [reader EXCEPT !.phase = "completed"]
    /\ UNCHANGED <<queue, fence, wake, progress, rebuild>>

RejectFlush ==
    /\ fence.phase = "awaitConsumer"
    /\ reader.phase = "completed"
    /\ fence' = [fence EXCEPT !.phase = "rejected"]
    /\ UNCHANGED <<queue, reader, wake, progress, rebuild>>

CompleteInitialBuild ==
    /\ rebuild.phase = "initial"
    /\ rebuild' = IdleRebuild("waiting")
    /\ UNCHANGED <<queue, reader, fence, wake, progress>>

ReadRebuildWake ==
    /\ rebuild.phase = "waiting"
    /\ wake
    /\ wake' = FALSE
    /\ rebuild' = IdleRebuild("debounce")
    /\ UNCHANGED <<queue, reader, fence, progress>>

DebounceElapsed ==
    /\ rebuild.phase = "debounce"
    /\ rebuild' = IdleRebuild("drain")
    /\ UNCHANGED <<queue, reader, fence, wake, progress>>

DrainRebuildWake ==
    /\ rebuild.phase = "drain"
    /\ wake' = FALSE
    /\ rebuild' = IF wake THEN rebuild ELSE IdleRebuild("begin")
    /\ UNCHANGED <<queue, reader, fence, progress>>

BeginBuild ==
    /\ rebuild.phase = "begin"
    /\ rebuild' = [phase |-> "building", revision |-> progress.admitted, loss |-> progress.admittedLoss]
    /\ UNCHANGED <<queue, reader, fence, wake, progress>>

CompleteBuild ==
    /\ rebuild.phase = "building"
    /\ rebuild' = IdleRebuild("waiting")
    /\ progress' = [progress EXCEPT !.completed = rebuild.revision, !.completedLoss = rebuild.loss]
    /\ UNCHANGED <<queue, reader, fence, wake>>

ReturnWatchBarrier ==
    /\ fence.phase = "flushed"
    /\ rebuild.phase \notin {"initial", "building"}
    /\ progress.completed = progress.admitted
    /\ fence' = [fence EXCEPT !.phase = "returned", !.returnedLoss = progress.completedLoss]
    /\ UNCHANGED <<queue, reader, wake, progress, rebuild>>

Done ==
    /\ queue.attempts = NativeAttempts
    /\ reader.phase = "completed"
    /\ fence.phase \in {"returned", "rejected"}
    /\ rebuild.phase = "waiting"
    /\ ~wake
    /\ progress.completed = progress.admitted
    /\ UNCHANGED vars

Next ==
    \/ Enqueue
    \/ FlushAsync
    \/ TakeLossAndNextItem
    \/ InvalidateLoss
    \/ WakeAfterLoss
    \/ InvalidateNative
    \/ WakeAfterNative
    \/ SignalFence
    \/ ReturnFromFlush
    \/ Stop
    \/ CompleteConsumer
    \/ RejectFlush
    \/ CompleteInitialBuild
    \/ ReadRebuildWake
    \/ DebounceElapsed
    \/ DrainRebuildWake
    \/ BeginBuild
    \/ CompleteBuild
    \/ ReturnWatchBarrier
    \/ Done

BarrierCoversEarlierQueueLoss ==
    fence.phase = "returned" => fence.returnedLoss >= fence.earlierLoss

NoPostStopUnreportedLoss ==
    /\ queue.stopped => queue.overflows = queue.lossAtStop
    /\ reader.phase = "completed" =>
        /\ queue.stopped
        /\ queue.pendingLoss = 0
        /\ queue.events = <<>>
        /\ fence.phase # "queued"
        /\ reader.reportedLoss = queue.lossAtStop

TypeOK ==
    LET Revisions == 0..NativeAttempts
    IN /\ queue \in [events : Seq({"native", "fence"}), attempts : Revisions,
                     overflows : Revisions, pendingLoss : Revisions,
                     stopped : BOOLEAN, lossAtStop : Revisions]
       /\ Len(queue.events) <= NativeCapacity + 1
       /\ NativeCount <= NativeCapacity
       /\ reader \in [phase : {"take", "reportLoss", "wakeAfterLoss", "dispatch", "wakeAfterNative", "completed"},
                      item : {"none", "native", "fence"}, capturedLoss : Revisions, reportedLoss : Revisions]
       /\ fence \in [phase : {"new", "queued", "signaled", "flushed", "returned", "awaitConsumer", "rejected"},
                     earlierLoss : Revisions, returnedLoss : Revisions]
       /\ wake \in BOOLEAN
       /\ progress \in [admitted : Revisions, completed : Revisions, admittedLoss : Revisions, completedLoss : Revisions]
       /\ rebuild \in [phase : {"initial", "waiting", "debounce", "drain", "begin", "building"},
                       revision : Revisions, loss : Revisions]
=============================================================================
