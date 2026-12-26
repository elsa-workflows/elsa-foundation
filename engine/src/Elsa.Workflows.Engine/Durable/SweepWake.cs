using System.Threading.Channels;

namespace Elsa.Workflows.Engine.Durable;

internal enum SweepReason { Stopped, Tick, Hint }

/// <summary>Wakes a loop on a hint, and at least once per poll.</summary>
internal sealed class SweepWake(TimeSpan poll) : IDisposable
{
    private readonly PeriodicTimer _timer = new(poll);
    private readonly Channel<byte> _hint = Channel.CreateBounded<byte>(new BoundedChannelOptions(1) { SingleReader = true });
    private Task<bool>? _nextTick;
    private Task<bool>? _nextHint;

    internal void Signal() => _hint.Writer.TryWrite(0);

    // Keep the losing wait until the next pass. Traffic can advance a sweep without rearming its periodic fallback.
    internal async Task<SweepReason> WaitAsync(CancellationToken stop)
    {
        _nextTick ??= _timer.WaitForNextTickAsync(stop).AsTask();
        _nextHint ??= _hint.Reader.WaitToReadAsync(stop).AsTask();
        await Task.WhenAny(_nextTick, _nextHint);
        var reason = SweepReason.Hint;
        if (_nextTick.IsCompleted)
        {
            if (!await _nextTick) return SweepReason.Stopped;
            _nextTick = null;
            reason = SweepReason.Tick;
        }
        if (_nextHint.IsCompleted)
        {
            if (!await _nextHint) return SweepReason.Stopped;
            _hint.Reader.TryRead(out _);
            _nextHint = null;
        }
        return reason;
    }

    public void Dispose()
    {
        _timer.Dispose();
        _hint.Writer.TryComplete();
    }
}
