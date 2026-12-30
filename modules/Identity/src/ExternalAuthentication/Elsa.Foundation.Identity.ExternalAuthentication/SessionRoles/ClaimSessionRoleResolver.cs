using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.ExternalAuthentication.SessionRoles;

/// <summary>Follows <see cref="ExternalAuthenticationOptions.RoleMappings"/>.</summary>
internal sealed class ClaimSessionRoleResolver(IOptions<ExternalAuthenticationOptions> options, IRoleStore roles,
    ILogger<ClaimSessionRoleResolver> logger) : IExternalSessionRoleResolver
{
    public async ValueTask<ExternalSessionRoles> ResolveAsync(ExternalAdmissionContext context, CancellationToken cancellationToken = default)
    {
        // Whoever manages connections in Studio could point one with the same key at a provider of their own, and that
        // provider could send any role. So only a connection from the settings of the host counts.
        if (context.Connection.Source != ConnectionSource.Deployment) return ExternalSessionRoles.None;
        var mappings = options.Value.RoleMappings.Where(mapping => mapping.Connection == context.Connection.Record.Key).ToArray();
        if (mappings.Length == 0) return ExternalSessionRoles.None;

        var granted = new List<string>();
        foreach (var roleId in mappings.Where(mapping => context.Claims.Any(claim => claim.Type == mapping.ClaimType && claim.Value == mapping.Value))
                     .Select(mapping => mapping.RoleId).Distinct(StringComparer.Ordinal))
        {
            if (await roles.FindAsync(options.Value.TenantId, roleId, cancellationToken) is not null) granted.Add(roleId);
            else logger.LogWarning("The role mapping of connection '{ConnectionKey}' names role '{RoleId}', which does not exist, so it grants nothing.", context.Connection.Record.Key, roleId);
        }
        return new(granted, options.Value.MappedSessionLifetime);
    }
}
