using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Persistence;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Management.Create;

/// <summary>
/// Creates a connection. The order of its writes decides how a failure surfaces (see issue #2855):
/// <list type="number">
/// <item><description>The name, owner, type, scheme, settings and credential sources are checked, and only then the permission gate is asked.</description></item>
/// <item><description>The bind-secret gate, whether each referenced secret is available, and whether the host allows each named credential.</description></item>
/// <item><description>The connection row is added, so a taken name is a 409.</description></item>
/// <item><description>A managed secret name held by another secret is a 400 and rolls the row back.</description></item>
/// <item><description>The owned secrets are written and the row is saved.</description></item>
/// </list>
/// A create that fails before its save is confirmed rolls back best-effort, without the request's cancellation. Each
/// failed step is logged, and the request's own failure is the one thrown.
/// </summary>
internal sealed class CreateConnection(
    IConnectionRepository repository,
    IConnectionTypeRegistry types,
    IAuthenticationSchemeRegistry schemes,
    IConnectionPermissionGate permissionGate,
    CredentialSources credentialSources,
    OwnedSecrets ownedSecrets,
    TimeProvider timeProvider,
    ILogger<CreateConnection> logger)
{
    public async ValueTask<ConnectionMetadata> HandleAsync(string tenantId, CreateConnectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(request);
        ConnectionName.Validate(request.Name);
        try
        {
            return await CreateCoreAsync(tenantId, request, cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.NotSaved(logger, ConnectionName.Normalize(request.Name), "create", exception);
        }
    }

    private async ValueTask<ConnectionMetadata> CreateCoreAsync(string tenantId, CreateConnectionRequest request, CancellationToken cancellationToken)
    {
        ValidateOwner(request.Owner);

        var name = ConnectionName.Normalize(request.Name);
        var type = types.Find(request.TypeName)
            ?? throw new ArgumentException($"Unknown connection type '{request.TypeName}'.", nameof(request));
        if (!type.Descriptor.SupportedSchemes.Contains(request.AuthScheme, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Connection type '{type.Descriptor.Name}' does not support scheme '{request.AuthScheme}'.", nameof(request));
        var scheme = schemes.Find(request.AuthScheme)
            ?? throw new ArgumentException($"Unknown authentication scheme '{request.AuthScheme}'.", nameof(request));
        ConnectionSettingsValidator.Validate(type, scheme, request.Settings);
        CredentialSources.ValidateShape(request.SecretFields);
        CredentialSources.EnsureRequiredPresent(scheme.Descriptor, request.SecretFields);
        if (request.Tags is null)
            throw new ArgumentException("Connection tags cannot be null.", nameof(request));
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        await scheme.ValidateAsync(tenantId, cancellationToken);
        await credentialSources.EnsureMayBindAsync(tenantId, request.SecretFields, cancellationToken);
        await credentialSources.EnsureExistingSecretsAvailableAsync(tenantId, request.SecretFields, cancellationToken);
        credentialSources.EnsureNamedCredentialsAllowed(tenantId, type, scheme, request.Settings,
            stored: new Dictionary<string, ConnectionSecretField>(), request.SecretFields);

        var now = timeProvider.GetUtcNow();
        var document = new ConnectionDocument
        {
            Definition = new ConnectionDefinition
            {
                IncarnationId = Guid.NewGuid().ToString("N"),
                TenantId = tenantId,
                Name = name,
                DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? name : request.DisplayName.Trim(),
                TypeName = type.Descriptor.Name,
                AuthScheme = request.AuthScheme,
                Settings = new Dictionary<string, string>(request.Settings, StringComparer.OrdinalIgnoreCase),
                ManagedBy = ConnectionManagedBy.Studio,
                Owner = ConnectionOwners.Tenant,
                Tags = [..request.Tags]
            },
            State = new ConnectionState
            {
                Status = InitialStatus(scheme.Descriptor, request.Settings),
                CreatedAt = now
            }
        };

        // Read before the save, which may write the next version back onto the document.
        var addedVersion = document.State.Version;
        if (!await repository.TryAddAsync(document, cancellationToken))
            throw new ConnectionConflictException(name);

        var createdOwnedSecrets = new List<ConnectionSecretField>();
        try
        {
            await ownedSecrets.EnsureNamesAvailableAsync(tenantId, name, request.SecretFields, previous: null, cancellationToken);
            await WriteSecretFieldsAsync(tenantId, name, request.SecretFields, document.Definition.SecretFields, createdOwnedSecrets, cancellationToken);
            await repository.SaveAndAdvanceAsync(document, cancellationToken);
        }
        catch
        {
            // The request's own failure is the one to report: the rollback never throws and ignores the request's cancellation.
            await RollBackAsync(tenantId, name, addedVersion, createdOwnedSecrets);
            throw;
        }

        return document.ToMetadata();
    }

    private async ValueTask WriteSecretFieldsAsync(
        string tenantId,
        string connectionName,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        IDictionary<string, ConnectionSecretField> fields,
        ICollection<ConnectionSecretField> createdOwnedSecrets,
        CancellationToken cancellationToken)
    {
        foreach (var (fieldName, input) in inputs)
        {
            var field = await ownedSecrets.BindAsync(tenantId, connectionName, fieldName, input, false, createdOwnedSecrets, cancellationToken);
            if (field is not null)
                fields[fieldName] = field;
        }
    }

    /// <summary>
    /// Removes what a failed create left behind: first the connection row, but only while it is still at the version
    /// this create added it at, then the owned secrets it created. Every step is attempted whatever the earlier ones
    /// did, each failure is logged, and none escapes, so the create's original failure is the one the caller sees.
    /// </summary>
    private async ValueTask RollBackAsync(string tenantId, string name, int addedVersion, IReadOnlyCollection<ConnectionSecretField> createdOwnedSecrets)
    {
        try
        {
            // A row at another version was saved since (this create's own save committing before it failed, or another
            // request's connection after a concurrent delete), so it stays, and so do the secrets it references.
            await repository.DeleteAsync(tenantId, name, addedVersion, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Could not remove connection '{ConnectionName}' after its create failed; delete it before creating it again.", name);
        }

        await ownedSecrets.RollBackAsync(tenantId, name, createdOwnedSecrets, "create");
    }

    private static void ValidateOwner(string owner)
    {
        if (!string.Equals(owner, ConnectionOwners.Tenant, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Only owner '{ConnectionOwners.Tenant}' is valid in v1.", nameof(owner));
    }

    /// <summary>
    /// Interactive schemes start in <see cref="ConnectionStatuses.NeedsAuthorization"/> until a grant
    /// exists. Client-credentials OAuth2 is the exception: it can acquire a grant without a user, so
    /// it is created <see cref="ConnectionStatuses.Ready"/> even though the oauth2 scheme descriptor
    /// reports <see cref="AuthSchemeDescriptor.HasInteractiveAuthorization"/>.
    /// </summary>
    private static string InitialStatus(AuthSchemeDescriptor scheme, IDictionary<string, string> settings)
    {
        if (!scheme.HasInteractiveAuthorization)
            return ConnectionStatuses.Ready;

        if (settings.TryGetValue(HttpOAuth2SettingKeys.GrantType, out var grantType) &&
            string.Equals(grantType, HttpOAuth2GrantTypes.ClientCredentials, StringComparison.OrdinalIgnoreCase))
            return ConnectionStatuses.Ready;

        return ConnectionStatuses.NeedsAuthorization;
    }
}
