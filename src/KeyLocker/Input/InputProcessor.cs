using KeyLocker.Core;

namespace KeyLocker.Input;

internal enum InputProcessingTransition
{
    None,
    CommandStateChanged,
    UnlockRequested,
    ReleaseDrainCompleted,
    InputStateReset,
}

internal readonly record struct InputProcessingResult(
    InputProcessingTransition Transition,
    UnlockCommandSnapshot Command)
{
    internal bool ShouldBeginUnlock =>
        Transition == InputProcessingTransition.UnlockRequested;

    internal bool IsReleaseDrainComplete =>
        Transition == InputProcessingTransition.ReleaseDrainCompleted;
}

/// <summary>
/// Serial input parser for the hook event stream. This type owns both the
/// logical key state used by ToUnicodeEx and the physical pressed-input sets
/// used to drain releases safely after a successful unlock.
/// </summary>
internal sealed class InputProcessor
{
    private readonly object _gate = new();
    private readonly UnlockCommandStateMachine _command;
    private readonly IKeyboardCharacterConverter _converter;
    private readonly nint _keyboardLayout;
    private readonly LogicalKeyboardState _keyboardState;
    private readonly HashSet<uint> _pressedKeys = [];
    private readonly HashSet<MouseButton> _pressedMouseButtons = [];
    private bool _releaseDraining;
    private bool _releaseDrainReported;

    internal InputProcessor(
        string unlockString,
        nint keyboardLayout,
        KeyboardToggleState initialToggles,
        IKeyboardCharacterConverter? converter = null)
        : this(
            new UnlockCommandStateMachine(unlockString),
            keyboardLayout,
            initialToggles,
            converter)
    {
    }

    internal InputProcessor(
        UnlockCommandStateMachine command,
        nint keyboardLayout,
        KeyboardToggleState initialToggles,
        IKeyboardCharacterConverter? converter = null)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _keyboardLayout = keyboardLayout;
        _keyboardState = new LogicalKeyboardState(initialToggles);
        _converter = converter ?? new NativeKeyboardCharacterConverter();
    }

    internal UnlockCommandSnapshot CommandSnapshot
    {
        get
        {
            lock (_gate)
            {
                return _command.Snapshot;
            }
        }
    }

    internal bool IsReleaseDraining
    {
        get
        {
            lock (_gate)
            {
                return _releaseDraining;
            }
        }
    }

    internal bool AreAllInputsReleased
    {
        get
        {
            lock (_gate)
            {
                return InputsReleasedUnsafe();
            }
        }
    }

    internal InputProcessingResult Process(RawInputEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            return input switch
            {
                RawKeyboardEvent keyboard => ProcessKeyboard(keyboard),
                RawMouseButtonEvent mouse => ProcessMouseButton(mouse),
                RawStateResetEvent reset => ProcessStateReset(reset),
                _ => Current(InputProcessingTransition.None),
            };
        }
    }

    internal InputProcessingResult DismissCommandError()
    {
        lock (_gate)
        {
            return FromCommandTransition(_command.DismissError());
        }
    }

    private InputProcessingResult ProcessKeyboard(RawKeyboardEvent input)
    {
        if (input.IsInjected)
        {
            return Current(InputProcessingTransition.None);
        }

        bool isDown = input.Kind == KeyboardEventKind.KeyDown;
        bool isRepeat;
        if (isDown)
        {
            isRepeat = !_pressedKeys.Add(input.VirtualKey);
        }
        else
        {
            isRepeat = false;
            _pressedKeys.Remove(input.VirtualKey);
        }

        _keyboardState.Apply(input.VirtualKey, isDown, isRepeat);
        _keyboardState.SynchronizeAggregateModifiers(_pressedKeys);

        if (_releaseDraining)
        {
            return ReleaseDrainResultIfReady();
        }

        if (!isDown)
        {
            return Current(InputProcessingTransition.None);
        }

        UnlockCommandTransition transition;
        switch ((int)input.VirtualKey)
        {
            case VirtualKeys.Back:
                transition = _command.HandleBackspace();
                break;
            case VirtualKeys.Escape:
                transition = _command.HandleEscape();
                break;
            case VirtualKeys.Return:
                transition = _command.HandleEnter();
                break;
            default:
                if (!_converter.TryConvert(
                        input,
                        _keyboardState.Snapshot,
                        _keyboardLayout,
                        out char character)
                    || character is < '\u0021' or > '\u007E')
                {
                    return Current(InputProcessingTransition.None);
                }

                transition = _command.HandleCharacter(character);
                break;
        }

        if (transition == UnlockCommandTransition.Unlocked)
        {
            _releaseDraining = true;
            _releaseDrainReported = false;
            return Current(InputProcessingTransition.UnlockRequested);
        }

        return FromCommandTransition(transition);
    }

    private InputProcessingResult ProcessMouseButton(RawMouseButtonEvent input)
    {
        if (input.IsInjected)
        {
            return Current(InputProcessingTransition.None);
        }

        if (input.Kind == MouseButtonEventKind.ButtonDown)
        {
            _pressedMouseButtons.Add(input.Button);
        }
        else
        {
            _pressedMouseButtons.Remove(input.Button);
        }

        return _releaseDraining
            ? ReleaseDrainResultIfReady()
            : Current(InputProcessingTransition.None);
    }

    private InputProcessingResult ProcessStateReset(RawStateResetEvent input)
    {
        _pressedKeys.Clear();
        _pressedKeys.UnionWith(input.PressedKeys);
        _pressedMouseButtons.Clear();
        _pressedMouseButtons.UnionWith(input.PressedMouseButtons);
        _keyboardState.Reset(input.Toggles);
        _keyboardState.RestorePressedKeys(_pressedKeys);
        _keyboardState.SynchronizeAggregateModifiers(_pressedKeys);

        if (_releaseDraining)
        {
            return ReleaseDrainResultIfReady();
        }

        return Current(InputProcessingTransition.InputStateReset);
    }

    private InputProcessingResult ReleaseDrainResultIfReady()
    {
        if (!_releaseDrainReported && InputsReleasedUnsafe())
        {
            _releaseDrainReported = true;
            return Current(InputProcessingTransition.ReleaseDrainCompleted);
        }

        return Current(InputProcessingTransition.None);
    }

    private bool InputsReleasedUnsafe() =>
        _pressedKeys.Count == 0 && _pressedMouseButtons.Count == 0;

    private InputProcessingResult FromCommandTransition(
        UnlockCommandTransition transition) =>
        Current(
            transition == UnlockCommandTransition.StateChanged
                ? InputProcessingTransition.CommandStateChanged
                : InputProcessingTransition.None);

    private InputProcessingResult Current(InputProcessingTransition transition) =>
        new(transition, _command.Snapshot);
}
