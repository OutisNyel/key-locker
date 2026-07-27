using KeyLocker.Core;
using Xunit;

namespace KeyLocker.Tests;

public sealed class UnlockCommandStateMachineTests
{
    [Fact]
    public void CharacterInput_IsIgnoredUntilColonOpensTheCommandLine()
    {
        var stateMachine = new UnlockCommandStateMachine("u");

        Assert.Equal(
            UnlockCommandTransition.None,
            stateMachine.HandleCharacter('x'));
        Assert.Equal(
            UnlockCommandTransition.StateChanged,
            stateMachine.HandleCharacter(':'));

        Assert.True(stateMachine.Snapshot.IsVisible);
        Assert.Empty(stateMachine.Snapshot.Buffer);
    }

    [Fact]
    public void ColonWhileVisible_IsAddedToTheBuffer()
    {
        var stateMachine = Open(new UnlockCommandStateMachine(":u"));

        stateMachine.HandleCharacter(':');
        stateMachine.HandleCharacter('u');

        Assert.Equal(":u", stateMachine.Snapshot.Buffer);
        Assert.Equal(
            UnlockCommandTransition.Unlocked,
            stateMachine.HandleEnter());
    }

    [Fact]
    public void CommandLine_IgnoresWhitespaceOutsideTheConfiguredAsciiRange()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));

        Assert.Equal(
            UnlockCommandTransition.None,
            stateMachine.HandleCharacter(' '));
        Assert.Empty(stateMachine.Snapshot.Buffer);
    }

    [Fact]
    public void Enter_UsesAnExactOrdinalCaseSensitiveMatch()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));
        stateMachine.HandleCharacter('U');

        var wrongResult = stateMachine.HandleEnter();

        Assert.Equal(UnlockCommandTransition.StateChanged, wrongResult);
        Assert.True(stateMachine.Snapshot.IsVisible);
        Assert.Empty(stateMachine.Snapshot.Buffer);
        Assert.Equal(
            UnlockCommandStateMachine.IncorrectUnlockStringMessage,
            stateMachine.Snapshot.ErrorMessage);

        stateMachine.HandleCharacter('u');

        Assert.Null(stateMachine.Snapshot.ErrorMessage);
        Assert.Equal(
            UnlockCommandTransition.Unlocked,
            stateMachine.HandleEnter());
        Assert.False(stateMachine.Snapshot.IsVisible);
    }

    [Fact]
    public void Backspace_RemovesTheLastCharacter()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("ac"));
        stateMachine.HandleCharacter('a');
        stateMachine.HandleCharacter('b');
        stateMachine.HandleCharacter('c');

        var result = stateMachine.HandleBackspace();

        Assert.Equal(UnlockCommandTransition.StateChanged, result);
        Assert.Equal("ab", stateMachine.Snapshot.Buffer);
    }

    [Fact]
    public void Escape_ClearsAndHidesTheCommandLine()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));
        stateMachine.HandleCharacter('x');

        var result = stateMachine.HandleEscape();

        Assert.Equal(UnlockCommandTransition.StateChanged, result);
        Assert.False(stateMachine.Snapshot.IsVisible);
        Assert.Empty(stateMachine.Snapshot.Buffer);
        Assert.Null(stateMachine.Snapshot.ErrorMessage);
    }

    [Fact]
    public void VisibleCommandLine_AcceptsVisibleAsciiAndRejectsWhitespace()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));

        stateMachine.HandleCharacter(' ');
        stateMachine.HandleCharacter('!');
        stateMachine.HandleCharacter('~');
        var ignored = stateMachine.HandleCharacter('\t');

        Assert.Equal("!~", stateMachine.Snapshot.Buffer);
        Assert.Equal(UnlockCommandTransition.None, ignored);
    }

    [Fact]
    public void InputIsCappedAtSixtyFourCharacters()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));

        for (var index = 0; index < 65; index++)
        {
            stateMachine.HandleCharacter('x');
        }

        Assert.Equal(64, stateMachine.Snapshot.Buffer.Length);
    }

    [Fact]
    public void RepeatedCharacterEvents_AreKept()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("aaa"));

        stateMachine.HandleCharacter('a');
        stateMachine.HandleCharacter('a');
        stateMachine.HandleCharacter('a');

        Assert.Equal("aaa", stateMachine.Snapshot.Buffer);
        Assert.Equal(
            UnlockCommandTransition.Unlocked,
            stateMachine.HandleEnter());
    }

    [Fact]
    public void WrongAttempt_CanExposeAndDismissAnErrorSnapshot()
    {
        var stateMachine = Open(new UnlockCommandStateMachine("u"));
        stateMachine.HandleCharacter('x');
        stateMachine.HandleEnter();

        var result = stateMachine.DismissError();

        Assert.Equal(UnlockCommandTransition.StateChanged, result);
        Assert.True(stateMachine.Snapshot.IsVisible);
        Assert.Null(stateMachine.Snapshot.ErrorMessage);
    }

    [Fact]
    public void SpecialKeysWhileHidden_AreIgnored()
    {
        var stateMachine = new UnlockCommandStateMachine("u");

        Assert.Equal(UnlockCommandTransition.None, stateMachine.HandleBackspace());
        Assert.Equal(UnlockCommandTransition.None, stateMachine.HandleEscape());
        Assert.Equal(UnlockCommandTransition.None, stateMachine.HandleEnter());
        Assert.Equal(UnlockCommandTransition.None, stateMachine.DismissError());
    }

    private static UnlockCommandStateMachine Open(UnlockCommandStateMachine stateMachine)
    {
        stateMachine.HandleCharacter(':');
        return stateMachine;
    }
}
