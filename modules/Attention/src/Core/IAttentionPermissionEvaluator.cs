namespace Elsa.Attention.Core;

/// <summary>
/// The host's permission check. This assembly is a Line A contract and may only refer to others of that line (ADR 0067),
/// so it can't name the identity contracts. The API adapts the identity service.
/// </summary>
public interface IAttentionPermissionEvaluator
{
    Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default);
}
