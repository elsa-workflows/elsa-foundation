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
/// <param name="Call">The changed call, as it was before the change.</param>
public sealed record CallChange(CallChangeStatus Status, WaitingCall? Call = null);

public enum CallChangeStatus
{
    /// <summary>There is no such call, or its workflow has its result already.</summary>
    NotFound,

    /// <summary>The call is under way or has a result.</summary>
    NotWaiting,

    Changed
}
