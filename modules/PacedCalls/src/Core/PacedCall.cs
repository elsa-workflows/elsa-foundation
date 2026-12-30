namespace Elsa.PacedCalls.Core;

/// <summary>One call that waits for its turn, from the moment a workflow hands it over until it has an outcome.</summary>
public sealed record PacedCall
{
    // What a host needs besides the call itself, to write the result down before another host takes the call for lost.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(10);

    /// <summary>Identifies the call for the endpoint too: every attempt carries the same id.</summary>
    public required string Id { get; init; }
    public required string Endpoint { get; init; }
    public required string Request { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    public PacedCallStatus Status { get; init; }

    /// <summary>When a waiting call may be sent. Calls go out in this order.</summary>
    public required DateTimeOffset DueAt { get; init; }

    /// <summary>How often the call was sent, test calls included.</summary>
    public int Attempt { get; init; }

    /// <summary>How many attempts failed, without test calls: those say something about the endpoint, not about this call.</summary>
    public int FailedAttempts { get; init; }

    /// <summary>Whether the last attempt was a test call to a closed endpoint.</summary>
    public bool IsTest { get; init; }

    /// <summary>Until when a call that is under way keeps its place, also when its host has stopped.</summary>
    public DateTimeOffset? SlotUntil { get; init; }

    /// <summary>Whether the result of any attempt was unknown, so the endpoint may have acted on the call.</summary>
    public bool MayHaveArrived { get; init; }

    public PacedCallOutcome? Outcome { get; init; }
    public string? Response { get; init; }

    /// <summary>Why the last attempt failed, or why the call has this outcome.</summary>
    public string? Reason { get; init; }

    public PacedCall Start(PacedEndpoint endpoint, bool isTest, DateTimeOffset now) => this with
    {
        Status = PacedCallStatus.UnderWay,
        Attempt = Attempt + 1,
        IsTest = isTest,
        SlotUntil = now + endpoint.CallTimeout + SettleTime
    };

    /// <summary>
    /// Whether the result of this attempt still counts. A late answer does until the call is sent again; a late failure
    /// changes nothing, because the call is waiting for its next attempt already.
    /// </summary>
    public bool CanSettle(int attempt, CallResult result) =>
        attempt == Attempt && (Status == PacedCallStatus.UnderWay || Status == PacedCallStatus.Waiting && result.IsAnswer);

    public PacedCall Settle(CallResult result, PacedEndpoint endpoint, IRetryRule retries, DateTimeOffset now)
    {
        if (result.Kind == CallResultKind.Accepted) return Finish(PacedCallOutcome.Accepted, result.Reason, result.Response);
        if (result.Kind == CallResultKind.Rejected) return Finish(PacedCallOutcome.Rejected, result.Reason, result.Response);
        if (result.Kind == CallResultKind.Unknown && !endpoint.RecognizesRepeats) return Finish(PacedCallOutcome.Unknown, result.Reason);

        var failed = this with
        {
            FailedAttempts = IsTest ? FailedAttempts : FailedAttempts + 1,
            MayHaveArrived = MayHaveArrived || result.Kind == CallResultKind.Unknown,
            Reason = result.Reason
        };
        if (failed.IsTooOld(endpoint, now)) return failed.GiveUpOnAge(endpoint);
        return retries.DelayAfter(failed, endpoint) is { } delay
            ? failed with { Status = PacedCallStatus.Waiting, DueAt = now + delay, SlotUntil = null }
            : failed.GiveUp($"Gave up after {failed.FailedAttempts} failed attempts. The last one: {result.Reason}");
    }

    /// <summary>Ends a call that may not be sent anymore, because it waited too long or because it may have arrived already.</summary>
    public PacedCall StopWaiting(PacedEndpoint endpoint, DateTimeOffset now) => IsTooOld(endpoint, now)
        ? GiveUpOnAge(endpoint)
        : GiveUp($"An earlier attempt may have arrived, and '{Endpoint}' doesn't recognize repeats. The last attempt: {Reason}");

    /// <summary>For logs, so without the request and the response.</summary>
    public override string ToString() => $"Call {Id} to {Endpoint}: {Outcome?.ToString() ?? Status.ToString()}, attempt {Attempt}";

    private bool IsTooOld(PacedEndpoint endpoint, DateTimeOffset now) => now >= CreatedAt + endpoint.MaxAge;

    private PacedCall GiveUpOnAge(PacedEndpoint endpoint) =>
        GiveUp($"Gave up after waiting {endpoint.MaxAge} for '{Endpoint}'. The last attempt: {Reason ?? "none was made"}");

    private PacedCall GiveUp(string reason) =>
        Finish(MayHaveArrived ? PacedCallOutcome.Unknown : PacedCallOutcome.GaveUp, reason);

    private PacedCall Finish(PacedCallOutcome outcome, string? reason, string? response = null) => this with
    {
        Status = PacedCallStatus.Done, Outcome = outcome, Reason = reason, Response = response, SlotUntil = null
    };
}

public enum PacedCallStatus
{
    Waiting,
    UnderWay,
    Done
}

public enum PacedCallOutcome
{
    /// <summary>The endpoint did what was asked.</summary>
    Accepted,

    /// <summary>The endpoint refused the call. With <see cref="PacedCall.MayHaveArrived"/> it refused a repeat, and may have acted on an earlier attempt.</summary>
    Rejected,

    /// <summary>The call ran out of attempts or time. The endpoint certainly did nothing with it.</summary>
    GaveUp,

    /// <summary>The endpoint may have acted on the call. A person has to find out.</summary>
    Unknown
}
