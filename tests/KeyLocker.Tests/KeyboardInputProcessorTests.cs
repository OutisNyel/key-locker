using KeyLocker.Input;
using Xunit;

namespace KeyLocker.Tests;

public sealed class KeyboardInputProcessorTests
{
    private const uint KeyU = 0x55;
    private const uint KeyA = 0x41;
    private const uint KeyD1 = 0x31;
    private const uint KeyNumpad1 = 0x61;
    private const uint KeyOemSemicolon = 0xBA;
    private const nint CapturedLayout = 0x1234;

    [Fact]
    public void ColonOpensCommandWithoutEnteringTriggerAndUUnlocks()
    {
        var converter = new TestCharacterConverter();
        var processor = CreateProcessor("u", converter);

        TypeColon(processor);

        Assert.True(processor.CommandSnapshot.IsVisible);
        Assert.Empty(processor.CommandSnapshot.Buffer);

        Assert.Equal(
            InputProcessingTransition.CommandStateChanged,
            processor.Process(KeyDown(KeyU)).Transition);
        processor.Process(KeyUp(KeyU));
        InputProcessingResult unlock = processor.Process(KeyDown(VirtualKeys.Return));

        Assert.Equal(InputProcessingTransition.UnlockRequested, unlock.Transition);
        Assert.True(processor.IsReleaseDraining);
        Assert.False(processor.AreAllInputsReleased);

        InputProcessingResult released =
            processor.Process(KeyUp(VirtualKeys.Return));
        Assert.Equal(
            InputProcessingTransition.ReleaseDrainCompleted,
            released.Transition);
        Assert.True(processor.AreAllInputsReleased);
        Assert.All(converter.SeenLayouts, layout => Assert.Equal(CapturedLayout, layout));
    }

    [Fact]
    public void ShiftAndCapsLockAreCombinedForLetterCase()
    {
        var processor = CreateProcessor("a", new TestCharacterConverter());
        TypeColon(processor);

        processor.Process(KeyDown(VirtualKeys.Capital));
        processor.Process(KeyUp(VirtualKeys.Capital));
        processor.Process(KeyDown(VirtualKeys.LShift));
        processor.Process(KeyDown(KeyA));

        Assert.Equal("a", processor.CommandSnapshot.Buffer);
    }

    [Fact]
    public void ShiftProducesPrintableSymbol()
    {
        var processor = CreateProcessor("!", new TestCharacterConverter());
        TypeColon(processor);

        processor.Process(KeyDown(VirtualKeys.LShift));
        processor.Process(KeyDown(KeyD1));
        processor.Process(KeyUp(KeyD1));
        processor.Process(KeyUp(VirtualKeys.LShift));
        processor.Process(KeyDown(VirtualKeys.Return));

        Assert.True(processor.IsReleaseDraining);
    }

    [Fact]
    public void NumLockToggleIsMaintainedLogically()
    {
        var processor = CreateProcessor(
            "1",
            new TestCharacterConverter(),
            new KeyboardToggleState(false, true));
        TypeColon(processor);

        processor.Process(KeyDown(KeyNumpad1));
        processor.Process(KeyUp(KeyNumpad1));

        Assert.Equal("1", processor.CommandSnapshot.Buffer);
    }

    [Fact]
    public void RepeatedKeyDownEventsProduceRepeatedCharacters()
    {
        var processor = CreateProcessor("uu", new TestCharacterConverter());
        TypeColon(processor);

        processor.Process(KeyDown(KeyU));
        processor.Process(KeyDown(KeyU));

        Assert.Equal("uu", processor.CommandSnapshot.Buffer);
    }

    [Fact]
    public void BackspaceEscapeAndIncorrectEnterDriveCommandState()
    {
        var processor = CreateProcessor("u", new TestCharacterConverter());
        TypeColon(processor);
        processor.Process(KeyDown(KeyA));

        processor.Process(KeyDown(VirtualKeys.Back));
        Assert.Empty(processor.CommandSnapshot.Buffer);

        processor.Process(KeyDown(KeyA));
        processor.Process(KeyDown(VirtualKeys.Return));
        Assert.True(processor.CommandSnapshot.IsVisible);
        Assert.Empty(processor.CommandSnapshot.Buffer);
        Assert.NotNull(processor.CommandSnapshot.ErrorMessage);

        processor.Process(KeyUp(VirtualKeys.Return));
        processor.Process(KeyDown(VirtualKeys.Escape));
        Assert.False(processor.CommandSnapshot.IsVisible);
        Assert.Null(processor.CommandSnapshot.ErrorMessage);
    }

    [Fact]
    public void InjectedKeyboardAndMouseEventsAreIgnored()
    {
        var processor = CreateProcessor("u", new TestCharacterConverter());
        TypeColon(processor);

        processor.Process(KeyDown(KeyU) with { IsInjected = true });
        processor.Process(
            new RawMouseButtonEvent(
                MouseButton.Left,
                MouseButtonEventKind.ButtonDown,
                true,
                0));

        Assert.Empty(processor.CommandSnapshot.Buffer);
        Assert.True(processor.AreAllInputsReleased);
    }

    [Fact]
    public void UnlockWaitsForEveryPhysicalKeyAndMouseButtonRelease()
    {
        var processor = CreateProcessor("u", new TestCharacterConverter());
        TypeColon(processor);
        processor.Process(KeyDown(KeyU));
        processor.Process(KeyUp(KeyU));
        processor.Process(
            new RawMouseButtonEvent(
                MouseButton.Left,
                MouseButtonEventKind.ButtonDown,
                false,
                0));

        Assert.Equal(
            InputProcessingTransition.UnlockRequested,
            processor.Process(KeyDown(VirtualKeys.Return)).Transition);
        Assert.Equal(
            InputProcessingTransition.None,
            processor.Process(KeyUp(VirtualKeys.Return)).Transition);

        Assert.Equal(
            InputProcessingTransition.None,
            processor.Process(
                new RawMouseButtonEvent(
                    MouseButton.Left,
                    MouseButtonEventKind.ButtonUp,
                    true,
                    0)).Transition);
        Assert.False(processor.AreAllInputsReleased);

        Assert.Equal(
            InputProcessingTransition.ReleaseDrainCompleted,
            processor.Process(
                new RawMouseButtonEvent(
                    MouseButton.Left,
                    MouseButtonEventKind.ButtonUp,
                    false,
                    0)).Transition);
    }

    [Fact]
    public void SerializedResetClearsStalePressedStateAndCompletesDrain()
    {
        var processor = CreateProcessor("u", new TestCharacterConverter());
        TypeColon(processor);
        processor.Process(KeyDown(KeyU));
        processor.Process(KeyUp(KeyU));
        processor.Process(KeyDown(VirtualKeys.Return));

        InputProcessingResult reset = processor.Process(
            RawInputEvent.ResetState(new KeyboardToggleState(false, false)));

        Assert.Equal(
            InputProcessingTransition.ReleaseDrainCompleted,
            reset.Transition);
        Assert.True(processor.AreAllInputsReleased);
    }

    [Fact]
    public void SerializedResetPreservesStillHeldPhysicalInputs()
    {
        var processor = CreateProcessor("u", new TestCharacterConverter());
        TypeColon(processor);
        processor.Process(KeyDown(KeyU));
        processor.Process(KeyUp(KeyU));
        processor.Process(KeyDown(VirtualKeys.Return));

        InputProcessingResult reset = processor.Process(
            RawInputEvent.ResetState(
                new KeyboardToggleState(false, false),
                pressedKeys: [KeyA],
                pressedMouseButtons: [MouseButton.X1]));

        Assert.Equal(InputProcessingTransition.None, reset.Transition);
        Assert.False(processor.AreAllInputsReleased);
        Assert.Equal(
            InputProcessingTransition.None,
            processor.Process(KeyUp(KeyA)).Transition);
        Assert.Equal(
            InputProcessingTransition.ReleaseDrainCompleted,
            processor.Process(
                new RawMouseButtonEvent(
                    MouseButton.X1,
                    MouseButtonEventKind.ButtonUp,
                    false,
                    0)).Transition);
    }

    [Fact]
    public async Task BoundedQueueOverflowFailsOpenAndRejectsEvent()
    {
        using var allowHandlerToFinish = new ManualResetEventSlim();
        using var handlerStarted = new ManualResetEventSlim();
        Exception? failOpenException = null;
        var queue = new BoundedInputEventQueue(
            capacity: 1,
            _ =>
            {
                handlerStarted.Set();
                allowHandlerToFinish.Wait(TimeSpan.FromSeconds(2));
            },
            exception => failOpenException = exception);

        Assert.True(queue.TryEnqueue(
            RawInputEvent.ResetState(new KeyboardToggleState(false, false))));
        Assert.True(handlerStarted.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(queue.TryEnqueue(
            RawInputEvent.ResetState(new KeyboardToggleState(true, false))));

        bool accepted = queue.TryEnqueue(
            RawInputEvent.ResetState(new KeyboardToggleState(false, true)));

        Assert.False(accepted);
        Assert.IsType<HookQueueOverflowException>(failOpenException);
        allowHandlerToFinish.Set();
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task HandlerExceptionFailsOpenAndCompletesConsumer()
    {
        var expected = new InvalidOperationException("handler failed");
        var failOpen = new TaskCompletionSource<Exception>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new BoundedInputEventQueue(
            capacity: 1,
            _ => throw expected,
            exception => failOpen.TrySetResult(exception));

        Assert.True(queue.TryEnqueue(
            RawInputEvent.ResetState(new KeyboardToggleState(false, false))));

        Assert.Same(
            expected,
            await failOpen.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(queue.Completion.IsCompletedSuccessfully);
        Assert.False(queue.TryEnqueue(
            RawInputEvent.ResetState(new KeyboardToggleState(false, false))));
    }

    [Fact]
    public async Task NormalCompletionWinningEnqueueRaceDoesNotReportOverflow()
    {
        using var acceptanceChecked = new ManualResetEventSlim();
        using var allowWrite = new ManualResetEventSlim();
        Exception? failOpenException = null;
        var queue = new BoundedInputEventQueue(
            capacity: 1,
            _ => { },
            exception => failOpenException = exception);
        RawInputEvent input =
            RawInputEvent.ResetState(new KeyboardToggleState(false, false));

        Task<bool> enqueue = Task.Run(
            () => queue.TryEnqueueAfterAcceptanceCheckForTesting(
                input,
                () =>
                {
                    acceptanceChecked.Set();
                    allowWrite.Wait(TimeSpan.FromSeconds(2));
                }));
        Assert.True(acceptanceChecked.Wait(TimeSpan.FromSeconds(2)));

        queue.Complete();
        allowWrite.Set();

        Assert.False(await enqueue.WaitAsync(TimeSpan.FromSeconds(2)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(failOpenException);
    }

    [Fact]
    public void FailedQuitPostCanBeRetriedAfterBlockingWasDisabled()
    {
        bool blocking = true;
        int completedInputCount = 0;
        int postAttempts = 0;
        var stop = new HookStopCoordinator(
            () => blocking = false,
            () => completedInputCount++,
            _ =>
            {
                postAttempts++;
                return false;
            });

        Assert.False(stop.Request(42));
        Assert.False(blocking);
        Assert.Equal(1, completedInputCount);

        Assert.False(stop.Request(42));
        Assert.Equal(2, postAttempts);
        Assert.Equal(1, completedInputCount);
    }

    [Fact]
    public void DeadKeyTranslationUsesTheSpacingCharacter()
    {
        Assert.True(
            NativeKeyboardCharacterConverter.TrySelectCharacter(
                conversionResult: -1,
                convertedText: "^",
                out char character));
        Assert.Equal('^', character);
    }

    private static InputProcessor CreateProcessor(
        string unlockString,
        IKeyboardCharacterConverter converter,
        KeyboardToggleState toggles = default) =>
        new(unlockString, CapturedLayout, toggles, converter);

    private static void TypeColon(InputProcessor processor)
    {
        processor.Process(KeyDown(VirtualKeys.LShift));
        processor.Process(KeyDown(KeyOemSemicolon));
        processor.Process(KeyUp(KeyOemSemicolon));
        processor.Process(KeyUp(VirtualKeys.LShift));
    }

    private static RawKeyboardEvent KeyDown(uint key) =>
        new(key, key, KeyboardEventKind.KeyDown, false, false, false, 0);

    private static RawKeyboardEvent KeyDown(int key) => KeyDown((uint)key);

    private static RawKeyboardEvent KeyUp(uint key) =>
        new(key, key, KeyboardEventKind.KeyUp, false, false, false, 0);

    private static RawKeyboardEvent KeyUp(int key) => KeyUp((uint)key);

    private sealed class TestCharacterConverter : IKeyboardCharacterConverter
    {
        internal List<nint> SeenLayouts { get; } = [];

        public bool TryConvert(
            RawKeyboardEvent input,
            ReadOnlyMemory<byte> keyboardState,
            nint keyboardLayout,
            out char character)
        {
            SeenLayouts.Add(keyboardLayout);
            ReadOnlySpan<byte> state = keyboardState.Span;
            bool shift = IsDown(state, VirtualKeys.Shift);
            bool capsLock = IsToggled(state, VirtualKeys.Capital);

            character = input.VirtualKey switch
            {
                KeyOemSemicolon => shift ? ':' : ';',
                KeyU => shift ^ capsLock ? 'U' : 'u',
                KeyA => shift ^ capsLock ? 'A' : 'a',
                KeyD1 => shift ? '!' : '1',
                KeyNumpad1 when IsToggled(state, VirtualKeys.NumLock) => '1',
                _ => default,
            };
            return character != default;
        }

        private static bool IsDown(ReadOnlySpan<byte> state, int key) =>
            (state[key] & 0x80) != 0;

        private static bool IsToggled(ReadOnlySpan<byte> state, int key) =>
            (state[key] & 0x01) != 0;
    }
}
