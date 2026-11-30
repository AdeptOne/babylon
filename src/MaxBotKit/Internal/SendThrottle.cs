using System.Collections.Concurrent;

namespace MaxBotKit.Internal;

/// <summary>
/// Serializes outgoing sends per target (dialog/chat/channel) so the bot respects the
/// MAX platform limit of two messages per second to the same conversation.
/// Different targets never wait for each other.
/// </summary>
public sealed class SendThrottle
{
    private sealed record Slot(DateTimeOffset LastSentAt, SemaphoreSlim Gate);

    private readonly ConcurrentDictionary<string, Slot> _slots = new();
    private readonly TimeSpan _minInterval;
    private readonly bool _disabled;

    /// <summary>Creates the throttle from options.</summary>
    public SendThrottle(ThrottleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _disabled = options.Disabled || options.MinSendInterval <= TimeSpan.Zero;
        _minInterval = options.MinSendInterval;
    }

    /// <summary>A throttle that never waits (handy in tests and scripted sends).</summary>
    public static SendThrottle Disabled { get; } = new(new ThrottleOptions { Disabled = true });

    /// <summary>Awaits until sending to <paramref name="targetKey"/> is allowed.</summary>
    public async Task WaitAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        if (_disabled)
        {
            return;
        }

        var slot = _slots.GetOrAdd(targetKey, _ => new Slot(DateTimeOffset.MinValue, new SemaphoreSlim(1, 1)));
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            var wait = slot.LastSentAt + _minInterval - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            _slots[targetKey] = slot with { LastSentAt = DateTimeOffset.UtcNow };
        }
        finally
        {
            slot.Gate.Release();
        }
    }
}
