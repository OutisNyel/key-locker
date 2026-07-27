using System.Threading.Channels;

namespace KeyLocker.Input;

/// <summary>
/// Pure-managed boundary between the time-sensitive hook callbacks and the
/// input parser. Inability to accept or process an event is always fail-open.
/// </summary>
internal sealed class BoundedInputEventQueue
{
    private readonly Channel<RawInputEvent> _channel;
    private readonly Action<RawInputEvent> _handler;
    private readonly Action<Exception> _failOpen;
    private readonly Task _consumer;
    private int _accepting = 1;
    private int _failureSignaled;

    internal BoundedInputEventQueue(
        int capacity,
        Action<RawInputEvent> handler,
        Action<Exception> failOpen)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _failOpen = failOpen ?? throw new ArgumentNullException(nameof(failOpen));
        _channel = Channel.CreateBounded<RawInputEvent>(
            new BoundedChannelOptions(capacity)
            {
                AllowSynchronousContinuations = false,
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        _consumer = Task.Run(ConsumeAsync);
    }

    internal Task Completion => _consumer;

    internal bool TryEnqueue(RawInputEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Volatile.Read(ref _accepting) == 0)
        {
            return false;
        }

        return TryWriteOrFail(input);
    }

    internal bool TryEnqueueAfterAcceptanceCheckForTesting(
        RawInputEvent input,
        Action afterAcceptanceCheck)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(afterAcceptanceCheck);
        if (Volatile.Read(ref _accepting) == 0)
        {
            return false;
        }

        afterAcceptanceCheck();
        return TryWriteOrFail(input);
    }

    private bool TryWriteOrFail(RawInputEvent input)
    {
        if (_channel.Writer.TryWrite(input))
        {
            return true;
        }

        // Complete() publishes _accepting=0 before closing the writer. The CAS
        // makes normal completion win cleanly even if it happens between the
        // caller's first state check and TryWrite.
        if (Interlocked.CompareExchange(ref _accepting, 0, 1) == 1)
        {
            SignalFailureCore(new HookQueueOverflowException());
        }

        return false;
    }

    internal void Complete()
    {
        Interlocked.Exchange(ref _accepting, 0);
        _channel.Writer.TryComplete();
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (RawInputEvent input in _channel.Reader.ReadAllAsync())
            {
                _handler(input);
            }
        }
        catch (Exception exception)
        {
            SignalFailure(exception);
        }
    }

    private void SignalFailure(Exception exception)
    {
        Interlocked.Exchange(ref _accepting, 0);
        SignalFailureCore(exception);
    }

    private void SignalFailureCore(Exception exception)
    {
        if (Interlocked.Exchange(ref _failureSignaled, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete(exception);
        try
        {
            _failOpen(exception);
        }
        catch
        {
            // Neither a native callback nor the consumer may fault outward
            // because a fail-open observer itself was defective.
        }
    }
}
