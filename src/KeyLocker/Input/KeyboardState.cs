namespace KeyLocker.Input;

internal readonly record struct KeyboardToggleState(
    bool CapsLock,
    bool NumLock,
    bool ScrollLock = false);

internal static class VirtualKeys
{
    internal const int Back = 0x08;
    internal const int Return = 0x0D;
    internal const int Shift = 0x10;
    internal const int Control = 0x11;
    internal const int Menu = 0x12;
    internal const int Capital = 0x14;
    internal const int Escape = 0x1B;
    internal const int LShift = 0xA0;
    internal const int RShift = 0xA1;
    internal const int LControl = 0xA2;
    internal const int RControl = 0xA3;
    internal const int LMenu = 0xA4;
    internal const int RMenu = 0xA5;
    internal const int NumLock = 0x90;
    internal const int ScrollLock = 0x91;
}

internal sealed class LogicalKeyboardState
{
    private readonly byte[] _state = new byte[256];

    internal LogicalKeyboardState(KeyboardToggleState toggles)
    {
        Reset(toggles);
    }

    internal ReadOnlyMemory<byte> Snapshot => _state;

    internal void Apply(uint virtualKey, bool isDown, bool isRepeat)
    {
        if (virtualKey >= _state.Length)
        {
            return;
        }

        int key = (int)virtualKey;
        SetDown(key, isDown);

        if (isDown && !isRepeat)
        {
            if (key == VirtualKeys.Capital
                || key == VirtualKeys.NumLock
                || key == VirtualKeys.ScrollLock)
            {
                _state[key] ^= 0x01;
            }
        }
    }

    internal void SynchronizeAggregateModifiers(IReadOnlySet<uint> pressedKeys)
    {
        SetDown(
            VirtualKeys.Shift,
            pressedKeys.Contains(VirtualKeys.Shift)
            || pressedKeys.Contains(VirtualKeys.LShift)
            || pressedKeys.Contains(VirtualKeys.RShift));
        SetDown(
            VirtualKeys.Control,
            pressedKeys.Contains(VirtualKeys.Control)
            || pressedKeys.Contains(VirtualKeys.LControl)
            || pressedKeys.Contains(VirtualKeys.RControl));
        SetDown(
            VirtualKeys.Menu,
            pressedKeys.Contains(VirtualKeys.Menu)
            || pressedKeys.Contains(VirtualKeys.LMenu)
            || pressedKeys.Contains(VirtualKeys.RMenu));
    }

    internal void Reset(KeyboardToggleState toggles)
    {
        Array.Clear(_state);
        SetToggle(VirtualKeys.Capital, toggles.CapsLock);
        SetToggle(VirtualKeys.NumLock, toggles.NumLock);
        SetToggle(VirtualKeys.ScrollLock, toggles.ScrollLock);
    }

    internal void RestorePressedKeys(IEnumerable<uint> pressedKeys)
    {
        foreach (uint virtualKey in pressedKeys)
        {
            if (virtualKey < _state.Length)
            {
                SetDown((int)virtualKey, true);
            }
        }
    }

    private void SetToggle(int key, bool toggled)
    {
        if (toggled)
        {
            _state[key] |= 0x01;
        }
        else
        {
            _state[key] &= 0xFE;
        }
    }

    private void SetDown(int key, bool isDown)
    {
        if (isDown)
        {
            _state[key] |= 0x80;
        }
        else
        {
            _state[key] &= 0x7F;
        }
    }
}
