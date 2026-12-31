namespace Elsa.PacedCalls.Core;

/// <summary>What waits for each endpoint, and what a person can do about it. It covers all hosts, for the tenant it was made for.</summary>
public interface IPacedCallBacklog
{
    /// <summary>Every endpoint that ever got a call, by name.</summary>
    Task<IReadOnlyList<EndpointBacklog>> GetEndpointsAsync(CancellationToken cancellationToken = default);

    /// <summary>The waiting calls of an endpoint, in the order they are due, or <c>null</c> when the endpoint never got a call.</summary>
    /// <param name="after">Where the page before this one ended.</param>
    Task<IReadOnlyList<WaitingCall>?> GetWaitingAsync(string endpoint, int count, WaitingCallPosition? after = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends no more calls and health checks to the endpoint. Calls under way finish. Calls that wait grow older, and give up
    /// when their time is over. Returns <c>false</c> when the endpoint never got a call.
    /// </summary>
    Task<bool> PauseAsync(string endpoint, CancellationToken cancellationToken = default);

    /// <summary>Goes on where <see cref="PauseAsync"/> stopped, with the limits of the endpoint. Returns <c>false</c> when the endpoint never got a call.</summary>
    Task<bool> ResumeAsync(string endpoint, CancellationToken cancellationToken = default);

    /// <summary>Makes a waiting call due now, with all its attempts ahead of it again. The gate still decides when it goes out.</summary>
    Task<CallChange> RetryNowAsync(string callId, CancellationToken cancellationToken = default);

    /// <summary>Ends a waiting call as <see cref="PacedCallOutcome.Rejected"/>, for the workflow to handle.</summary>
    Task<CallChange> RejectAsync(string callId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>What became of a change to a call.</summary>
public sealed record CallChange
{
    /// <summary>There is no such call, or its workflow has its result already.</summary>
    public static CallChange NotFound { get; } = new(CallChangeStatus.NotFound, null);

    /// <summary>The call is under way or has a result.</summary>
    public static CallChange NotWaiting { get; } = new(CallChangeStatus.NotWaiting, null);

    private CallChange(CallChangeStatus status, WaitingCall? call) => (Status, Call) = (status, call);

    public CallChangeStatus Status { get; }

    /// <summary>The call as it was before the change, or <c>null</c> when it didn't change.</summary>
    public WaitingCall? Call { get; }

    /// <param name="before">The call as it was before the change.</param>
    public static CallChange Changed(WaitingCall before) => new(CallChangeStatus.Changed, before);
}

public enum CallChangeStatus
{
    NotFound,
    NotWaiting,
    Changed
}
