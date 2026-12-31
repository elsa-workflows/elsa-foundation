using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Credentials;

namespace Elsa.Connections.Resolution;

internal sealed class ResolvedConnection(
    ConnectionDocument document,
    IConnectionTypeProvider type,
    IAuthenticationSchemeProvider? scheme,
    IConnectionCredentialSourceRegistry credentials) : IResolvedConnection
{
    public string TenantId => document.Definition.TenantId;
    public string Name => document.Definition.Name;
    public string TypeName => document.Definition.TypeName;
    public string AuthScheme => document.Definition.AuthScheme;
    public string Owner => document.Definition.Owner;
    public string Status => document.State.Status;
    public int Version { get; } = document.State.Version;
    public string? IncarnationId { get; } = string.IsNullOrWhiteSpace(document.Definition.IncarnationId) ? null : document.Definition.IncarnationId;
    public IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>(document.Definition.Settings, StringComparer.OrdinalIgnoreCase);
    public AllowedHostsPolicy Hosts => type.ResolveHosts(Settings);

    public CredentialBinding DescribeCredential(string fieldName)
    {
        if (!document.Definition.SecretFields.TryGetValue(fieldName, out var field))
            return new CredentialBinding(Source: null, Destinations(fieldName));

        var request = Request(fieldName, field);
        credentials.Get(field.SourceKind).EnsureAllowed(request);
        var name = field.NamedCredentialName ?? field.SecretName;
        return new CredentialBinding($"{field.SourceKind}:{name?.Trim()}".ToLowerInvariant(), request.Destinations);
    }

    public async ValueTask<SensitiveValue> GetSensitiveAsync(string fieldName, CancellationToken cancellationToken = default)
    {
        if (!document.Definition.SecretFields.TryGetValue(fieldName, out var field))
        {
            throw new ConnectionUnavailableException(
                Name,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{Name}' has no secret field '{fieldName}'.");
        }

        return await credentials.Get(field.SourceKind).ResolveAsync(Request(fieldName, field), cancellationToken);
    }

    private ConnectionCredentialRequest Request(string fieldName, ConnectionSecretField field)
    {
        if (field.IsOwnedSecret && IncarnationId is null)
            throw new ConnectionUnavailableException(Name, ConnectionFaultCodes.Unavailable,
                $"Connection '{Name}' requires the credential field '{fieldName}' to be linked again.");

        return new ConnectionCredentialRequest
        {
            TenantId = TenantId,
            ConnectionName = Name,
            FieldName = fieldName,
            SourceKind = field.SourceKind,
            SecretName = field.SecretName,
            ExpectedSecretOwnerId = field.IsOwnedSecret ? IncarnationId : null,
            NamedCredentialName = field.NamedCredentialName,
            Destinations = Destinations(fieldName)
        };
    }

    private CredentialDestinations Destinations(string fieldName) => ConnectionDestinations.Of(fieldName, type, scheme, Settings);

    public override string ToString() => $"Connection({TenantId}/{Name})";

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
