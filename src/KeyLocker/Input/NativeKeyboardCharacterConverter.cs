using System.Text;
using KeyLocker.Interop;

namespace KeyLocker.Input;

internal interface IKeyboardCharacterConverter
{
    bool TryConvert(
        RawKeyboardEvent input,
        ReadOnlyMemory<byte> keyboardState,
        nint keyboardLayout,
        out char character);
}

internal sealed class NativeKeyboardCharacterConverter : IKeyboardCharacterConverter
{
    public bool TryConvert(
        RawKeyboardEvent input,
        ReadOnlyMemory<byte> keyboardState,
        nint keyboardLayout,
        out char character)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Keyboard translation requires Windows.");
        }

        character = default;
        uint scanCode = input.ScanCode;
        if (scanCode == 0)
        {
            scanCode = NativeMethods.MapVirtualKeyEx(
                input.VirtualKey,
                NativeMethods.MapvkVkToVsc,
                keyboardLayout);
        }

        var buffer = new StringBuilder(8);
        int count = NativeMethods.ToUnicodeEx(
            input.VirtualKey,
            scanCode,
            keyboardState.ToArray(),
            buffer,
            buffer.Capacity,
            NativeMethods.ToUnicodeNoStateChange,
            keyboardLayout);

        return TrySelectCharacter(count, buffer.ToString(), out character);
    }

    internal static bool TrySelectCharacter(
        int conversionResult,
        string convertedText,
        out char character)
    {
        character = default;
        if (conversionResult == 0 || string.IsNullOrEmpty(convertedText))
        {
            return false;
        }

        // ToUnicodeEx returns -1 for a dead key but still places the spacing
        // form of that key in the buffer. Because the unlock command accepts
        // visible ASCII rather than IME/dead-key composition, use that spacing
        // character directly (for example ^ or ~ on some layouts).
        character = convertedText[0];
        return true;
    }
}
