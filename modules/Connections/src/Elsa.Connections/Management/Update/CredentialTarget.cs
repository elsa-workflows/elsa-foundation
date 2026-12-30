using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Credentials;
using Elsa.Connections.Http;

namespace Elsa.Connections.Management.Update;

/// <summary>
/// Where a connection sends its credentials. An update that changes this for a credential bound from elsewhere needs the
/// bind-secret permission, or it could send that credential to another host.
/// </summary>
internal static class CredentialTarget
{
    public static bool Changes(ConnectionDocument document, IDictionary<string, string> nextSettings,
        IConnectionTypeProvider type, IAuthenticationSchemeProvider scheme)
    {
        var previous = new Dictionary<string, string>(document.Definition.Settings, StringComparer.OrdinalIgnoreCase);
        var next = new Dictionary<string, string>(nextSettings, StringComparer.OrdinalIgnoreCase);
        return document.Definition.SecretFields.Any(field => IsBoundFromElsewhere(field.Value) &&
            (!DestinationsEqual(Destinations(field.Key, previous), Destinations(field.Key, next)) ||
             // The destinations of a scheme that already uses plain HTTP elsewhere don't show that the requests start to.
             HttpConnectionHostGuard.AllowsInsecureHttp(previous) != HttpConnectionHostGuard.AllowsInsecureHttp(next)));

        CredentialDestinations Destinations(string fieldName, Dictionary<string, string> settings) =>
            ConnectionDestinations.Of(fieldName, type, scheme, settings);
    }

    private static bool IsBoundFromElsewhere(ConnectionSecretField field) =>
        !string.IsNullOrWhiteSpace(field.NamedCredentialName) || !string.IsNullOrWhiteSpace(field.SecretName) && !field.IsOwnedSecret;

    // Another port can be another service, so endpoints are compared by origin and not only by host.
    private static bool DestinationsEqual(CredentialDestinations previous, CredentialDestinations next) =>
        previous.AllowInsecureHttp == next.AllowInsecureHttp &&
        previous.Hosts.Hosts.SequenceEqual(next.Hosts.Hosts, StringComparer.OrdinalIgnoreCase) &&
        previous.Endpoints.Count == next.Endpoints.Count &&
        previous.Endpoints.Zip(next.Endpoints).All(pair => !HttpOrigin.IsCrossOrigin(pair.First, pair.Second));
}
