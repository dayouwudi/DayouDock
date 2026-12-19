using DayouDock.Native;

namespace DayouDock.Dock;

/// <summary>
/// Drives animation frames in step with the compositor. A parked pump costs nothing: its thread sleeps
/// on an event with no timeout, so an idle dock has no wake-ups at all. While an animation runs the
/// thread waits for the next vertical blank, posts one frame request, and waits for the UI thread to
/// finish it. The compositor sets the pace, so motion is smooth without any timer resolution changes.
/// </summary>
internal sealed class FramePump : IDisposable
{
    private readonly nint _hwnd;
    private readonly ManualResetEventSlim _frameDone = new(false);
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;

    public FramePump(nint hwnd) => _hwnd = hwnd;

    /// <summary>Asks for a frame unless one is already on its way. Cheap enough to call on every mouse move.</summary>
    public void RequestFrame()
    {
        if (_disposed || _running) return;
        lock (_gate)
        {
            if (_running || _disposed) return;
            _running = true;
            if (_thread is null)
            {
                _thread = new Thread(Pump) { IsBackground = true, Name = "DayouDock.vsync" };
                _thread.Start();
            }
        }
        _wake.Set();
    }

    /// <summary>Called by the UI thread when a frame is done. <paramref name="more"/> false parks the pump.</summary>
    public void FrameHandled(bool more)
    {
        if (!more) _running = false;
        _frameDone.Set();
    }

    private void Pump()
    {
        while (!_disposed)
        {
            // A parked pump sleeps here with no timeout at all: an idle dock has zero wake-ups.
            if (!_wake.Wait(Timeout.Infinite) || _disposed) break;
            _wake.Reset();
            while (_running && !_disposed)
            {
                Win32.WaitVSync();
                _frameDone.Reset();
                Win32.PostMessageW(_hwnd, WM_APP.Frame, 0, 0);
                if (!_frameDone.Wait(1000)) { _running = false; break; }   // window gone or stuck: never spin
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        _wake.Set();
    }
}
