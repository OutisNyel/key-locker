using System.Windows.Threading;

namespace KeyLocker.Services;

internal sealed class ForegroundWindowTracker : IDisposable
{
    private readonly Func<nint> _getForegroundWindow;
    private readonly Func<nint, uint> _getWindowProcessId;
    private readonly uint _currentProcessId;
    private readonly DispatcherTimer _timer;

    internal ForegroundWindowTracker(
        nint initialWindow,
        Func<nint> getForegroundWindow,
        Func<nint, uint> getWindowProcessId)
    {
        LastExternalWindow = initialWindow;
        _getForegroundWindow = getForegroundWindow;
        _getWindowProcessId = getWindowProcessId;
        _currentProcessId = (uint)Environment.ProcessId;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _timer.Tick += OnTick;
    }

    internal nint LastExternalWindow { get; private set; }

    internal void Start() => _timer.Start();

    internal void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        nint window = _getForegroundWindow();
        if (window == 0)
        {
            return;
        }

        uint processId = _getWindowProcessId(window);
        if (processId != 0 && processId != _currentProcessId)
        {
            LastExternalWindow = window;
        }
    }
}
