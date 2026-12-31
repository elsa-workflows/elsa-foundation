using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Http;

namespace Elsa.Connections.Credentials;

/// <summary>Works out where a connection sends the credential in one of its fields.</summary>
internal static class ConnectionDestinations
{
    /// <param name="settings">The settings of the connection, whose keys ignore case.</param>
    public static CredentialDestinations Of(string fieldName, IConnectionTypeProvider type, IAuthenticationSchemeProvider? scheme,
        IReadOnlyDictionary<string, string> settings)
    {
        var requests = OfRequests(type, settings);
        return scheme?.DestinationsOf(fieldName, settings, requests) ?? requests;
    }

    public static CredentialDestinations OfRequests(IConnectionTypeProvider type, IReadOnlyDictionary<string, string> settings) =>
        new(type.ResolveHosts(settings), HttpConnectionHostGuard.AllowsInsecureHttp(settings), type.EndpointsOf(settings));
}
