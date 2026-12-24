namespace WorkflowBoard;

internal sealed class SingleInstance : IDisposable
{
    const string MutexName = @"Local\WorkflowBoard.Desktop.SingleInstance";
    const string WakeName = @"Local\WorkflowBoard.Desktop.Wake";

    readonly Mutex _mutex;
    readonly EventWaitHandle _wake;
    readonly CancellationTokenSource _cts = new();
    readonly Thread _thread;
    bool _owned;

    SingleInstance(Mutex mutex, EventWaitHandle wake, Action onWake)
    {
        _mutex = mutex;
        _wake = wake;
        _owned = true;
        _thread = new Thread(() => Listen(onWake))
        {
            IsBackground = true,
            Name = "WorkflowBoard.Wake",
        };
        _thread.Start();
    }

    internal static bool TryAcquire(Action onWake, out SingleInstance? instance)
    {
        instance = null;
        var mutex = new Mutex(true, MutexName, out var created);
        if (!created)
        {
            mutex.Dispose();
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeName);
                wake.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // First instance is still starting; nothing else to do.
            }
            return false;
        }

        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
        instance = new SingleInstance(mutex, handle, onWake);
        return true;
    }

    void Listen(Action onWake)
    {
        var handles = new WaitHandle[] { _wake, _cts.Token.WaitHandle };
        while (!_cts.IsCancellationRequested)
        {
            var signaled = WaitHandle.WaitAny(handles);
            if (signaled != 0) break;
            try { onWake(); }
            catch { /* UI wake must never crash the listener */ }
        }
    }

    public void Dispose()
    {
        if (!_owned) return;
        _owned = false;
        _cts.Cancel();
        try { _wake.Set(); } catch { /* ignore */ }
        try { _thread.Join(500); } catch { /* ignore */ }
        _wake.Dispose();
        try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        _mutex.Dispose();
        _cts.Dispose();
    }
}
