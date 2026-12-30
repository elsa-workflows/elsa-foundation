using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Http;

namespace Elsa.Connections.Credentials;

/// <summary>Works out where a connection sends the credential in one of its fields.</summary>
internal static class ConnectionDestinations
{
    public static CredentialDestinations Of(string fieldName, IConnectionTypeProvider type, IAuthenticationSchemeProvider scheme,
        IDictionary<string, string> settings)
    {
        var snapshot = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);
        return Of(fieldName, type.ResolveHosts(snapshot), scheme, snapshot);
    }

    public static CredentialDestinations Of(string fieldName, AllowedHostsPolicy hosts, IAuthenticationSchemeProvider? scheme,
        IReadOnlyDictionary<string, string> settings)
    {
        var requests = new CredentialDestinations(hosts, HttpConnectionHostGuard.AllowsInsecureHttp(settings));
        return scheme?.DestinationsOf(fieldName, settings, requests) ?? requests;
    }
}
