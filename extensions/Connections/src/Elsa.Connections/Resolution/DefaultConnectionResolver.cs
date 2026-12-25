using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Resolution;

internal sealed class DefaultConnectionResolver(
    IConnectionRepository repository,
    IConnectionTypeRegistry types,
    IConnectionCredentialSourceRegistry credentials) : IConnectionResolver
{
    public async ValueTask<IResolvedConnection> ResolveAsync(ConnectionResolveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        if (request.ExpectedIncarnationId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(request.ExpectedIncarnationId);
        if (request.ExpectedVersion is <= 0)
            throw new ArgumentOutOfRangeException(nameof(request.ExpectedVersion));

        if (!string.Equals(request.Owner, ConnectionOwners.Tenant, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConnectionUnavailableException(
                request.Name,
                ConnectionFaultCodes.OwnerNotSupported,
                $"Owner '{request.Owner}' is not valid in v1; only '{ConnectionOwners.Tenant}' is.");
        }

        var name = ConnectionName.Normalize(request.Name);
        var document = await repository.FindAsync(request.TenantId, name, cancellationToken);
        if (document is null)
        {
            throw new ConnectionUnavailableException(
                name,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{name}' was not found in this tenant.");
        }

        // Check the very document returned to the caller; a separate metadata lookup could race recreation.
        if (request.ExpectedIncarnationId is not null &&
            !string.Equals(request.ExpectedIncarnationId, document.Definition.IncarnationId, StringComparison.Ordinal))
        {
            throw new ConnectionUnavailableException(name, ConnectionFaultCodes.IdentityChanged,
                "The connection creation identity no longer matches the selected mapping.");
        }
        if (request.ExpectedVersion is not null && request.ExpectedVersion != document.State.Version)
        {
            throw new ConnectionUnavailableException(name, ConnectionFaultCodes.RevisionChanged,
                "The connection metadata revision no longer matches the required observation.");
        }

        if (request.RequiredType is { Length: > 0 } &&
            !string.Equals(document.Definition.TypeName, request.RequiredType, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConnectionUnavailableException(
                name,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{name}' is type '{document.Definition.TypeName}', not '{request.RequiredType}'.");
        }

        if (string.Equals(document.State.Status, ConnectionStatuses.Revoked, StringComparison.Ordinal) ||
            string.Equals(document.State.Status, ConnectionStatuses.Error, StringComparison.Ordinal) ||
            (!request.AllowNeedsAuthorization &&
             string.Equals(document.State.Status, ConnectionStatuses.NeedsAuthorization, StringComparison.Ordinal)))
        {
            throw new ConnectionUnavailableException(
                name,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{name}' is '{document.State.Status}'.");
        }

        var type = types.Find(document.Definition.TypeName)
            ?? throw new ConnectionUnavailableException(
                name,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{name}' type '{document.Definition.TypeName}' is not registered.");

        var hosts = type.ResolveHosts(new Dictionary<string, string>(document.Definition.Settings, StringComparer.OrdinalIgnoreCase));
        return new ResolvedConnection(document, hosts, credentials);
    }
}
