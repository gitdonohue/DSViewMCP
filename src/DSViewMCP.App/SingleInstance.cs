using System.Threading;

namespace DSViewMCP.App;

internal static class SingleInstance
{
    private const string MutexName = @"Local\DSViewMCP.Instance";
    private const string ShowEventName = @"Local\DSViewMCP.ShowWindow";

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;
    private static RegisteredWaitHandle? _registeredWait;

    public static bool TryAcquire(bool background)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        _showEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ShowEventName);

        if (createdNew)
        {
            return true;
        }

        if (!background)
        {
            // The app is already running in the tray; ask it to come forward.
            _showEvent.Set();
        }

        _mutex.Dispose();
        _mutex = null;
        _showEvent.Dispose();
        _showEvent = null;
        return false;
    }

    public static void ListenForShowRequest(Action show)
    {
        if (_showEvent is null)
        {
            return;
        }

        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            (_, _) => show(),
            state: null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public static void Release()
    {
        _registeredWait?.Unregister(null);
        _registeredWait = null;
        try
        {
            _showEvent?.Dispose();
        }
        catch
        {
            // Already disposed.
        }

        _showEvent = null;
        try
        {
            _mutex?.ReleaseMutex();
        }
        catch
        {
            // The mutex may belong to another instance or already be released.
        }

        _mutex?.Dispose();
        _mutex = null;
    }
}
