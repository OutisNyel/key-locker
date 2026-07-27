using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using KeyLocker.Input;

namespace KeyLocker.Interop;

internal readonly record struct NativePixelRect(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;

    internal int Height => Bottom - Top;
}

internal readonly record struct ForegroundInputSnapshot(
    nint Window,
    uint WindowThreadId,
    nint KeyboardLayout,
    NativePixelRect MonitorBounds,
    KeyboardToggleState Toggles);

/// <summary>
/// The small, testable-facing facade used by the controller instead of exposing
/// user32 calls throughout the application.
/// </summary>
internal static class WindowInputEnvironment
{
    internal static nint GetForegroundWindow()
    {
        EnsureWindows();
        return NativeMethods.GetForegroundWindow();
    }

    internal static uint GetWindowProcessId(nint window)
    {
        EnsureWindows();
        return window == nint.Zero
            ? 0
            : GetProcessId(window);
    }

    internal static bool TryCaptureForegroundWindow(
        int excludedProcessId,
        out ForegroundInputSnapshot snapshot)
    {
        EnsureWindows();

        nint window = NativeMethods.GetForegroundWindow();
        if (window == nint.Zero)
        {
            snapshot = default;
            return false;
        }

        uint threadId = NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        if (threadId == 0 || processId == (uint)excludedProcessId)
        {
            snapshot = default;
            return false;
        }

        nint monitor = NativeMethods.MonitorFromWindow(
            window,
            NativeMethods.MonitorDefaultToNearest);
        if (monitor == nint.Zero)
        {
            snapshot = default;
            return false;
        }

        var monitorInfo = new NativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };
        if (!NativeMethods.GetMonitorInfo(monitor, ref monitorInfo))
        {
            snapshot = default;
            return false;
        }

        NativeMethods.Rect bounds = monitorInfo.Monitor;
        snapshot = new ForegroundInputSnapshot(
            window,
            threadId,
            NativeMethods.GetKeyboardLayout(threadId),
            new NativePixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            GetKeyboardToggles());
        return true;
    }

    internal static nint GetKeyboardLayoutForWindow(nint window)
    {
        EnsureWindows();
        uint threadId = NativeMethods.GetWindowThreadProcessId(window, out _);
        return threadId == 0
            ? nint.Zero
            : NativeMethods.GetKeyboardLayout(threadId);
    }

    internal static bool TryGetMonitorBounds(nint window, out NativePixelRect bounds)
    {
        EnsureWindows();
        nint monitor = NativeMethods.MonitorFromWindow(
            window,
            NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };

        if (monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            bounds = default;
            return false;
        }

        bounds = new NativePixelRect(
            info.Monitor.Left,
            info.Monitor.Top,
            info.Monitor.Right,
            info.Monitor.Bottom);
        return true;
    }

    internal static NativePixelRect GetPrimaryMonitorBounds()
    {
        EnsureWindows();
        nint monitor = NativeMethods.MonitorFromPoint(
            default,
            NativeMethods.MonitorDefaultToPrimary);
        var info = new NativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };
        if (monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "The primary monitor bounds could not be read.");
        }

        return new NativePixelRect(
            info.Monitor.Left,
            info.Monitor.Top,
            info.Monitor.Right,
            info.Monitor.Bottom);
    }

    internal static bool TrySetForegroundWindow(nint window)
    {
        EnsureWindows();
        return window != nint.Zero && NativeMethods.SetForegroundWindow(window);
    }

    internal static KeyboardToggleState GetKeyboardToggles()
    {
        EnsureWindows();
        return new KeyboardToggleState(
            IsToggled(VirtualKeys.Capital),
            IsToggled(VirtualKeys.NumLock),
            IsToggled(VirtualKeys.ScrollLock));
    }

    internal static bool AreAllKeyboardAndMouseButtonsReleased()
    {
        EnsureWindows();
        for (int virtualKey = 1; virtualKey < 256; virtualKey++)
        {
            if ((NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static string? GetInputDesktopName()
    {
        EnsureWindows();
        nint desktop = NativeMethods.OpenInputDesktop(
            0,
            false,
            NativeMethods.DesktopReadObjects | NativeMethods.DesktopSwitchDesktop);
        if (desktop == nint.Zero)
        {
            return null;
        }

        try
        {
            _ = NativeMethods.GetUserObjectInformation(
                desktop,
                NativeMethods.UoiName,
                null,
                0,
                out uint requiredBytes);
            if (requiredBytes < sizeof(char))
            {
                return null;
            }

            var name = new StringBuilder(checked((int)(requiredBytes / sizeof(char))));
            return NativeMethods.GetUserObjectInformation(
                desktop,
                NativeMethods.UoiName,
                name,
                requiredBytes,
                out _)
                ? name.ToString()
                : null;
        }
        finally
        {
            _ = NativeMethods.CloseDesktop(desktop);
        }
    }

    internal static bool IsDefaultInputDesktop() =>
        string.Equals(GetInputDesktopName(), "Default", StringComparison.OrdinalIgnoreCase);

    internal static void ApplyNoActivateWindowStyle(nint window)
    {
        EnsureWindows();
        if (window == nint.Zero)
        {
            throw new ArgumentException("A valid window handle is required.", nameof(window));
        }

        Marshal.SetLastPInvokeError(0);
        nint currentStyle = NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle);
        int getError = Marshal.GetLastPInvokeError();
        if (currentStyle == nint.Zero && getError != 0)
        {
            throw new Win32Exception(getError);
        }

        nint desiredStyle = currentStyle
            | NativeMethods.WsExNoActivate
            | NativeMethods.WsExToolWindow;
        Marshal.SetLastPInvokeError(0);
        nint previousStyle = NativeMethods.SetWindowLongPtr(
            window,
            NativeMethods.GwlExStyle,
            desiredStyle);
        int setError = Marshal.GetLastPInvokeError();
        if (previousStyle == nint.Zero && setError != 0)
        {
            throw new Win32Exception(setError);
        }

        if (!NativeMethods.SetWindowPos(
                window,
                nint.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove
                | NativeMethods.SwpNoSize
                | NativeMethods.SwpNoZOrder
                | NativeMethods.SwpNoActivate
                | NativeMethods.SwpFrameChanged))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    internal static void ShowWithoutActivation(nint window)
    {
        EnsureWindows();
        _ = NativeMethods.ShowWindow(window, NativeMethods.SwShowNoActivate);
    }

    private static bool IsToggled(int virtualKey) =>
        (NativeMethods.GetKeyState(virtualKey) & 0x0001) != 0;

    private static uint GetProcessId(nint window)
    {
        _ = NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        return processId;
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Key Locker input hooks require Windows.");
        }
    }
}
