using System.Text.Json.Serialization;

namespace Elsa.PacedCalls.Core;

/// <summary>One call that waits for its turn, from the moment a workflow hands it over until it has an outcome.</summary>
public sealed record PacedCall
{
    // What a host needs besides the call or health check itself, to write the result down before another host takes over.
    internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long after its start a call or health check may still be sent. A host that stood still for longer drops the attempt, because the
    /// call could outlast its place and overlap with the next attempt.
    /// </summary>
    public static readonly TimeSpan LatestSend = SettleTime / 2;

    /// <summary>The wait before a result is offered to its workflow again.</summary>
    public static readonly TimeSpan HandBackInterval = TimeSpan.FromSeconds(2);

    /// <summary>Identifies the call for the endpoint too: every attempt carries the same id.</summary>
    public required string Id { get; init; }
    public required string Endpoint { get; init; }

    /// <summary>The workflow run that waits for the result.</summary>
    public required string RunId { get; init; }

    /// <summary>The wait in that run which the result resumes.</summary>
    public required string WaitId { get; init; }
    public required string Request { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the call gives up. It stands on the call itself, so it also holds when the endpoint is no longer set up.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    public PacedCallStatus Status { get; init; }

    /// <summary>When a waiting call may be sent, in this order, or when the result of a finished one is offered to its workflow.</summary>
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
        if (result.Kind == CallResultKind.Accepted) return Finish(now, PacedCallOutcome.Accepted, result.Reason, result.Response);
        if (result.Kind is CallResultKind.Rejected or CallResultKind.Invalid) return Finish(now, PacedCallOutcome.Rejected, result.Reason, result.Response);
        if (result.Kind == CallResultKind.Unknown && !endpoint.CanRepeat) return Finish(now, PacedCallOutcome.Unknown, result.Reason) with { MayHaveArrived = true };

        var failed = this with
        {
            FailedAttempts = IsTest ? FailedAttempts : FailedAttempts + 1,
            MayHaveArrived = MayHaveArrived || result.Kind == CallResultKind.Unknown,
            Reason = result.Reason
        };
        if (now >= ExpiresAt) return failed.GiveUpOnAge(now);
        return retries.DelayAfter(failed, endpoint) is { } delay
            ? failed with { Status = PacedCallStatus.Waiting, DueAt = now + delay, SlotUntil = null }
            : failed.GiveUp(now, $"Gave up after {failed.FailedAttempts} failed attempts. The last one: {result.Reason}");
    }

    /// <summary>Makes a waiting call due now, as if no attempt had failed. A call that is due already keeps its place.</summary>
    public PacedCall RetryNow(DateTimeOffset now) => this with { FailedAttempts = 0, DueAt = DueAt < now ? DueAt : now };

    /// <summary>Ends a waiting call because a person decided so.</summary>
    public PacedCall Reject(string reason, DateTimeOffset now) => Finish(now, PacedCallOutcome.Rejected, reason);

    /// <summary>Ends a waiting call that may have arrived already, at an endpoint that can't handle a repeat.</summary>
    public PacedCall StopWaiting(DateTimeOffset now) =>
        GiveUp(now, $"An earlier attempt may have arrived, and '{Endpoint}' can neither recognize nor look up a repeated call. The last attempt: {Reason}");

    /// <summary>Ends a call that waited too long. A call that is still under way lost its host, so it may have arrived.</summary>
    public PacedCall Expire(DateTimeOffset now) =>
        (this with { MayHaveArrived = MayHaveArrived || Status == PacedCallStatus.UnderWay }).GiveUpOnAge(now);

    /// <summary>For logs, so without the request and the response.</summary>
    public override string ToString() => $"Call {Id} to {Endpoint}: {Outcome?.ToString() ?? Status.ToString()}, attempt {Attempt}";

    private PacedCall GiveUpOnAge(DateTimeOffset now) =>
        GiveUp(now, $"Gave up after waiting {ExpiresAt - CreatedAt} for '{Endpoint}'. The last attempt: {Reason ?? "no result"}");

    private PacedCall GiveUp(DateTimeOffset now, string reason) =>
        Finish(now, MayHaveArrived ? PacedCallOutcome.Unknown : PacedCallOutcome.GaveUp, reason);

    private PacedCall Finish(DateTimeOffset now, PacedCallOutcome outcome, string? reason, string? response = null) => this with
    {
        Status = PacedCallStatus.Done, Outcome = outcome, Reason = reason, Response = response, SlotUntil = null,
        // The host that settles the call offers the result at once. This is for when it can't.
        DueAt = now + HandBackInterval
    };
}

public enum PacedCallStatus
{
    Waiting,
    UnderWay,
    Done
}

// Workflows compare the outcome by name.
[JsonConverter(typeof(JsonStringEnumConverter<PacedCallOutcome>))]
public enum PacedCallOutcome
{
    /// <summary>The endpoint did what was asked.</summary>
    Accepted,

    /// <summary>The endpoint refused the call, its handler did because the request can't be right, or a person did. With <see cref="PacedCall.MayHaveArrived"/> it refused a repeat, and may have acted on an earlier attempt.</summary>
    Rejected,

    /// <summary>The call ran out of attempts or time. The endpoint certainly did nothing with it.</summary>
    GaveUp,

    /// <summary>The endpoint may have acted on the call. A person has to find out.</summary>
    Unknown
}
