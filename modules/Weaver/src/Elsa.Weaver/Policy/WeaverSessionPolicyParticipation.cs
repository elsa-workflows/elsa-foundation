using Elsa.Weaver.Core.Policy;
using Elsa.Weaver.Sessions;

namespace Elsa.Weaver.Policy;

/// <summary>
/// A default lifecycle service that acquires its claims from <see cref="PolicyOwner"/>. The owner is the concrete
/// default session service: it owns the session rows, so it is never replaced independently of them.
/// </summary>
internal interface IWeaverSessionPolicyParticipant
{
    /// <summary>The owner this instance and its claim-holding collaborators participate with, or null.</summary>
    InMemoryWeaverSessionService? PolicyOwner { get; }
}

internal static class WeaverSessionPolicyParticipation
{
    internal static InMemoryWeaverSessionService? SameOwner(InMemoryWeaverSessionService? owner, params object[] participants)
        => owner is not null && participants.All(participant => participant is IWeaverSessionPolicyParticipant candidate
            && ReferenceEquals(candidate.PolicyOwner, owner)) ? owner : null;
}

/// <summary>
/// An opaque, server-only ownership token on one session row. Identity is by reference: releasing an
/// old token never releases a successor. Never accepted from or emitted to transport or module payloads.
/// </summary>
internal sealed class WeaverSessionClaim
{
    internal WeaverSessionClaim(string sessionId, WeaverSessionClaimKind kind, WeaverSessionPolicyState state, DateTimeOffset? deadline)
    {
        SessionId = sessionId;
        Kind = kind;
        State = state;
        Deadline = deadline;
    }

    public string SessionId { get; }
    public WeaverSessionClaimKind Kind { get; }

    /// <summary>The policy snapshot and revision that govern the claimed work; read only after acquisition.</summary>
    public WeaverSessionPolicyState State { get; }

    // Mutated only under the owning row monitor.
    internal string? Key { get; set; }
    internal DateTimeOffset? Deadline { get; }
    internal bool Dispatched { get; set; }
    /// <summary>This process dispatched the proposal and its executor has not returned yet; only then is the lease renewed for it.</summary>
    internal bool Executing { get; set; }
}

/// <summary>The kinds of admitted work that own a session's current policy.</summary>
internal enum WeaverSessionClaimKind
{
    Prompt,
    Foreground,
    Preparation,
    Proposal,
    Pause
}
