using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Http;

namespace Elsa.Connections.Management.Update;

/// <summary>
/// Where a connection sends its credentials. An update that changes this for a credential bound from elsewhere needs the
/// bind-secret permission, or it could send that credential to another host.
/// </summary>
internal static class CredentialTarget
{
    public static bool Changes(ConnectionDocument document, IDictionary<string, string> nextSettings)
    {
        if (!HasBoundExistingCredential(document))
            return false;

        return !SettingEquals(document.Definition.Settings, nextSettings, HttpConnectionSettingKeys.AllowedHosts)
            || !OriginsEqual(document.Definition.Settings, nextSettings)
            || !InsecureFlagsEqual(document.Definition.Settings, nextSettings);
    }

    private static bool HasBoundExistingCredential(ConnectionDocument document)
    {
        foreach (var field in document.Definition.SecretFields.Values)
        {
            if (!string.IsNullOrWhiteSpace(field.NamedCredentialName) ||
                string.Equals(field.SourceKind, ConnectionCredentialSourceKinds.NamedCredential, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(field.SecretName) && !field.IsOwnedSecret)
                return true;
        }

        return false;
    }

    private static bool OriginsEqual(IDictionary<string, string> previous, IDictionary<string, string> next)
    {
        var hasPrevious = TryBaseUri(previous, out var previousUri);
        var hasNext = TryBaseUri(next, out var nextUri);
        if (hasPrevious && hasNext)
            return !HttpOrigin.IsCrossOrigin(previousUri, nextUri);
        return hasPrevious == hasNext;
    }

    private static bool InsecureFlagsEqual(IDictionary<string, string> previous, IDictionary<string, string> next) =>
        AllowInsecure(previous) == AllowInsecure(next);

    private static bool SettingEquals(IDictionary<string, string> previous, IDictionary<string, string> next, string key)
    {
        previous.TryGetValue(key, out var left);
        next.TryGetValue(key, out var right);
        return string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool AllowInsecure(IDictionary<string, string> settings) =>
        settings.TryGetValue(HttpConnectionSettingKeys.AllowInsecureHttp, out var flag) &&
        bool.TryParse(flag, out var allowed) &&
        allowed;

    private static bool TryBaseUri(IDictionary<string, string> settings, out Uri uri)
    {
        uri = null!;
        return settings.TryGetValue(HttpConnectionSettingKeys.BaseUrl, out var baseUrl) &&
            !string.IsNullOrWhiteSpace(baseUrl) &&
            Uri.TryCreate(baseUrl, UriKind.Absolute, out uri!);
    }
}
