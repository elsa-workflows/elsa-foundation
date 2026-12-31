using System.Globalization;
using System.Net.Http.Headers;

namespace Elsa.Integrations.Sdk.Delivery;

/// <summary>
/// Bounds the wait between attempts. The connector decides whether a request is safe to repeat.
/// </summary>
public sealed class ConnectorRetryPolicy(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    /// <summary>Total attempts, including the first send.</summary>
    public int MaxAttempts
    {
        get;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(MaxAttempts));
    } = 3;

    /// <summary>Maximum cumulative delay for a single request.</summary>
    public TimeSpan MaxTotalWait
    {
        get;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(MaxTotalWait));
    } = TimeSpan.FromMinutes(1);

    /// <summary>Maximum delay for a single retry, up to the timer limit of 4,294,967,294 milliseconds.</summary>
    public TimeSpan MaxRetryAfter
    {
        get;
        init => field = value >= TimeSpan.Zero && value.TotalMilliseconds <= uint.MaxValue - 1
            ? value
            : throw new ArgumentOutOfRangeException(nameof(MaxRetryAfter));
    } = TimeSpan.FromSeconds(30);

    /// <summary>Delay when the service supplies no usable Retry-After header.</summary>
    public TimeSpan DefaultRetryAfter
    {
        get;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(DefaultRetryAfter));
    } = TimeSpan.FromSeconds(1);

    /// <summary>Reads a delta or absolute date while the response is still available.</summary>
    public TimeSpan GetDelay(HttpResponseHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        var delay = headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - _clock.GetUtcNow(),
            _ => ReadSeconds(headers) ?? DefaultRetryAfter
        };

        if (delay <= TimeSpan.Zero)
            return TimeSpan.Zero;
        return delay > MaxRetryAfter ? MaxRetryAfter : delay;
    }

    /// <summary>Waits on the same clock used to interpret the service's retry deadline.</summary>
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, MaxRetryAfter);
        return Task.Delay(delay, _clock, cancellationToken);
    }

    private static TimeSpan? ReadSeconds(HttpResponseHeaders headers) =>
        headers.TryGetValues("Retry-After", out var values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
        && seconds >= 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
}
