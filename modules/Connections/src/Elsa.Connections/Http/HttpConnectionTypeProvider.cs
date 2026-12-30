using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Http;

internal sealed class HttpConnectionTypeProvider : IConnectionTypeProvider
{
    public ConnectionTypeDescriptor Descriptor { get; } = new(
        ConnectionTypeNames.Http,
        "HTTP",
        [HttpAuthSchemes.ApiKey, HttpAuthSchemes.Basic, HttpAuthSchemes.Bearer, HttpAuthSchemes.OAuth2],
        [
            new ConnectionSettingField(HttpConnectionSettingKeys.BaseUrl, "Base URL", "url"),
            new ConnectionSettingField(HttpConnectionSettingKeys.AllowedHosts, "Allowed hosts", "text"),
            new ConnectionSettingField(HttpConnectionSettingKeys.AllowInsecureHttp, "Allow insecure HTTP", "checkbox")
        ],
        AllowedHostsPolicy.UserDeclared);

    public AllowedHostsPolicy ResolveHosts(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var hosts = new List<string>();
        if (settings.TryGetValue(HttpConnectionSettingKeys.AllowedHosts, out var allowed) && !string.IsNullOrWhiteSpace(allowed))
        {
            hosts.AddRange(allowed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }

        hosts.AddRange(EndpointsOf(settings).Select(endpoint => endpoint.IdnHost));
        return new AllowedHostsPolicy(AllowedHostsPolicy.UserDeclaredKind, hosts);
    }

    public IReadOnlyList<Uri> EndpointsOf(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue(HttpConnectionSettingKeys.BaseUrl, out var baseUrl) && Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint)
            ? [endpoint]
            : [];

    public Task<ConnectionTestResult> TestAsync(IResolvedConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!string.Equals(connection.TypeName, ConnectionTypeNames.Http, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new ConnectionTestResult
            {
                Succeeded = false,
                Message = $"Connection '{connection.Name}' is not an http connection."
            });
        }

        return Task.FromResult(new ConnectionTestResult
        {
            Succeeded = true,
            Message = $"HTTP connection '{connection.Name}' ({connection.AuthScheme}) is ready."
        });
    }
}
