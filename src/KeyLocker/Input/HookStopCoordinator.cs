namespace KeyLocker.Input;

/// <summary>
/// Makes stopping fail-open and retryable. The first request disables blocking
/// and closes the managed input stream; every request may retry WM_QUIT.
/// </summary>
internal sealed class HookStopCoordinator
{
    private readonly Action _disableBlocking;
    private readonly Action _completeInput;
    private readonly Func<uint, bool> _postQuit;
    private int _requested;

    internal HookStopCoordinator(
        Action disableBlocking,
        Action completeInput,
        Func<uint, bool> postQuit)
    {
        _disableBlocking =
            disableBlocking ?? throw new ArgumentNullException(nameof(disableBlocking));
        _completeInput =
            completeInput ?? throw new ArgumentNullException(nameof(completeInput));
        _postQuit = postQuit ?? throw new ArgumentNullException(nameof(postQuit));
    }

    internal bool IsRequested => Volatile.Read(ref _requested) != 0;

    internal bool Request(uint hookThreadId)
    {
        if (Interlocked.Exchange(ref _requested, 1) == 0)
        {
            _disableBlocking();
            _completeInput();
        }

        return hookThreadId == 0 || _postQuit(hookThreadId);
    }
}
