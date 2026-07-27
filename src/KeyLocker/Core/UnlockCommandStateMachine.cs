using System.Text;
using KeyLocker.Configuration;

namespace KeyLocker.Core;

internal enum UnlockCommandTransition
{
    None,
    StateChanged,
    Unlocked,
}

internal readonly record struct UnlockCommandSnapshot(
    bool IsVisible,
    string Buffer,
    string? ErrorMessage);

internal sealed class UnlockCommandStateMachine
{
    internal const int MaximumInputLength = 64;
    internal const string IncorrectUnlockStringMessage = "解锁字符串错误。";

    private readonly string _unlockString;
    private readonly StringBuilder _buffer = new();
    private bool _isVisible;
    private string? _errorMessage;

    internal UnlockCommandStateMachine(string unlockString)
    {
        var validationError = UnlockStringRules.GetValidationError(unlockString);
        if (validationError is not null)
        {
            throw new ArgumentException(validationError, nameof(unlockString));
        }

        _unlockString = unlockString;
    }

    internal UnlockCommandSnapshot Snapshot =>
        new(_isVisible, _buffer.ToString(), _errorMessage);

    internal UnlockCommandTransition HandleCharacter(char character)
    {
        if (character is < '\u0021' or > '\u007E')
        {
            return UnlockCommandTransition.None;
        }

        if (!_isVisible)
        {
            if (character != ':')
            {
                return UnlockCommandTransition.None;
            }

            _isVisible = true;
            _errorMessage = null;
            return UnlockCommandTransition.StateChanged;
        }

        if (_buffer.Length >= MaximumInputLength)
        {
            return UnlockCommandTransition.None;
        }

        _buffer.Append(character);
        _errorMessage = null;
        return UnlockCommandTransition.StateChanged;
    }

    internal UnlockCommandTransition HandleBackspace()
    {
        if (!_isVisible)
        {
            return UnlockCommandTransition.None;
        }

        var changed = _errorMessage is not null;
        _errorMessage = null;

        if (_buffer.Length > 0)
        {
            _buffer.Length--;
            changed = true;
        }

        return changed
            ? UnlockCommandTransition.StateChanged
            : UnlockCommandTransition.None;
    }

    internal UnlockCommandTransition HandleEscape()
    {
        if (!_isVisible)
        {
            return UnlockCommandTransition.None;
        }

        _buffer.Clear();
        _errorMessage = null;
        _isVisible = false;
        return UnlockCommandTransition.StateChanged;
    }

    internal UnlockCommandTransition HandleEnter()
    {
        if (!_isVisible)
        {
            return UnlockCommandTransition.None;
        }

        if (string.Equals(_buffer.ToString(), _unlockString, StringComparison.Ordinal))
        {
            _buffer.Clear();
            _errorMessage = null;
            _isVisible = false;
            return UnlockCommandTransition.Unlocked;
        }

        _buffer.Clear();
        _errorMessage = IncorrectUnlockStringMessage;
        return UnlockCommandTransition.StateChanged;
    }

    internal UnlockCommandTransition DismissError()
    {
        if (_errorMessage is null)
        {
            return UnlockCommandTransition.None;
        }

        _errorMessage = null;
        return UnlockCommandTransition.StateChanged;
    }

    internal UnlockCommandTransition Reset()
    {
        if (!_isVisible && _buffer.Length == 0 && _errorMessage is null)
        {
            return UnlockCommandTransition.None;
        }

        _buffer.Clear();
        _errorMessage = null;
        _isVisible = false;
        return UnlockCommandTransition.StateChanged;
    }
}
