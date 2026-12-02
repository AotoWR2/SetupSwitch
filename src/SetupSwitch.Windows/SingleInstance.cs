namespace SetupSwitch.Windows;

/// <summary>Acquire and dispose on the same thread. Signals only request opening the window.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle open;
    private RegisteredWaitHandle? listener;
    private readonly object sync = new();
    private bool disposed;
    public bool IsPrimary { get; }

    public SingleInstance(string name = "SetupSwitch.v1")
    {
        var options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
        open = new(false, EventResetMode.AutoReset, name + ".Open", options);
        try
        {
            mutex = new(false, name + ".Instance", options);
            try { IsPrimary = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { IsPrimary = true; }
            catch { mutex.Dispose(); throw; }
        }
        catch { open.Dispose(); throw; }
    }

    public void NotifyExisting(bool startupLaunch)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsPrimary && !startupLaunch) open.Set();
    }

    // The callback must marshal to the UI dispatcher; it never activates a profile.
    public void Listen(Action requestOpen)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsPrimary || listener is not null) throw new InvalidOperationException("Only one primary listener is allowed.");
        listener = ThreadPool.RegisterWaitForSingleObject(open, (_, _) =>
        {
            lock (sync) { if (!disposed) requestOpen(); }
        }, null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            listener?.Unregister(null);
            open.Dispose();
            if (IsPrimary) mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
