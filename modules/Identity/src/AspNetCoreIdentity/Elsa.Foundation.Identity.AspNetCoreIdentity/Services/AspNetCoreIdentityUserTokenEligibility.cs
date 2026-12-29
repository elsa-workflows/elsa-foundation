using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.Services;

/// <summary>
/// Re-reads the user from the persisted Elsa IAM records: only an active user whose tenant membership, if there is one,
/// is active too may hold tokens. Password sign-in and cookie validation apply the same check, so a token is refused
/// exactly where a new sign-in would be.
/// The refresh endpoint is anonymous and binds no tenant, so the user's tenant is bound here the way cookie
/// validation binds it. A request already bound to another tenant cannot be crossed: that is no verdict on the user,
/// so it throws (the refresh fails, nothing is revoked) rather than answering "not eligible".
/// </summary>
internal sealed class AspNetCoreIdentityUserTokenEligibility(
    IUserStore users,
    ITenantMembershipStore memberships,
    IPersistenceAccessContextAccessor accessContextAccessor,
    IPersistenceAccessContextBinder accessContextBinder) : IUserTokenEligibility
{
    public async ValueTask<bool> IsEligibleAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var scope = new PersistenceScope(tenantId);
        if (accessContextAccessor.Current.Scope != scope)
        {
            try { accessContextBinder.Bind(PersistenceAccessContext.Scoped(scope)); }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException("The user's tenant does not match the request's persistence scope, so the user cannot be checked.", exception);
            }
        }

        var user = await users.FindAsync(tenantId, userId, cancellationToken);
        if (user is null || user.Id != userId || user.TenantId != tenantId || user.Status != UserStatus.Active)
            return false;

        var membership = await memberships.FindAsync(tenantId, userId, cancellationToken);
        return membership is null or { Status: TenantMembershipStatus.Active };
    }
}
