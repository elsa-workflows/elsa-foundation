using Elsa.Attention.Core;
using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Attention.Api;

/// <summary>Asks the same service as the endpoints, so a rule that denies the whole permission also hides the contributor's items.</summary>
internal sealed class IdentityAttentionPermissionEvaluator(IPermissionAuthorizationService authorization) : IAttentionPermissionEvaluator
{
    public async Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default)
    {
        var decision = await authorization.AuthorizeAsync(new PermissionEvaluationContext(caller.Principal, permission, caller.TenantId), cancellationToken);
        return decision.Succeeded;
    }
}
