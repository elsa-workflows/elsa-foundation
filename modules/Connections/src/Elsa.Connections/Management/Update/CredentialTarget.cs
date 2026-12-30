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
        var previous = document.Definition.Settings;
        return document.Definition.SecretFields.Any(field => IsBoundFromElsewhere(field.Value) &&
            (!OriginsEqual(previous, nextSettings) || !DestinationsEqual(Destinations(field.Key, previous), Destinations(field.Key, nextSettings))));

        CredentialDestinations Destinations(string fieldName, IDictionary<string, string> settings) =>
            ConnectionDestinations.Of(fieldName, type, scheme, settings);
    }

    private static bool IsBoundFromElsewhere(ConnectionSecretField field) =>
        !string.IsNullOrWhiteSpace(field.NamedCredentialName) || !string.IsNullOrWhiteSpace(field.SecretName) && !field.IsOwnedSecret;

    private static bool DestinationsEqual(CredentialDestinations previous, CredentialDestinations next) =>
        previous.AllowInsecureHttp == next.AllowInsecureHttp &&
        previous.Hosts.Hosts.SequenceEqual(next.Hosts.Hosts, StringComparer.OrdinalIgnoreCase);

    private static bool OriginsEqual(IDictionary<string, string> previous, IDictionary<string, string> next)
    {
        var hasPrevious = TryBaseUri(previous, out var previousUri);
        var hasNext = TryBaseUri(next, out var nextUri);
        if (hasPrevious && hasNext)
            return !HttpOrigin.IsCrossOrigin(previousUri, nextUri);
        return hasPrevious == hasNext;
    }

    private static bool TryBaseUri(IDictionary<string, string> settings, out Uri uri)
    {
        uri = null!;
        return settings.TryGetValue(HttpConnectionSettingKeys.BaseUrl, out var baseUrl) &&
            !string.IsNullOrWhiteSpace(baseUrl) &&
            Uri.TryCreate(baseUrl, UriKind.Absolute, out uri!);
    }
}
