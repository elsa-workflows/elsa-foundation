namespace Elsa.AI.Core.Policy;

/// <summary>Preview: the outcome of a session policy operation and, when known to the caller, the current state.</summary>
public sealed record AssistantSessionPolicyResult(AssistantSessionPolicyOutcome Outcome, AssistantSessionPolicyState? State)
{
    public bool Succeeded => Outcome == AssistantSessionPolicyOutcome.Succeeded;
}

/// <summary>Preview: the explicit disposition of a session policy read or conditional change.</summary>
public enum AssistantSessionPolicyOutcome
{
    /// <summary>The returned state is authoritative. An unchanged idle request acknowledges the current revision.</summary>
    Succeeded,
    /// <summary>The expected revision is not current. Nothing changed; the current state is returned for reconciliation.</summary>
    StaleRevision,
    /// <summary>Admitted work owns the current policy. Nothing changed; the current state is returned.</summary>
    Busy,
    /// <summary>The requested autonomy mode is not a defined mode. Nothing changed.</summary>
    InvalidMode,
    /// <summary>The session is closed or expired. Nothing changed.</summary>
    SessionClosed,
    /// <summary>The session is missing or is not owned by the actor and tenant. Nothing changed.</summary>
    NotFound,
    /// <summary>The installed session/lifecycle services cannot change policy atomically. Nothing changed.</summary>
    Unsupported
}

/// <summary>
/// Preview: a session's acknowledged policy and the owner's monotonically increasing revision of it.
/// The public wire shape is the session-policy response, never this domain record.
/// </summary>
public sealed record AssistantSessionPolicyState(AssistantPolicy Policy, long Revision);

/// <summary>
/// Preview: an autonomy-only conditional change. Only <see cref="AssistantPolicy.AutonomyMode"/> can change;
/// the requested mode is clamped to the current ceiling and every other policy field survives.
/// </summary>
/// <param name="ExpectedRevision">The policy revision the caller last observed; a different current revision is a conflict.</param>
public sealed record AssistantSessionAutonomyChangeRequest(
    string SessionId,
    string ActorId,
    string TenantId,
    AssistantAutonomyMode RequestedMode,
    long ExpectedRevision);
