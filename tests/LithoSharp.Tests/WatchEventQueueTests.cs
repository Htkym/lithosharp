using System.Collections.Concurrent;
using LithoSharp.Tool;

namespace LithoSharp.Tests;

[NotInParallel]
public sealed class WatchEventQueueTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private sealed record Change(string Path, WatcherChangeTypes Kind, Exception? Error);

    private static void WaitForRelease(ManualResetEventSlim release)
    {
        if (!release.Wait(Timeout))
            throw new TimeoutException("Owned test consumer gate was not released.");
    }

    [Test]
    public async Task SlowConsumerKeepsAcceptedSourceProjectChangesInOrderAndRenameTogetherInOneRemainingSlot()
    {
        using var workspace = new TemporaryWorkspace();
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseRename = new ManualResetEventSlim();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renameEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = new ConcurrentQueue<Change>();
        var first = Path.Combine(workspace.Root, "First.cs");
        var renamed = Path.Combine(workspace.Root, "Renamed.cs");
        var old = Path.Combine(workspace.Root, "Old.cs");
        var after = Path.Combine(workspace.Root, "Site.csproj");
        var content = Path.Combine(workspace.Root, "intro.md");
        var failed = 0;
        var queue = new WatchEventQueue(workspace.Root, (path, kind, error) =>
        {
            changes.Enqueue(new(path, kind, error));
            if (path == first)
            {
                firstEntered.TrySetResult();
                WaitForRelease(releaseFirst);
            }
            if (path == renamed)
            {
                renameEntered.TrySetResult();
                WaitForRelease(releaseRename);
            }
        }, () => Interlocked.Increment(ref failed));
        Task? producer = null;
        try
        {
            producer = Task.Run(() => queue.Enqueue(first, WatcherChangeTypes.Changed));
            await firstEntered.Task.WaitAsync(Timeout);
            await producer.WaitAsync(Timeout); // The producer returns while its consumer is still held.
            var pending = Enumerable.Range(0, WatchEventQueue.Capacity - 1)
                .Select(i => Path.Combine(workspace.Root, $"edit-{i:D3}." + (i % 2 == 0 ? "cs" : "csproj"))).ToArray();
            producer = Task.Run(() =>
            {
                foreach (var path in pending)
                    queue.Enqueue(path, WatcherChangeTypes.Changed);
                queue.Enqueue(renamed, WatcherChangeTypes.Renamed, old);
            });
            await producer.WaitAsync(Timeout);
            releaseFirst.Set();
            await renameEntered.Task.WaitAsync(Timeout);
            // A real new input arrives while the new half of a rename is being processed.
            // It cannot appear between the new and old invalidations.
            producer = Task.Run(() =>
            {
                queue.Enqueue(after, WatcherChangeTypes.Changed);
                queue.Enqueue(content, WatcherChangeTypes.Changed);
            });
            await producer.WaitAsync(Timeout);
            var completing = queue.CompleteAsync().AsTask();
            queue.Enqueue(Path.Combine(workspace.Root, "LateFactory.cs"), WatcherChangeTypes.Changed);
            releaseRename.Set();
            await completing.WaitAsync(Timeout);
            var expected = new[] { (first, WatcherChangeTypes.Changed) }
                .Concat(pending.Select(path => (path, WatcherChangeTypes.Changed)))
                .Concat(new[] { (renamed, WatcherChangeTypes.Renamed), (old, WatcherChangeTypes.Renamed),
                    (after, WatcherChangeTypes.Changed), (content, WatcherChangeTypes.Changed) });
            await Assert.That(changes.Select(change => (change.Path, change.Kind)).SequenceEqual(expected)).IsTrue();
            await Assert.That(changes.All(change => change.Error is null)).IsTrue();
            await Assert.That(failed).IsEqualTo(0);
        }
        finally
        {
            releaseFirst.Set();
            releaseRename.Set();
            try
            {
                if (producer is not null)
                    await producer.WaitAsync(Timeout);
            }
            finally
            {
                await queue.DisposeAsync().AsTask().WaitAsync(Timeout);
            }
        }
    }

    [Test]
    public async Task OverflowAtCapacityReportsLossBeforeConcurrentBarriersComplete()
    {
        using var workspace = new TemporaryWorkspace();
        using var release = new ManualResetEventSlim();
        using var releaseLoss = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lossEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = new ConcurrentQueue<Change>();
        var first = Path.Combine(workspace.Root, "First.cs");
        var nativeError = new InternalBufferOverflowException("Native watcher buffer overflow.");
        var laterNativeError = new IOException("A later native error must not erase the retained one.");
        var failed = 0;
        var queue = new WatchEventQueue(workspace.Root, (path, kind, error) =>
        {
            changes.Enqueue(new(path, kind, error));
            if (path == first)
            {
                entered.TrySetResult();
                WaitForRelease(release);
            }
            if (path == workspace.Root && kind == WatcherChangeTypes.All
                && error is IOException { Message: "File watching event queue lost changes." })
            {
                lossEntered.TrySetResult();
                WaitForRelease(releaseLoss);
            }
        }, () => Interlocked.Increment(ref failed));
        Task? producer = null;
        try
        {
            producer = Task.Run(() => queue.Enqueue(first, WatcherChangeTypes.Changed));
            await entered.Task.WaitAsync(Timeout);
            await producer.WaitAsync(Timeout);
            var accepted = Enumerable.Range(0, WatchEventQueue.Capacity)
                .Select(i => Path.Combine(workspace.Root, $"pending-{i:D3}.cs")).ToArray();
            foreach (var path in accepted[..^1])
                queue.Enqueue(path, WatcherChangeTypes.Changed);
            var firstBarrier = queue.FlushAsync(default);
            producer = Task.Run(() =>
            {
                queue.Enqueue(accepted[^1], WatcherChangeTypes.Changed);
                queue.Enqueue(Path.Combine(workspace.Root, "Site.csproj"), WatcherChangeTypes.Changed);
                queue.Enqueue(workspace.Root, WatcherChangeTypes.All, error: nativeError);
                queue.Enqueue(workspace.Root, WatcherChangeTypes.All, error: laterNativeError);
            });
            await producer.WaitAsync(Timeout);

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var enqueues = Enumerable.Range(0, 32).Select(async i =>
            {
                await start.Task;
                queue.Enqueue(Path.Combine(workspace.Root, $"overflow-{i:D3}.cs"), WatcherChangeTypes.Changed);
            }).ToArray();
            var flushes = Enumerable.Range(0, 32).Select(async _ =>
            {
                await start.Task;
                return queue.FlushAsync(default);
            }).ToArray();
            start.SetResult();
            producer = Task.WhenAll(enqueues);
            await producer.WaitAsync(Timeout);
            var barriers = (await Task.WhenAll(flushes).WaitAsync(Timeout)).Append(firstBarrier).ToArray();
            await Assert.That(changes.Count).IsEqualTo(1);
            release.Set();
            await lossEntered.Task.WaitAsync(Timeout);
            await Assert.That(barriers.All(barrier => !barrier.IsCompleted)).IsTrue();
            releaseLoss.Set();
            await Task.WhenAll(barriers).WaitAsync(Timeout);
            await queue.CompleteAsync().AsTask().WaitAsync(Timeout);
            var observed = changes.ToArray();
            await Assert.That(observed.Where(change => change.Error is null).Select(change => change.Path)
                .SequenceEqual(new[] { first }.Concat(accepted))).IsTrue();
            await Assert.That(observed.Any(change => change.Path == workspace.Root && change.Kind == WatcherChangeTypes.All
                && ReferenceEquals(change.Error, nativeError))).IsTrue();
            await Assert.That(observed.Any(change => change.Path == workspace.Root && change.Kind == WatcherChangeTypes.All
                && change.Error is IOException { Message: "File watching event queue lost changes." })).IsTrue();
            await Assert.That(failed).IsEqualTo(0);
        }
        finally
        {
            release.Set();
            releaseLoss.Set();
            try
            {
                if (producer is not null)
                    await producer.WaitAsync(Timeout);
            }
            finally
            {
                await queue.DisposeAsync().AsTask().WaitAsync(Timeout);
            }
        }
    }

    [Test]
    public async Task SustainedOverflowMakesProgressThroughAdmittedChangesAndBarrier()
    {
        using var workspace = new TemporaryWorkspace();
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseBarrierLoss = new ManualResetEventSlim();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrierLossEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new ConcurrentQueue<string>();
        var first = Path.Combine(workspace.Root, "First.cs");
        var dropped = Path.Combine(workspace.Root, "Dropped.cs");
        var accepted = Enumerable.Range(0, WatchEventQueue.Capacity)
            .Select(i => Path.Combine(workspace.Root, $"pending-{i:D3}.cs")).ToArray();
        var refills = Enumerable.Range(0, 3)
            .Select(i => Path.Combine(workspace.Root, $"refill-{i}.cs")).ToArray();
        var losses = 0;
        WatchEventQueue? queue = null;
        queue = new WatchEventQueue(workspace.Root, (path, kind, error) =>
        {
            observed.Enqueue(path);
            if (path == first)
            {
                firstEntered.TrySetResult();
                WaitForRelease(releaseFirst);
            }
            if (kind == WatcherChangeTypes.All && error is IOException { Message: "File watching event queue lost changes." }
                && ++losses <= refills.Length)
            {
                queue!.Enqueue(refills[losses - 1], WatcherChangeTypes.Changed);
                queue.Enqueue(dropped, WatcherChangeTypes.Changed);
                if (losses == refills.Length)
                {
                    barrierLossEntered.TrySetResult();
                    WaitForRelease(releaseBarrierLoss);
                }
            }
        }, () => { });
        try
        {
            queue.Enqueue(first, WatcherChangeTypes.Changed);
            await firstEntered.Task.WaitAsync(Timeout);
            queue.Enqueue(accepted[0], WatcherChangeTypes.Changed);
            queue.Enqueue(accepted[1], WatcherChangeTypes.Changed);
            var barrier = queue.FlushAsync(default);
            foreach (var path in accepted[2..])
                queue.Enqueue(path, WatcherChangeTypes.Changed);
            queue.Enqueue(dropped, WatcherChangeTypes.Changed);
            releaseFirst.Set();

            await barrierLossEntered.Task.WaitAsync(Timeout);
            var beforeBarrier = observed.ToArray();
            await Assert.That(beforeBarrier[2]).IsEqualTo(accepted[0]);
            await Assert.That(beforeBarrier[4]).IsEqualTo(accepted[1]);
            await Assert.That(barrier.IsCompleted).IsFalse();
            releaseBarrierLoss.Set();

            await barrier.WaitAsync(Timeout);
            await queue.CompleteAsync().AsTask().WaitAsync(Timeout);
            await Assert.That(observed.Where(path => path != workspace.Root)
                .SequenceEqual(new[] { first }.Concat(accepted).Concat(refills[..^1]))).IsTrue();
        }
        finally
        {
            releaseFirst.Set();
            releaseBarrierLoss.Set();
            await queue.DisposeAsync().AsTask().WaitAsync(Timeout);
        }
    }

    [Test]
    public async Task ConcurrentStopDrainsAdmittedChangesAndLossAndRejectsLaterBarriers()
    {
        using var workspace = new TemporaryWorkspace();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = new ConcurrentQueue<Change>();
        var first = Path.Combine(workspace.Root, "First.cs");
        var queue = new WatchEventQueue(workspace.Root, (path, kind, error) =>
        {
            changes.Enqueue(new(path, kind, error));
            if (path == first)
            {
                entered.TrySetResult();
                WaitForRelease(release);
            }
        }, () => { });
        try
        {
            queue.Enqueue(first, WatcherChangeTypes.Changed);
            await entered.Task.WaitAsync(Timeout);
            var accepted = Enumerable.Range(0, WatchEventQueue.Capacity)
                .Select(i => Path.Combine(workspace.Root, $"pending-{i:D3}.cs")).ToArray();
            foreach (var path in accepted)
                queue.Enqueue(path, WatcherChangeTypes.Changed);
            queue.Enqueue(Path.Combine(workspace.Root, "Lost.cs"), WatcherChangeTypes.Changed);

            var canceledBarrier = queue.FlushAsync(cancellation.Token);
            cancellation.Cancel();
            await Assert.That(() => canceledBarrier.WaitAsync(Timeout)).Throws<OperationCanceledException>();
            var admittedBarrier = queue.FlushAsync(default);

            var producers = Enumerable.Range(0, 32).Select(async i =>
            {
                await start.Task;
                queue.Enqueue(Path.Combine(workspace.Root, $"racing-{i:D3}.cs"), WatcherChangeTypes.Changed);
            }).ToArray();
            var stop = Task.Run(async () =>
            {
                await start.Task;
                queue.Stop();
            });
            start.SetResult();
            await Task.WhenAll(producers.Append(stop)).WaitAsync(Timeout);
            queue.Enqueue(Path.Combine(workspace.Root, "Late.cs"), WatcherChangeTypes.Changed);
            var rejectedBarrier = queue.FlushAsync(default);
            var completing = queue.CompleteAsync().AsTask();
            await Assert.That(completing.IsCompleted).IsFalse();
            release.Set();

            await admittedBarrier.WaitAsync(Timeout);
            await completing.WaitAsync(Timeout);
            await Assert.That(() => rejectedBarrier.WaitAsync(Timeout)).Throws<IOException>()
                .WithMessage("Watch input consumer ended before the barrier.");
            await Assert.That(changes.Where(change => change.Error is null).Select(change => change.Path)
                .SequenceEqual(new[] { first }.Concat(accepted))).IsTrue();
            await Assert.That(changes.Count(change => change.Path == workspace.Root && change.Kind == WatcherChangeTypes.All
                && change.Error is IOException { Message: "File watching event queue lost changes." })).IsEqualTo(1);
        }
        finally
        {
            release.Set();
            await queue.DisposeAsync().AsTask().WaitAsync(Timeout);
        }
    }

    [Test]
    public async Task BrokenConsumerSignalsFailureAndExposesItsTerminalFaultThroughCompletionAndDisposal()
    {
        using var workspace = new TemporaryWorkspace();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Build invalidation consumer failed.");
        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = 0;
        var delivered = 0;
        var queue = new WatchEventQueue(workspace.Root, (_, _, _) =>
        {
            Interlocked.Increment(ref delivered);
            entered.TrySetResult();
            WaitForRelease(release);
            throw failure;
        }, () =>
        {
            Interlocked.Increment(ref failed);
            signalled.TrySetResult();
        });
        try
        {
            queue.Enqueue(Path.Combine(workspace.Root, "Factory.cs"), WatcherChangeTypes.Changed);
            await entered.Task.WaitAsync(Timeout);
            var pending = queue.FlushAsync(default);
            release.Set();
            await signalled.Task.WaitAsync(Timeout);
            await Assert.That(() => pending.WaitAsync(Timeout)).Throws<InvalidOperationException>()
                .WithMessage(failure.Message);
            Exception? observed = null;
            try
            {
                await queue.Completion.WaitAsync(Timeout);
            }
            catch (Exception error)
            {
                observed = error;
            }
            await Assert.That(ReferenceEquals(observed, failure)).IsTrue();
            queue.Stop();
            await Assert.That(() => queue.FlushAsync(default).WaitAsync(Timeout)).Throws<InvalidOperationException>()
                .WithMessage(failure.Message);
            queue.Enqueue(Path.Combine(workspace.Root, "Site.csproj"), WatcherChangeTypes.Changed);
            await Assert.That(delivered).IsEqualTo(1);
            await Assert.That(failed).IsEqualTo(1);
            observed = null;
            try
            {
                await queue.CompleteAsync().AsTask().WaitAsync(Timeout);
            }
            catch (Exception error)
            {
                observed = error;
            }
            await Assert.That(ReferenceEquals(observed, failure)).IsTrue();
        }
        finally
        {
            release.Set();
            try
            {
                await queue.DisposeAsync().AsTask().WaitAsync(Timeout);
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { }
        }
    }
}
