namespace WenAudioBus.Platform;

/// <summary>
/// Keeps WEN to a single running instance.
/// </summary>
/// <remarks>
/// A second launch must not start a second session discovery, a second tray icon
/// or a second Core Audio controller. It simply asks the first instance to show
/// itself and then exits.
/// </remarks>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\WENAudioBus.SingleInstance";
    private const string ActivateEventName = @"Local\WENAudioBus.Activate";

    private Mutex? _mutex;
    private EventWaitHandle? _activate;
    private Thread? _waiter;
    private volatile bool _disposed;

    /// <summary>True when this process owns the instance.</summary>
    public bool IsPrimary { get; private set; }

    /// <summary>Raised on a background thread when another launch asked us to show.</summary>
    public event Action? Activated;

    public static SingleInstance Acquire()
    {
        var instance = new SingleInstance();

        instance._mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        instance.IsPrimary = createdNew;

        if (!createdNew)
        {
            return instance;
        }

        instance._activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        instance._waiter = new Thread(instance.WaitForActivation)
        {
            IsBackground = true,
            Name = "WEN single-instance listener",
        };
        instance._waiter.Start();

        return instance;
    }

    /// <summary>Asks the primary instance to show its panel. No-op for the primary.</summary>
    public void SignalPrimary()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(ActivateEventName);
            handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The primary instance is not ready yet; nothing useful to do.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void WaitForActivation()
    {
        var handle = _activate;
        if (handle is null)
        {
            return;
        }

        // Blocks until signalled, so a resident WEN consumes no wake-ups at all.
        while (!_disposed)
        {
            if (!handle.WaitOne())
            {
                return;
            }

            if (_disposed)
            {
                return;
            }

            Activated?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Wake the listener so the thread can observe the flag and exit.
        try
        {
            _activate?.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        _waiter?.Join(TimeSpan.FromSeconds(1));

        _activate?.Dispose();
        _activate = null;

        if (_mutex is not null)
        {
            try
            {
                if (IsPrimary)
                {
                    _mutex.ReleaseMutex();
                }
            }
            catch (ApplicationException)
            {
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
