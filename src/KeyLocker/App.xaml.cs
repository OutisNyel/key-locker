using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using KeyLocker.Configuration;
using KeyLocker.Interop;
using KeyLocker.Services;

namespace KeyLocker;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        int sessionId = Process.GetCurrentProcess().SessionId;
        string mutexName = $@"Local\KeyLocker-{sessionId}";
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            mutexName,
            out bool createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show(
                "当前登录会话中已经运行了一个 Key Locker 实例。",
                "Key Locker",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        nint initialForegroundWindow = WindowInputEnvironment.GetForegroundWindow();
        var tracker = new ForegroundWindowTracker(
            initialForegroundWindow,
            WindowInputEnvironment.GetForegroundWindow,
            WindowInputEnvironment.GetWindowProcessId);
        var mainWindow = new MainWindow();
        var commandBarWindow = new CommandBarWindow();
        var configurationStore = new ConfigurationStore();
        _controller = new AppController(
            mainWindow,
            commandBarWindow,
            configurationStore,
            tracker);

        MainWindow = mainWindow;
        _controller.Initialize();
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;

        _controller?.Dispose();
        _controller = null;

        if (_ownsSingleInstanceMutex)
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // The mutex may already have been abandoned during teardown.
            }
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        _controller?.EmergencyFailOpen();
        e.Handled = true;

        try
        {
            MessageBox.Show(
                $"Key Locker 遇到未处理错误，输入拦截已解除：{e.Exception.Message}",
                "Key Locker",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            Shutdown(1);
        }
    }

    private void OnDomainUnhandledException(
        object sender,
        UnhandledExceptionEventArgs e)
    {
        _controller?.EmergencyFailOpen();
    }
}
