namespace AegisDivina.Core.Process;

/// <summary>
/// Enforces single-instance execution per Windows user session using a named mutex and signals
/// the running primary instance via a named auto-reset event to restore its main window.
/// </summary>
public sealed class SingleInstanceChannel : IDisposable
{
    public const string DefaultMutexName = @"Local\AegisDivina_SingleInstance_Mutex_v1";
    public const string DefaultWakeEventName = @"Local\AegisDivina_SingleInstance_WakeEvent_v1";

    private readonly string _mutexName;
    private readonly string _wakeEventName;
    private readonly ManualResetEventSlim _stopSignal = new(false);

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private Thread? _listenerThread;
    private bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceChannel(string? mutexName = null, string? wakeEventName = null)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _wakeEventName = string.IsNullOrWhiteSpace(wakeEventName) ? DefaultWakeEventName : wakeEventName;
    }

    public bool TryAcquirePrimary()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var mutex = new Mutex(initiallyOwned: true, _mutexName, out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return false;
        }

        _mutex = mutex;
        _ownsMutex = true;
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _wakeEventName);
        return true;
    }

    public bool SignalExistingPrimary()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(_wakeEventName, out var ev))
            {
                using (ev)
                {
                    ev.Set();
                    return true;
                }
            }
        }
        catch
        {
            // Existing instance may be exiting or inaccessible; fail quietly.
        }

        return false;
    }

    public void StartListening(Action onActivate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(onActivate);

        if (_wakeEvent is null || _listenerThread is not null)
            return;

        _listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, _stopSignal.WaitHandle };
            while (!_stopSignal.IsSet)
            {
                int signaled;
                try
                {
                    signaled = WaitHandle.WaitAny(handles);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (signaled == 0)
                {
                    try
                    {
                        onActivate();
                    }
                    catch
                    {
                        // Never tear down the listener thread on a UI callback error.
                    }
                }
                else
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "AegisDivina.SingleInstanceListener"
        };

        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stopSignal.Set();

        if (_listenerThread is not null)
        {
            try { _listenerThread.Join(500); } catch { }
            _listenerThread = null;
        }

        try { _wakeEvent?.Dispose(); } catch { }
        _wakeEvent = null;

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                _ownsMutex = false;
            }
            try { _mutex.Dispose(); } catch { }
            _mutex = null;
        }

        _stopSignal.Dispose();
    }
}
