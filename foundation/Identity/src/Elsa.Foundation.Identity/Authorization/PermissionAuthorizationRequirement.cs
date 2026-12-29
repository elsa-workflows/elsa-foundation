using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace Elsa.Foundation.Identity.Authorization;

internal sealed record PermissionAuthorizationRequirement(string Permission) : IAuthorizationRequirement;

internal sealed record PermissionSetAuthorizationRequirement : IAuthorizationRequirement
{
    public PermissionSetAuthorizationRequirement(PermissionPolicyDescriptor policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.Mode is not (PermissionRequirementMode.Any or PermissionRequirementMode.All))
            throw new ArgumentOutOfRangeException(nameof(policy));

        Mode = policy.Mode;
        Permissions = policy.Permissions;
    }

    public PermissionRequirementMode Mode { get; }

    public IReadOnlyList<string> Permissions { get; }
}
