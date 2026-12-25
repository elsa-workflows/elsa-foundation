using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Http;

namespace Elsa.Secrets.Management;

internal static class SecretValueInUrl
{
    /// <summary>The binder fills what the body leaves out from the query string, but URLs end up in access logs.</summary>
    public static void Refuse(HttpRequest request)
    {
        if (request.Query.ContainsKey("value"))
            throw new InvalidSecretException("Send the value of a secret in the request body, never in the URL.");
    }
}
