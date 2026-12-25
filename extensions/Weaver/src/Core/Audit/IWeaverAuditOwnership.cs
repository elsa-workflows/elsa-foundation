
namespace Elsa.Weaver.Core.Audit;

/// <summary>
/// Preview: the session owner's authoritative actor/tenant association for a session's
/// audit records. The session owner associates a session before it emits any record for it.
/// </summary>
public interface IWeaverAuditOwnership
{
    /// <summary>
    /// Associates a session with its owner. The first association wins: repeating it returns true, and a
    /// conflicting actor or tenant returns false without changing it.
    /// </summary>
    Task<bool> AssociateAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default);
}
