namespace LithoSharp.Tool;

// Native watch callbacks must not wait for directory probes, diagnostic files
// or console writes before the next native read can be armed.
internal sealed class WatchEventQueue : IAsyncDisposable
{
    internal const int Capacity = 256;
    private readonly Lock gate = new();
    private readonly LinkedList<WatchEvent> events = new();
    private readonly string root;
    private readonly Action<string, WatcherChangeTypes, Exception?> changed;
    private readonly Task consumer;
    private TaskCompletionSource? wake;
    private int queuedNativeEvents;
    private bool lost;
    private Exception? lostError;
    private bool stopped;

    internal WatchEventQueue(string root, Action<string, WatcherChangeTypes, Exception?> changed, Action failed)
    {
        this.root = root;
        this.changed = changed;
        consumer = Task.Run(() => ConsumeAsync(failed));
    }

    private async Task ConsumeAsync(Action failed)
    {
        try
        {
            while (true)
            {
                WatchEvent item = default;
                Task? wait = null;
                var reportLoss = false;
                Exception? error = null;
                lock (gate)
                {
                    if (lost)
                    {
                        reportLoss = true;
                        lost = false;
                        error = lostError;
                        lostError = null;
                    }

                    if (events.First is { } next)
                    {
                        item = next.Value;
                        events.RemoveFirst();
                        if (item.Barrier is null)
                            queuedNativeEvents--;
                    }
                    else if (!reportLoss)
                    {
                        if (stopped)
                            return;
                        wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        wait = wake.Task;
                    }
                }

                if (reportLoss)
                    ReportLoss(error);
                if (wait is not null)
                    await wait.ConfigureAwait(false);
                else if (item.Barrier is { } barrier)
                    barrier.TrySetResult();
                else if (item.Path is { } path)
                {
                    Dispatch(path, item.Kind, item.Error);
                    if (item.OldPath is not null)
                        Dispatch(item.OldPath, WatcherChangeTypes.Renamed, null);
                }
            }
        }
        catch
        {
            lock (gate)
            {
                stopped = true;
                events.Clear();
                queuedNativeEvents = 0;
                lost = false;
                lostError = null;
            }
            failed();
            throw;
        }
    }

    internal Task Completion => consumer;

    internal async Task FlushAsync(CancellationToken token)
    {
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LinkedListNode<WatchEvent>? pending = null;
        TaskCompletionSource? signal = null;
        lock (gate)
        {
            if (!stopped && !consumer.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                pending = events.AddLast(new WatchEvent(null, null, default, null, barrier));
                signal = TakeWake();
            }
        }
        signal?.TrySetResult();

        if (pending is null)
        {
            await consumer.WaitAsync(token).ConfigureAwait(false);
        }
        else
        {
            Task finished;
            try
            {
                finished = await Task.WhenAny(barrier.Task, consumer).WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (gate)
                {
                    if (pending.List is not null)
                        events.Remove(pending);
                }
                barrier.TrySetCanceled(token);
                throw;
            }
            await finished.ConfigureAwait(false);
            if (barrier.Task.IsCompletedSuccessfully)
                return;
        }

        throw new IOException("Watch input consumer ended before the barrier.");
    }

    internal void Enqueue(string path, WatcherChangeTypes kind, string? oldPath = null, Exception? error = null)
    {
        TaskCompletionSource? signal;
        lock (gate)
        {
            if (stopped)
                return;
            if (queuedNativeEvents < Capacity)
            {
                events.AddLast(new WatchEvent(path, oldPath, kind, error));
                queuedNativeEvents++;
            }
            else
            {
                lost = true;
                lostError ??= error;
            }
            signal = TakeWake();
        }
        signal?.TrySetResult();
    }

    private void ReportLoss(Exception? error)
    {
        if (error is not null)
            Dispatch(root, WatcherChangeTypes.All, error);
        // Distinct from native InternalBufferOverflowException in the sidecar.
        Dispatch(root, WatcherChangeTypes.All, new IOException("File watching event queue lost changes."));
    }

    private void Dispatch(string path, WatcherChangeTypes kind, Exception? error)
    {
        // Invalidation and the rebuild wake precede diagnostic console I/O.
        changed(path, kind, error);
        if (error is not null)
            Console.Error.WriteLine($"File watching lost changes: {error.Message} Rebuilding the site.");
    }

    internal void Stop()
    {
        // Reject late producers, then drain admitted records. The serve owner
        // cancels rebuilds/closes its wake channel before awaiting this lifetime.
        TaskCompletionSource? signal;
        lock (gate)
        {
            stopped = true;
            signal = TakeWake();
        }
        signal?.TrySetResult();
    }

    private TaskCompletionSource? TakeWake()
    {
        var signal = wake;
        wake = null;
        return signal;
    }

    internal ValueTask CompleteAsync()
    {
        Stop();
        return new(consumer);
    }

    public ValueTask DisposeAsync() => CompleteAsync();

    private readonly record struct WatchEvent(string? Path, string? OldPath, WatcherChangeTypes Kind, Exception? Error,
        TaskCompletionSource? Barrier = null);
}
