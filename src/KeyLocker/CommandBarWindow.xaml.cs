using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace KeyLocker;

internal readonly record struct PixelBounds(int Left, int Top, int Width, int Height);

public partial class CommandBarWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int LogicalBarHeight = 44;

    private static readonly nint HwndTopmost = new(-1);

    private readonly DispatcherTimer _errorTimer;
    private nint _windowHandle;

    public CommandBarWindow()
    {
        InitializeComponent();

        _errorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1400),
        };
        _errorTimer.Tick += ErrorTimer_OnTick;

        SourceInitialized += (_, _) => EnsureNoActivateWindow();
    }

    internal void UpdateCommand(
        bool visible,
        string buffer,
        string? error,
        PixelBounds bounds)
    {
        RunOnUiThread(() => UpdateCommandOnUiThread(visible, buffer, error, bounds));
    }

    private void UpdateCommandOnUiThread(
        bool visible,
        string buffer,
        string? error,
        PixelBounds bounds)
    {
        CommandTextBlock.Text = $":{buffer ?? string.Empty}";
        UpdateError(error);

        if (!visible || bounds.Width <= 0 || bounds.Height <= 0)
        {
            _errorTimer.Stop();
            Hide();
            return;
        }

        EnsureNoActivateWindow();

        if (!IsVisible)
        {
            Show();
        }

        PositionAtBottom(bounds);
    }

    private void UpdateError(string? error)
    {
        _errorTimer.Stop();

        if (string.IsNullOrEmpty(error))
        {
            ErrorTextBlock.Text = string.Empty;
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        ErrorTextBlock.Text = error;
        ErrorTextBlock.Visibility = Visibility.Visible;
        _errorTimer.Start();
    }

    private void ErrorTimer_OnTick(object? sender, EventArgs e)
    {
        _errorTimer.Stop();
        ErrorTextBlock.Text = string.Empty;
        ErrorTextBlock.Visibility = Visibility.Collapsed;
    }

    private void EnsureNoActivateWindow()
    {
        _windowHandle = new WindowInteropHelper(this).EnsureHandle();

        var extendedStyle = GetWindowLongPtr(_windowHandle, GwlExStyle).ToInt64();
        extendedStyle |= WsExNoActivate | WsExToolWindow;
        _ = SetWindowLongPtr(_windowHandle, GwlExStyle, new nint(extendedStyle));
    }

    private void PositionAtBottom(PixelBounds bounds)
    {
        if (_windowHandle == nint.Zero)
        {
            return;
        }

        var dpi = GetDpiForWindow(_windowHandle);
        if (dpi == 0)
        {
            dpi = 96;
        }

        var requestedHeight = (int)Math.Ceiling(LogicalBarHeight * dpi / 96d);
        var barHeight = Math.Clamp(requestedHeight, 1, bounds.Height);
        var bottom = (long)bounds.Top + bounds.Height;
        var top = Math.Clamp(bottom - barHeight, int.MinValue, int.MaxValue);

        _ = SetWindowPos(
            _windowHandle,
            HwndTopmost,
            bounds.Left,
            (int)top,
            bounds.Width,
            barHeight,
            SwpNoActivate | SwpShowWindow);
    }

    private void RunOnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.Invoke(action);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint windowHandle, int index, nint newValue);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint windowHandle,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
