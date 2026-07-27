using System.ComponentModel;
using System.Runtime.InteropServices;
using KeyLocker.Interop;

namespace KeyLocker.Input;

internal sealed class HookSessionFaultedEventArgs(Exception exception) : EventArgs
{
    internal Exception Exception { get; } = exception;
}

internal sealed class HookQueueOverflowException()
    : InvalidOperationException("The input hook event queue overflowed.");

internal sealed class HookSessionStartException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);

/// <summary>
/// Installs both low-level hooks on one dedicated Win32 message-loop thread.
/// Hook callbacks only copy the event into a bounded channel and decide whether
/// to swallow it. Parsing and UI-facing work happen on a separate consumer.
/// </summary>
internal sealed class LowLevelInputHookSession : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan DefaultReleaseDrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StopRetryInterval = TimeSpan.FromMilliseconds(25);

    private readonly BoundedInputEventQueue _events;
    private readonly HookStopCoordinator _stopCoordinator;
    private readonly object _hookThreadLifetimeGate = new();
    private readonly TaskCompletionSource<Exception?> _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _hookThread;
    private Timer? _desktopTimer;
    private NativeMethods.HookProc? _keyboardCallback;
    private NativeMethods.HookProc? _mouseCallback;
    private nint _keyboardHook;
    private nint _mouseHook;
    private uint _hookThreadId;
    private int _wasDefaultInputDesktop;
    private int _startCalled;
    private int _blocking;
    private int _faultSignaled;
    private int _disposed;

    internal LowLevelInputHookSession(
        Action<RawInputEvent> handler,
        int queueCapacity = 256)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (queueCapacity < 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                "The queue must hold at least eight events.");
        }

        _events = new BoundedInputEventQueue(queueCapacity, handler, FailOpen);
        _stopCoordinator = new HookStopCoordinator(
            () => Interlocked.Exchange(ref _blocking, -1),
            _events.Complete,
            threadId => NativeMethods.PostThreadMessage(
                threadId,
                NativeMethods.WmQuit,
                0,
                nint.Zero));
    }

    internal event EventHandler<HookSessionFaultedEventArgs>? Faulted;

    internal bool IsBlocking => Volatile.Read(ref _blocking) == 1;

    internal bool IsRunning =>
        Volatile.Read(ref _startCalled) != 0 && !_stopped.Task.IsCompleted;

    internal Task Completion => _stopped.Task;

    internal void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Low-level keyboard and mouse hooks require Windows.");
        }

        if (Interlocked.Exchange(ref _startCalled, 1) != 0)
        {
            throw new InvalidOperationException("This hook session has already been started.");
        }

        if (_stopCoordinator.IsRequested)
        {
            _stopped.TrySetResult();
            throw new InvalidOperationException("This hook session has already been stopped.");
        }

        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "Key Locker input hook",
        };

        try
        {
            _hookThread.Start();
        }
        catch (Exception exception)
        {
            _events.Complete();
            _started.TrySetResult(exception);
            _stopped.TrySetResult();
            SignalFault(exception);
            throw;
        }

        Exception? startupError = _started.Task.GetAwaiter().GetResult();
        if (startupError is not null)
        {
            throw new HookSessionStartException(
                "Keyboard and mouse hooks could not be installed.",
                startupError);
        }
    }

    internal bool TryStart(out Exception? error)
    {
        try
        {
            Start();
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception;
            return false;
        }
    }

    internal bool EnqueueControl(RawInputEvent controlEvent)
    {
        ArgumentNullException.ThrowIfNull(controlEvent);
        if (controlEvent is not RawStateResetEvent)
        {
            throw new ArgumentException(
                "Only serialized control events can be enqueued through this method.",
                nameof(controlEvent));
        }

        return TryEnqueue(controlEvent);
    }

    internal bool RequestStateReset()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return EnqueueControl(
            RawInputEvent.CaptureResetState());
    }

    internal bool RequestStop()
    {
        lock (_hookThreadLifetimeGate)
        {
            if (_stopped.Task.IsCompleted)
            {
                return true;
            }

            uint threadId = _hookThreadId;
            bool posted = _stopCoordinator.Request(threadId);
            if (threadId == 0 && Volatile.Read(ref _startCalled) == 0)
            {
                _stopped.TrySetResult();
            }

            return posted;
        }
    }

    internal async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _ = RequestStop();
        await WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task StopAfterInputsReleasedAsync(
        Func<bool> inputsReleased,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputsReleased);
        TimeSpan waitFor = timeout ?? DefaultReleaseDrainTimeout;
        if (waitFor < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeoutSource.CancelAfter(waitFor);

            while (IsBlocking && !inputsReleased())
            {
                await Task.Delay(10, timeoutSource.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Release draining is best-effort and deliberately capped. Even a
            // caller cancellation must fail open rather than leave hooks behind.
        }
        finally
        {
            _ = RequestStop();
        }

        await WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ = RequestStop();
        WaitForShutdownBounded();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (Volatile.Read(ref _startCalled) != 0)
        {
            await StopAsync().ConfigureAwait(false);
        }
        else
        {
            _ = RequestStop();
        }
    }

    private void HookThreadMain()
    {
        Exception? startupError = null;
        try
        {
            lock (_hookThreadLifetimeGate)
            {
                _hookThreadId = NativeMethods.GetCurrentThreadId();
            }
            _ = NativeMethods.PeekMessage(
                out _,
                nint.Zero,
                0,
                0,
                NativeMethods.PmNoRemove);

            if (_stopCoordinator.IsRequested)
            {
                throw new OperationCanceledException(
                    "The hook session was stopped during startup.");
            }

            _keyboardCallback = KeyboardHookCallback;
            _mouseCallback = MouseHookCallback;
            nint module = NativeMethods.GetModuleHandle(null);

            _keyboardHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhKeyboardLl,
                _keyboardCallback,
                module,
                0);
            if (_keyboardHook == nint.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "WH_KEYBOARD_LL installation failed.");
            }

            _mouseHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhMouseLl,
                _mouseCallback,
                module,
                0);
            if (_mouseHook == nint.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "WH_MOUSE_LL installation failed.");
            }

            _wasDefaultInputDesktop =
                WindowInputEnvironment.IsDefaultInputDesktop() ? 1 : 0;
            if (Interlocked.CompareExchange(ref _blocking, 1, 0) != 0)
            {
                throw new OperationCanceledException(
                    "The hook session was stopped while hooks were being installed.");
            }

            _desktopTimer = new Timer(
                static state => ((LowLevelInputHookSession)state!).PollDesktop(),
                this,
                TimeSpan.FromMilliseconds(250),
                TimeSpan.FromMilliseconds(250));
            _started.TrySetResult(null);

            while (true)
            {
                int messageResult = NativeMethods.GetMessage(
                    out NativeMethods.Message message,
                    nint.Zero,
                    0,
                    0);
                if (messageResult == 0)
                {
                    break;
                }

                if (messageResult < 0)
                {
                    throw new Win32Exception(
                        Marshal.GetLastPInvokeError(),
                        "The input hook message loop failed.");
                }

                _ = NativeMethods.TranslateMessage(in message);
                _ = NativeMethods.DispatchMessage(in message);
            }
        }
        catch (Exception exception)
        {
            startupError = exception;
            FailOpen(exception);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _blocking, 0, 1);
            _desktopTimer?.Dispose();
            _desktopTimer = null;

            if (_mouseHook != nint.Zero)
            {
                _ = NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = nint.Zero;
            }

            if (_keyboardHook != nint.Zero)
            {
                _ = NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = nint.Zero;
            }

            // Thread IDs are reusable. Never retain or post WM_QUIT to this
            // value after the hook thread has left its message loop.
            lock (_hookThreadLifetimeGate)
            {
                _hookThreadId = 0;
            }
            _started.TrySetResult(startupError);
            _events.Complete();
            _stopped.TrySetResult();
        }
    }

    private nint KeyboardHookCallback(int code, nint wParam, nint lParam)
    {
        try
        {
            return KeyboardHookCallbackCore(code, wParam, lParam);
        }
        catch (Exception exception)
        {
            FailOpen(exception);
            return NativeMethods.CallNextHookEx(
                _keyboardHook,
                code,
                wParam,
                lParam);
        }
    }

    private nint KeyboardHookCallbackCore(int code, nint wParam, nint lParam)
    {
        if (code < 0 || !IsBlocking)
        {
            return NativeMethods.CallNextHookEx(
                _keyboardHook,
                code,
                wParam,
                lParam);
        }

        uint message = unchecked((uint)(nuint)wParam);
        KeyboardEventKind? kind = message switch
        {
            NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown =>
                KeyboardEventKind.KeyDown,
            NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp =>
                KeyboardEventKind.KeyUp,
            _ => null,
        };

        if (kind is not null)
        {
            NativeMethods.KeyboardHookData native =
                Marshal.PtrToStructure<NativeMethods.KeyboardHookData>(lParam);
            bool injected =
                (native.Flags
                 & (NativeMethods.LlkhfInjected | NativeMethods.LlkhfLowerIlInjected))
                != 0;
            var input = new RawKeyboardEvent(
                native.VirtualKey,
                native.ScanCode,
                kind.Value,
                message is NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp,
                (native.Flags & NativeMethods.LlkhfExtended) != 0,
                injected,
                native.Time);
            if (!TryEnqueue(input))
            {
                return NativeMethods.CallNextHookEx(
                    _keyboardHook,
                    code,
                    wParam,
                    lParam);
            }
        }

        return (nint)1;
    }

    private nint MouseHookCallback(int code, nint wParam, nint lParam)
    {
        try
        {
            return MouseHookCallbackCore(code, wParam, lParam);
        }
        catch (Exception exception)
        {
            FailOpen(exception);
            return NativeMethods.CallNextHookEx(
                _mouseHook,
                code,
                wParam,
                lParam);
        }
    }

    private nint MouseHookCallbackCore(int code, nint wParam, nint lParam)
    {
        if (code < 0 || !IsBlocking)
        {
            return NativeMethods.CallNextHookEx(
                _mouseHook,
                code,
                wParam,
                lParam);
        }

        uint message = unchecked((uint)(nuint)wParam);
        if (message == NativeMethods.WmMouseMove)
        {
            return (nint)1;
        }

        if (TryMapMouseButton(message, lParam, out RawMouseButtonEvent? input)
            && input is not null
            && !TryEnqueue(input))
        {
            return NativeMethods.CallNextHookEx(
                _mouseHook,
                code,
                wParam,
                lParam);
        }

        // Wheel, horizontal-wheel, and any unknown mouse messages are still
        // swallowed while locked, but do not consume bounded queue capacity.
        return (nint)1;
    }

    private static bool TryMapMouseButton(
        uint message,
        nint lParam,
        out RawMouseButtonEvent? input)
    {
        MouseButton button;
        MouseButtonEventKind kind;
        switch (message)
        {
            case NativeMethods.WmLButtonDown:
                button = MouseButton.Left;
                kind = MouseButtonEventKind.ButtonDown;
                break;
            case NativeMethods.WmLButtonUp:
                button = MouseButton.Left;
                kind = MouseButtonEventKind.ButtonUp;
                break;
            case NativeMethods.WmRButtonDown:
                button = MouseButton.Right;
                kind = MouseButtonEventKind.ButtonDown;
                break;
            case NativeMethods.WmRButtonUp:
                button = MouseButton.Right;
                kind = MouseButtonEventKind.ButtonUp;
                break;
            case NativeMethods.WmMButtonDown:
                button = MouseButton.Middle;
                kind = MouseButtonEventKind.ButtonDown;
                break;
            case NativeMethods.WmMButtonUp:
                button = MouseButton.Middle;
                kind = MouseButtonEventKind.ButtonUp;
                break;
            case NativeMethods.WmXButtonDown:
            case NativeMethods.WmXButtonUp:
                NativeMethods.MouseHookData xButtonNative =
                    Marshal.PtrToStructure<NativeMethods.MouseHookData>(lParam);
                ushort xButton = (ushort)(xButtonNative.MouseData >> 16);
                button = xButton == 2 ? MouseButton.X2 : MouseButton.X1;
                kind = message == NativeMethods.WmXButtonDown
                    ? MouseButtonEventKind.ButtonDown
                    : MouseButtonEventKind.ButtonUp;
                break;
            default:
                input = null;
                return false;
        }

        NativeMethods.MouseHookData native =
            Marshal.PtrToStructure<NativeMethods.MouseHookData>(lParam);
        bool injected =
            (native.Flags
             & (NativeMethods.LlmhfInjected | NativeMethods.LlmhfLowerIlInjected))
            != 0;
        input = new RawMouseButtonEvent(
            button,
            kind,
            injected,
            native.Time);
        return true;
    }

    private bool TryEnqueue(RawInputEvent input)
    {
        if (!IsBlocking)
        {
            return false;
        }

        return _events.TryEnqueue(input);
    }

    private void PollDesktop()
    {
        if (!IsBlocking)
        {
            return;
        }

        bool isDefaultDesktop;
        try
        {
            isDefaultDesktop = WindowInputEnvironment.IsDefaultInputDesktop();
        }
        catch
        {
            isDefaultDesktop = false;
        }

        bool wasDefaultDesktop = Interlocked.Exchange(
            ref _wasDefaultInputDesktop,
            isDefaultDesktop ? 1 : 0) != 0;
        if (!wasDefaultDesktop && isDefaultDesktop)
        {
            try
            {
                _ = RequestStateReset();
            }
            catch (Exception exception)
            {
                FailOpen(exception);
            }
        }
    }

    private void FailOpen(Exception exception)
    {
        _ = RequestStop();
        SignalFault(exception);
    }

    private async Task WaitForShutdownAsync(CancellationToken cancellationToken)
    {
        using var shutdownTimeout = new CancellationTokenSource(DefaultShutdownTimeout);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            shutdownTimeout.Token);

        try
        {
            while (!_stopped.Task.IsCompleted)
            {
                _ = RequestStop();
                Task retryDelay = Task.Delay(
                    StopRetryInterval,
                    linkedCancellation.Token);
                _ = await Task.WhenAny(_stopped.Task, retryDelay).ConfigureAwait(false);
                linkedCancellation.Token.ThrowIfCancellationRequested();
            }

            await _stopped.Task.ConfigureAwait(false);
            await _events.Completion
                .WaitAsync(linkedCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "The input hook message thread did not stop within two seconds.");
        }
    }

    private void WaitForShutdownBounded()
    {
        DateTime deadline = DateTime.UtcNow + DefaultShutdownTimeout;
        try
        {
            while (!_stopped.Task.IsCompleted)
            {
                _ = RequestStop();
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return;
                }

                TimeSpan wait = remaining < StopRetryInterval
                    ? remaining
                    : StopRetryInterval;
                _ = _stopped.Task.Wait(wait);
            }

            TimeSpan consumerWait = deadline - DateTime.UtcNow;
            if (consumerWait > TimeSpan.Zero)
            {
                _ = _events.Completion.Wait(consumerWait);
            }
        }
        catch
        {
            // Dispose is a last-resort fail-open path. Blocking was disabled
            // before this bounded wait, so cleanup errors must not hang exit.
        }
    }

    private void SignalFault(Exception exception)
    {
        if (Interlocked.Exchange(ref _faultSignaled, 1) != 0)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(
            _ =>
            {
                try
                {
                    Faulted?.Invoke(this, new HookSessionFaultedEventArgs(exception));
                }
                catch
                {
                    // A fault observer must never be able to re-enable or stall
                    // the native hook path.
                }
            });
    }
}
