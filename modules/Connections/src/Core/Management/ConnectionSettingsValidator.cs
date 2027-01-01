using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Management;

internal static class ConnectionSettingsValidator
{
    /// <summary>
    /// Settings hold non-secret configuration only (#3138). Every key must be declared, either as a setting of the
    /// connection type or as a non-sensitive field of the authentication scheme, so a credential cannot hide under a
    /// made-up key, and no URL-valued setting may carry user info (<c>https://user:pass@host</c>). Settings are returned
    /// unredacted to every <c>workflows/design:read</c> holder, so secrets belong in secret fields.
    /// </summary>
    public static void Validate(IConnectionTypeProvider type, IAuthenticationSchemeProvider scheme, IDictionary<string, string> settings)
    {
        if (settings is null)
            throw new ArgumentException("Connection settings cannot be null.", nameof(settings));

        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        declared.UnionWith(type.Descriptor.Settings.Select(field => field.Name));
        declared.UnionWith(scheme.Descriptor.Fields.Where(field => !field.Sensitive).Select(field => field.Name));

        foreach (var (key, value) in settings)
        {
            if (string.IsNullOrWhiteSpace(key) || !declared.Contains(key))
            {
                throw new ArgumentException(
                    $"Setting '{key}' is not declared by connection type '{type.Descriptor.Name}' with scheme '{scheme.Descriptor.Name}'. " +
                    $"Declared settings: {string.Join(", ", declared.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))}. " +
                    "Credentials belong in secret fields, not in settings.",
                    nameof(settings));
            }

            if (CarriesUrlCredentials(value))
            {
                throw new ArgumentException(
                    $"Setting '{key}' is a URL with embedded credentials (user info). Remove the credentials from the URL and put them in a secret field.",
                    nameof(settings));
            }
        }

        if (!string.Equals(type.Descriptor.Name, ConnectionTypeNames.Http, StringComparison.OrdinalIgnoreCase))
            return;

        var hasBaseUrl = settings.TryGetValue(HttpConnectionSettingKeys.BaseUrl, out var baseUrl) && !string.IsNullOrWhiteSpace(baseUrl);
        var hasHosts = settings.TryGetValue(HttpConnectionSettingKeys.AllowedHosts, out var hosts) && !string.IsNullOrWhiteSpace(hosts);
        if (!hasBaseUrl && !hasHosts)
        {
            throw new ArgumentException(
                "An http connection requires at least one of baseUrl or allowedHosts.",
                nameof(settings));
        }
    }

    /// <summary>
    /// True when the value is an absolute URL whose authority carries user info. A value that is not a URL (a host
    /// list, a flag, a header name) never matches.
    /// </summary>
    private static bool CarriesUrlCredentials(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Contains('@')
        && value.Contains("://", StringComparison.Ordinal)
        && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && !string.IsNullOrEmpty(uri.UserInfo);
}
