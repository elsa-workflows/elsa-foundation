namespace Elsa.PacedCalls.Core;

/// <summary>What one external endpoint can take, and how its calls are retried. The limits hold over all workflows and hosts together.</summary>
public sealed record PacedEndpoint
{
    public const int MaxNameLength = 128;

    /// <summary>The name workflows send their calls to: letters, digits, '-', '_' and '.'.</summary>
    public required string Name { get; init; }

    /// <summary>How many calls may be under way at the same time.</summary>
    public int MaxParallelCalls { get; init; } = 1;

    /// <summary>The time between two starts: 100 ms allows 10 calls per second. Zero sets no limit.</summary>
    public TimeSpan MinInterval { get; init; }

    /// <summary>How long one call may take. After that its result is <see cref="CallResultKind.Unknown"/>. It also limits a health check, and a lookup together with the call after it.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether the endpoint treats a call with an id it has seen before as the same call. A call with an unknown result is
    /// sent again only then, or when it <see cref="CanLookUpCalls"/>. Otherwise it ends as
    /// <see cref="PacedCallOutcome.Unknown"/>, for a person to look into.
    /// </summary>
    public bool RecognizesRepeats { get; init; }

    /// <summary>Whether the handler is an <see cref="IPacedCallLookup"/>. <c>AddPacedEndpoint</c> sets this.</summary>
    public bool CanLookUpCalls { get; init; }

    /// <summary>Whether the handler is an <see cref="IPacedHealthCheck"/>. <c>AddPacedEndpoint</c> sets this.</summary>
    public bool HasHealthCheck { get; init; }

    /// <summary>Whether a call that may have arrived can be tried again without the endpoint acting on it twice.</summary>
    public bool CanRepeat => RecognizesRepeats || CanLookUpCalls;

    /// <summary>How long a failed call waits before its next attempt.</summary>
    public Backoff RetryDelay { get; init; } = new(TimeSpan.FromSeconds(5), 2, TimeSpan.FromMinutes(5));

    /// <summary>How many failed attempts a call may have. Test calls to a closed endpoint don't count.</summary>
    public int MaxAttempts { get; init; } = 10;

    /// <summary>How long a call may wait for an answer in total, outages included. A change holds for new calls.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(1);

    /// <summary>How many calls must fail in a row before the gate closes and the endpoint is only tested.</summary>
    public int FailuresBeforeClosing { get; init; } = 3;

    /// <summary>How long a closed gate waits before each test call or health check.</summary>
    public Backoff TestDelay { get; init; } = new(TimeSpan.FromSeconds(5), 2, TimeSpan.FromMinutes(5));
}
