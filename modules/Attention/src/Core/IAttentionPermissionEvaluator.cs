namespace Elsa.Attention.Core;

/// <summary>
/// The host's permission check. Hosts share this assembly with the modules they load, so it can't refer to the
/// identity contracts itself (ADR 0067). The API supplies the identity service.
/// </summary>
public interface IAttentionPermissionEvaluator
{
    Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default);
}
