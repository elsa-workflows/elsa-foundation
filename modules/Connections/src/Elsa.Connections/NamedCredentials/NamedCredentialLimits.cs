using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Types;
using Microsoft.Extensions.Configuration;

namespace Elsa.Connections.NamedCredentials;

/// <summary>
/// Limits, in the host's settings, where a named credential may be sent and which tenants may use it. The credential
/// belongs to the host, while a tenant's user chooses the destination, so one without a list of hosts is refused.
/// </summary>
internal sealed class NamedCredentialLimits(IConfiguration? configuration = null)
{
    /// <summary>Why this tenant may not send the credential to these destinations, or null when it may.</summary>
    public string? Refusal(string credentialName, string tenantId, CredentialDestinations destinations)
    {
        var section = configuration?.GetSection($"{NamedCredentialOptionKeys.SectionName}:{credentialName}");
        if (section is null || Values(section.GetSection(NamedCredentialOptionKeys.AllowedHosts)) is not { Length: > 0 } allowedHosts)
            return $"Named credential '{credentialName}' lists no {NamedCredentialOptionKeys.AllowedHosts} in the settings of the host, so it cannot be used.";

        // An empty list exists too: it allows no tenant.
        var tenants = section.GetSection(NamedCredentialOptionKeys.Tenants);
        if (tenants.Exists() && !Values(tenants).Contains(tenantId, StringComparer.Ordinal))
            return $"Named credential '{credentialName}' is not available to this tenant.";

        if (!new AllowedHostsPolicy(AllowedHostsPolicy.FixedKind, allowedHosts).Covers(destinations.Hosts))
            return $"Named credential '{credentialName}' may not be sent to every host of this connection: {string.Join(", ", destinations.Hosts.Hosts.Distinct(StringComparer.OrdinalIgnoreCase))}.";

        if (destinations.AllowInsecureHttp && !(bool.TryParse(section[NamedCredentialOptionKeys.AllowInsecureHttp], out var allowed) && allowed))
            return $"Named credential '{credentialName}' may be sent over HTTPS only, and this connection allows HTTP.";

        return null;
    }

    private static string[] Values(IConfigurationSection list) =>
        [..list.GetChildren().Select(item => item.Value).OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value))];
}
