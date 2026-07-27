using KeyLocker.Interop;

namespace KeyLocker.Input;

internal abstract record RawInputEvent
{
    internal static RawInputEvent ResetState(
        KeyboardToggleState toggles,
        IEnumerable<uint>? pressedKeys = null,
        IEnumerable<MouseButton>? pressedMouseButtons = null) =>
        new RawStateResetEvent(
            toggles,
            pressedKeys?.ToArray() ?? [],
            pressedMouseButtons?.ToArray() ?? []);

    internal static RawInputEvent CaptureResetState()
    {
        KeyboardToggleState toggles = WindowInputEnvironment.GetKeyboardToggles();
        PhysicalInputSnapshot physical = PhysicalInputSnapshot.Capture();
        return ResetState(toggles, physical.PressedKeys, physical.PressedMouseButtons);
    }
}

internal enum KeyboardEventKind
{
    KeyDown,
    KeyUp,
}

internal sealed record RawKeyboardEvent(
    uint VirtualKey,
    uint ScanCode,
    KeyboardEventKind Kind,
    bool IsSystemKey,
    bool IsExtended,
    bool IsInjected,
    uint Timestamp) : RawInputEvent;

internal enum MouseButton
{
    Left,
    Right,
    Middle,
    X1,
    X2,
}

internal enum MouseButtonEventKind
{
    ButtonDown,
    ButtonUp,
}

internal sealed record RawMouseButtonEvent(
    MouseButton Button,
    MouseButtonEventKind Kind,
    bool IsInjected,
    uint Timestamp) : RawInputEvent;

internal sealed record RawStateResetEvent(
    KeyboardToggleState Toggles,
    IReadOnlyList<uint> PressedKeys,
    IReadOnlyList<MouseButton> PressedMouseButtons) : RawInputEvent;

internal readonly record struct PhysicalInputSnapshot(
    IReadOnlyList<uint> PressedKeys,
    IReadOnlyList<MouseButton> PressedMouseButtons)
{
    internal static PhysicalInputSnapshot Capture()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Physical input state sampling requires Windows.");
        }

        List<uint> keys = [];
        for (uint virtualKey = 1; virtualKey < 256; virtualKey++)
        {
            if (IsMouseVirtualKey(virtualKey)
                || virtualKey is VirtualKeys.Shift
                    or VirtualKeys.Control
                    or VirtualKeys.Menu)
            {
                continue;
            }

            if ((NativeMethods.GetAsyncKeyState((int)virtualKey) & 0x8000) != 0)
            {
                keys.Add(virtualKey);
            }
        }

        List<MouseButton> mouseButtons = [];
        AddMouseIfPressed(mouseButtons, MouseButton.Left, 0x01);
        AddMouseIfPressed(mouseButtons, MouseButton.Right, 0x02);
        AddMouseIfPressed(mouseButtons, MouseButton.Middle, 0x04);
        AddMouseIfPressed(mouseButtons, MouseButton.X1, 0x05);
        AddMouseIfPressed(mouseButtons, MouseButton.X2, 0x06);
        return new PhysicalInputSnapshot(keys, mouseButtons);
    }

    private static bool IsMouseVirtualKey(uint virtualKey) =>
        virtualKey is 0x01 or 0x02 or 0x04 or 0x05 or 0x06;

    private static void AddMouseIfPressed(
        ICollection<MouseButton> pressed,
        MouseButton button,
        int virtualKey)
    {
        if ((NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0)
        {
            pressed.Add(button);
        }
    }
}
