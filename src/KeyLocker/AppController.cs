using System.Windows.Threading;
using KeyLocker.Configuration;
using KeyLocker.Input;
using KeyLocker.Interop;
using KeyLocker.Services;

namespace KeyLocker;

internal sealed class AppController : IDisposable
{
    private readonly MainWindow _mainWindow;
    private readonly CommandBarWindow _commandBarWindow;
    private readonly ConfigurationStore _configurationStore;
    private readonly ForegroundWindowTracker _foregroundTracker;
    private readonly object _stateGate = new();

    private LowLevelInputHookSession? _hookSession;
    private InputProcessor? _inputProcessor;
    private UnlockAttemptToken? _unlockAttempt;
    private PixelBounds _commandBarBounds;
    private bool _isLocked;
    private int _generation;
    private int _disposed;

    internal AppController(
        MainWindow mainWindow,
        CommandBarWindow commandBarWindow,
        ConfigurationStore configurationStore,
        ForegroundWindowTracker foregroundTracker)
    {
        _mainWindow = mainWindow;
        _commandBarWindow = commandBarWindow;
        _configurationStore = configurationStore;
        _foregroundTracker = foregroundTracker;

        _mainWindow.SaveRequested += OnSaveRequested;
        _mainWindow.LockRequested += OnLockRequested;
    }

    internal void Initialize()
    {
        _mainWindow.ConfigurationPath = _configurationStore.ConfigurationPath;
        try
        {
            KeyLockerConfiguration configuration = _configurationStore.LoadOrCreate();
            _mainWindow.UnlockString = configuration.UnlockString;
            _mainWindow.SetStatus("Normal mode：配置已加载，输入未被拦截。");
        }
        catch (ConfigurationException exception)
        {
            _mainWindow.UnlockString = string.Empty;
            _mainWindow.SetError($"配置加载失败：{exception.Message}");
        }

        _foregroundTracker.Start();
    }

    internal void EmergencyFailOpen()
    {
        LowLevelInputHookSession? session;
        lock (_stateGate)
        {
            _isLocked = false;
            session = _hookSession;
            _inputProcessor = null;
            _unlockAttempt = null;
            _generation++;
        }

        try
        {
            // This method can run on an arbitrary failing thread, including the
            // hook thread itself. Requesting a stop is non-blocking; waiting
            // here could deadlock the very thread that must remove the hooks.
            session?.RequestStop();
        }
        catch
        {
            // Process termination is the final fail-open mechanism.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _mainWindow.SaveRequested -= OnSaveRequested;
        _mainWindow.LockRequested -= OnLockRequested;
        _foregroundTracker.Dispose();

        LowLevelInputHookSession? session;
        lock (_stateGate)
        {
            _isLocked = false;
            session = _hookSession;
            _hookSession = null;
            _inputProcessor = null;
            _unlockAttempt = null;
            _generation++;
        }

        try
        {
            session?.Dispose();
        }
        catch
        {
            // Process termination remains the final fail-open mechanism.
        }

        try
        {
            _commandBarWindow.UpdateCommand(
                visible: false,
                buffer: string.Empty,
                error: null,
                _commandBarBounds);
            _commandBarWindow.Close();
        }
        catch
        {
            // WPF may already be tearing its dispatcher down.
        }
    }

    private void OnSaveRequested(object? sender, EventArgs e)
    {
        if (_isLocked)
        {
            return;
        }

        SaveConfiguration(showSuccess: true);
    }

    private void OnLockRequested(object? sender, EventArgs e)
    {
        if (_isLocked || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _mainWindow.SetBusy(true);
        try
        {
            KeyLockerConfiguration? configuration = SaveConfiguration(showSuccess: false);
            if (configuration is null)
            {
                return;
            }

            if (!WindowInputEnvironment.AreAllKeyboardAndMouseButtonsReleased())
            {
                _mainWindow.SetError("请先松开所有键盘按键和鼠标按钮，再进入 Lock mode。");
                return;
            }

            nint targetWindow = _foregroundTracker.LastExternalWindow;
            nint keyboardLayout =
                WindowInputEnvironment.GetKeyboardLayoutForWindow(targetWindow);
            if (keyboardLayout == nint.Zero)
            {
                keyboardLayout = NativeMethods.GetKeyboardLayout(0);
            }

            NativePixelRect monitorBounds;
            if (!WindowInputEnvironment.TryGetMonitorBounds(targetWindow, out monitorBounds))
            {
                monitorBounds = WindowInputEnvironment.GetPrimaryMonitorBounds();
            }

            var processor = new InputProcessor(
                configuration.UnlockString,
                keyboardLayout,
                WindowInputEnvironment.GetKeyboardToggles());
            var unlockAttempt = new UnlockAttemptToken();
            int generation = 0;
            var session = new LowLevelInputHookSession(
                input => HandleRawInput(
                    input,
                    processor,
                    generation,
                    unlockAttempt),
                queueCapacity: 512);
            session.Faulted += OnHookSessionFaulted;

            lock (_stateGate)
            {
                _inputProcessor = processor;
                _hookSession = session;
                _unlockAttempt = unlockAttempt;
                _commandBarBounds = new PixelBounds(
                    monitorBounds.Left,
                    monitorBounds.Top,
                    monitorBounds.Width,
                    monitorBounds.Height);
                _isLocked = true;
                generation = ++_generation;
            }

            if (!session.TryStart(out Exception? startError))
            {
                RollBackFailedStart(session, generation, startError);
                return;
            }

            // Close the arming race: input could change after the preflight
            // check but before both hooks were installed. Recheck while hooks
            // are active, then serialize a fresh toggle/physical-state snapshot
            // ahead of command input.
            if (!WindowInputEnvironment.AreAllKeyboardAndMouseButtonsReleased())
            {
                RollBackFailedStart(
                    session,
                    generation,
                    new InvalidOperationException(
                        "检测到锁定启动期间仍有按键或鼠标按钮被按住，请松开后重试。"));
                return;
            }

            if (!session.RequestStateReset())
            {
                RollBackFailedStart(
                    session,
                    generation,
                    new InvalidOperationException("无法同步锁定启动时的键盘状态。"));
                return;
            }

            _foregroundTracker.Stop();
            _commandBarWindow.UpdateCommand(
                visible: false,
                buffer: string.Empty,
                error: null,
                _commandBarBounds);
            _mainWindow.SetNormalModeVisible(false);
            _ = WindowInputEnvironment.TrySetForegroundWindow(targetWindow);
        }
        catch (Exception exception)
        {
            RecoverFromArmingException(exception);
        }
        finally
        {
            if (!_isLocked)
            {
                _mainWindow.SetBusy(false);
            }
        }
    }

    private KeyLockerConfiguration? SaveConfiguration(bool showSuccess)
    {
        try
        {
            var configuration = new KeyLockerConfiguration(_mainWindow.UnlockString);
            _configurationStore.Save(configuration);
            if (showSuccess)
            {
                _mainWindow.SetStatus("配置已保存。");
            }

            return configuration;
        }
        catch (ConfigurationException exception)
        {
            _mainWindow.SetError($"配置保存失败：{exception.Message}");
            return null;
        }
    }

    private void HandleRawInput(
        RawInputEvent input,
        InputProcessor ownerProcessor,
        int ownerGeneration,
        UnlockAttemptToken ownerUnlockAttempt)
    {
        if (!IsCurrentLock(
                ownerGeneration,
                ownerProcessor,
                ownerUnlockAttempt))
        {
            return;
        }

        InputProcessingResult result = ownerProcessor.Process(input);
        if (!IsCurrentLock(
                ownerGeneration,
                ownerProcessor,
                ownerUnlockAttempt))
        {
            return;
        }

        if (result.Transition is InputProcessingTransition.CommandStateChanged
            or InputProcessingTransition.UnlockRequested)
        {
            QueueCommandBarUpdate(ownerGeneration, result.Command);
        }

        if (result.ShouldBeginUnlock
            && Interlocked.CompareExchange(
                ref ownerUnlockAttempt.Started,
                1,
                0) == 0)
        {
            _mainWindow.Dispatcher.BeginInvoke(
                DispatcherPriority.Send,
                new Action(() => BeginUnlock(ownerGeneration)));
        }
    }

    private void QueueCommandBarUpdate(
        int generation,
        Core.UnlockCommandSnapshot snapshot)
    {
        _mainWindow.Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(
                () =>
                {
                    if (!IsCurrentLock(generation))
                    {
                        return;
                    }

                    _commandBarWindow.UpdateCommand(
                        snapshot.IsVisible,
                        snapshot.Buffer,
                        snapshot.ErrorMessage,
                        _commandBarBounds);
                }));
    }

    private void BeginUnlock(int generation)
    {
        if (!TryGetCurrentLock(
                generation,
                out LowLevelInputHookSession? session,
                out InputProcessor? processor))
        {
            return;
        }

        _commandBarWindow.UpdateCommand(
            visible: false,
            buffer: string.Empty,
            error: null,
            _commandBarBounds);
        _ = FinishUnlockAsync(generation, session!, processor!);
    }

    private async Task FinishUnlockAsync(
        int generation,
        LowLevelInputHookSession session,
        InputProcessor processor)
    {
        Exception? stopError = null;
        try
        {
            await session.StopAfterInputsReleasedAsync(
                () => processor.AreAllInputsReleased,
                TimeSpan.FromSeconds(2));
        }
        catch (Exception exception)
        {
            stopError = exception;
        }

        await _mainWindow.Dispatcher.InvokeAsync(
            () =>
            {
                if (!IsCurrentLock(generation, session))
                {
                    return;
                }

                ReturnToNormal(
                    session,
                    stopError is null
                        ? "已解锁，输入已恢复。"
                        : $"已解除输入拦截，但钩子关闭时发生错误：{stopError.Message}",
                    isError: stopError is not null);
            },
            DispatcherPriority.Send);
    }

    private void OnHookSessionFaulted(
        object? sender,
        HookSessionFaultedEventArgs e)
    {
        if (sender is not LowLevelInputHookSession session)
        {
            return;
        }

        _mainWindow.Dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            new Action(() => RecoverFromHookFault(session, e.Exception)));
    }

    private async void RecoverFromHookFault(
        LowLevelInputHookSession session,
        Exception exception)
    {
        int generation;
        lock (_stateGate)
        {
            if (!_isLocked || !ReferenceEquals(_hookSession, session))
            {
                return;
            }

            generation = _generation;
        }

        try
        {
            await session.StopAsync();
        }
        catch
        {
            // The original hook failure is the actionable error.
        }

        if (IsCurrentLock(generation, session))
        {
            ReturnToNormal(
                session,
                $"输入钩子发生故障，已自动恢复输入：{exception.Message}",
                isError: true);
        }
    }

    private void RollBackFailedStart(
        LowLevelInputHookSession session,
        int generation,
        Exception? error)
    {
        session.Faulted -= OnHookSessionFaulted;
        session.Dispose();

        lock (_stateGate)
        {
            if (_generation == generation && ReferenceEquals(_hookSession, session))
            {
                _isLocked = false;
                _hookSession = null;
                _inputProcessor = null;
                _unlockAttempt = null;
                _generation++;
            }
        }

        _mainWindow.SetError(
            $"无法进入 Lock mode：{error?.Message ?? "键盘或鼠标钩子安装失败。"}");
    }

    private void RecoverFromArmingException(Exception exception)
    {
        LowLevelInputHookSession? session;
        lock (_stateGate)
        {
            session = _hookSession;
            _isLocked = false;
            _hookSession = null;
            _inputProcessor = null;
            _unlockAttempt = null;
            _generation++;
        }

        if (session is not null)
        {
            session.Faulted -= OnHookSessionFaulted;
            session.Dispose();
        }

        _foregroundTracker.Start();
        _commandBarWindow.UpdateCommand(
            visible: false,
            buffer: string.Empty,
            error: null,
            _commandBarBounds);
        _mainWindow.SetNormalModeVisible(true);
        _mainWindow.SetError($"无法进入 Lock mode：{exception.Message}");
    }

    private void ReturnToNormal(
        LowLevelInputHookSession session,
        string message,
        bool isError)
    {
        session.Faulted -= OnHookSessionFaulted;
        session.Dispose();

        lock (_stateGate)
        {
            if (ReferenceEquals(_hookSession, session))
            {
                _isLocked = false;
                _hookSession = null;
                _inputProcessor = null;
                _unlockAttempt = null;
                _generation++;
            }
        }

        _commandBarWindow.UpdateCommand(
            visible: false,
            buffer: string.Empty,
            error: null,
            _commandBarBounds);
        _foregroundTracker.Start();
        _mainWindow.SetBusy(false);
        _mainWindow.SetNormalModeVisible(true);
        _mainWindow.SetStatus(message, isError);
    }

    private bool IsCurrentLock(int generation)
    {
        lock (_stateGate)
        {
            return _isLocked && _generation == generation;
        }
    }

    private bool IsCurrentLock(
        int generation,
        LowLevelInputHookSession session)
    {
        lock (_stateGate)
        {
            return _isLocked
                && _generation == generation
                && ReferenceEquals(_hookSession, session);
        }
    }

    private bool IsCurrentLock(
        int generation,
        InputProcessor processor,
        UnlockAttemptToken unlockAttempt)
    {
        lock (_stateGate)
        {
            return _isLocked
                && _generation == generation
                && ReferenceEquals(_inputProcessor, processor)
                && ReferenceEquals(_unlockAttempt, unlockAttempt);
        }
    }

    private bool TryGetCurrentLock(
        int generation,
        out LowLevelInputHookSession? session,
        out InputProcessor? processor)
    {
        lock (_stateGate)
        {
            if (_isLocked && _generation == generation)
            {
                session = _hookSession;
                processor = _inputProcessor;
                return session is not null && processor is not null;
            }
        }

        session = null;
        processor = null;
        return false;
    }

    private sealed class UnlockAttemptToken
    {
        internal int Started;
    }
}
