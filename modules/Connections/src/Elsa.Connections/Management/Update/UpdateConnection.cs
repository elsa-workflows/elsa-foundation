using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Persistence;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Management.Update;

/// <summary>
/// Updates a connection. The order of its writes decides how a failure surfaces (see issue #2855):
/// <list type="number">
/// <item><description>
/// The stored connection is read (a missing one returns null). Its type and scheme, the request's settings and its
/// credential sources are checked, and only then the permission gate is asked.
/// </description></item>
/// <item><description>
/// The bind-secret gate, whether each referenced secret is available, whether the host allows each named credential, and
/// whether an existing secret holds a managed credential name.
/// </description></item>
/// <item><description>
/// Secrets for fields that move to an inline value are created, and the connection is saved. A failure up to here
/// deletes those secrets again, best-effort and without the request's cancellation, unless a stored connection uses them.
/// </description></item>
/// <item><description>
/// New values for secrets the stored connection already resolves are written only now, so a request that loses the save
/// leaves what the stored connection resolves unchanged.
/// </description></item>
/// <item><description>The secrets the save stopped referencing are deleted, even when a write failed.</description></item>
/// </list>
/// </summary>
internal sealed class UpdateConnection(
    IConnectionRepository repository,
    IConnectionTypeRegistry types,
    IAuthenticationSchemeRegistry schemes,
    IConnectionPermissionGate permissionGate,
    CredentialSources credentialSources,
    OwnedSecrets ownedSecrets,
    ReplacedCredentials replacedCredentials,
    TimeProvider timeProvider,
    ILogger<UpdateConnection> logger)
{
    public async ValueTask<ConnectionMetadata?> HandleAsync(string tenantId, string name, UpdateConnectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await UpdateCoreAsync(tenantId, name, request, cancellationToken);
        }
        catch (ConnectionCredentialWriteException failure)
        {
            logger.LogError(failure.InnerException,
                "Could not finish updating connection '{ConnectionName}': credential fields {FieldNames} failed after the update was saved.",
                failure.ConnectionName, failure.FieldNames);
            throw;
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            // Nothing after the save escapes raw (the post-save steps throw only the exceptions excluded here), so this is a pre-save failure.
            throw StoreFaults.NotSaved(logger, ConnectionName.Normalize(name), "update", exception);
        }
    }

    private async ValueTask<ConnectionMetadata?> UpdateCoreAsync(string tenantId, string name, UpdateConnectionRequest request, CancellationToken cancellationToken)
    {
        var document = await repository.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return null;

        var type = types.Find(document.Definition.TypeName)
            ?? throw new ArgumentException($"Unknown connection type '{document.Definition.TypeName}'.", nameof(request));
        var scheme = schemes.Find(document.Definition.AuthScheme)
            ?? throw new ArgumentException($"Unknown authentication scheme '{document.Definition.AuthScheme}'.", nameof(request));
        if (request.Settings is not null)
            ConnectionSettingsValidator.Validate(type, scheme, request.Settings);
        if (request.SecretFields is not null)
            CredentialSources.ValidateShape(request.SecretFields);

        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        await scheme.ValidateAsync(tenantId, cancellationToken);

        IDictionary<string, ConnectionSecretField>? previousSecretFields = null;
        IDictionary<string, ConnectionSecretField>? nextSecretFields = null;
        var ownedSecretValues = new List<ReplacementValue>();
        if (request.DisplayName is not null)
            document.Definition.DisplayName = request.DisplayName.Trim();
        if (request.Settings is not null)
        {
            if (CredentialTarget.Changes(document, request.Settings, type, scheme))
                await permissionGate.EnsureBindSecretAsync(tenantId, cancellationToken);
            document.Definition.Settings = new Dictionary<string, string>(request.Settings, StringComparer.OrdinalIgnoreCase);
        }
        if (request.Tags is not null)
            document.Definition.Tags = [..request.Tags];

        var inputs = request.SecretFields ?? new Dictionary<string, ConnectionSecretFieldInput>();
        await credentialSources.EnsureMayBindAsync(tenantId, inputs, cancellationToken);
        var retained = await credentialSources.ValidateBindingsAsync(tenantId, inputs, document.Definition, cancellationToken);
        credentialSources.EnsureNamedCredentialsAllowed(tenantId, type, scheme, document.Definition.Settings, document.Definition.SecretFields, inputs);

        var createdOwnedSecrets = new List<PendingCredential>();
        try
        {
            if (request.SecretFields is not null)
            {
                previousSecretFields = document.Definition.SecretFields;
                var replacements = await ownedSecrets.InspectInlineFieldsAsync(document.Definition, request.SecretFields, cancellationToken);
                nextSecretFields = await MergeSecretFieldsAsync(
                    document.Definition, replacements, retained, request.SecretFields, ownedSecretValues, createdOwnedSecrets, cancellationToken);
                document.Definition.SecretFields = nextSecretFields;
            }

            document.State.UpdatedAt = timeProvider.GetUtcNow();
            await repository.SaveAndAdvanceAsync(document, cancellationToken);
            foreach (var credential in createdOwnedSecrets)
                credential.Creation.Commit();
        }
        catch
        {
            // Not confirmed saved, so the secrets created for fields moving to inline storage go. One the stored
            // connection references, after a save that committed and then failed, is kept.
            await ownedSecrets.RollBackAsync(tenantId, document.Definition.Name, createdOwnedSecrets, "update");
            throw;
        }

        // The save has committed, so finish its secret writes even when the request is cancelled now.
        // Cleanup of the secrets the save replaced must run even when a rotation fails, or they stay Active and unreferenced.
        var rotationFailed = true;
        try
        {
            await replacedCredentials.WriteAsync(document.Definition, ownedSecretValues);
            rotationFailed = false;
        }
        finally
        {
            try
            {
                if (previousSecretFields is not null && nextSecretFields is not null)
                    await replacedCredentials.DeleteReplacedAsync(document.Definition, previousSecretFields, nextSecretFields, CancellationToken.None);
            }
            catch (ConnectionCredentialWriteException cleanupFailure) when (rotationFailed)
            {
                // The rotation failure is the one the caller needs to see; it must not be replaced by a cleanup failure.
                logger.LogWarning(cleanupFailure.InnerException,
                    "Could not delete the replaced secrets of connection '{ConnectionName}' credential fields {FieldNames}; not reported because a credential write failed first. They stay Active and unreferenced.",
                    cleanupFailure.ConnectionName, cleanupFailure.FieldNames);
            }
        }

        return document.ToMetadata();
    }

    private async ValueTask<IDictionary<string, ConnectionSecretField>> MergeSecretFieldsAsync(
        ConnectionDefinition definition,
        IReadOnlyDictionary<string, ManagedSecretState?> replacements,
        IReadOnlySet<string> retained,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        ICollection<ReplacementValue> ownedSecretValues,
        ICollection<PendingCredential> createdOwnedSecrets,
        CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, ConnectionSecretField>(definition.SecretFields, StringComparer.Ordinal);
        foreach (var (fieldName, input) in inputs)
        {
            if (!CredentialSources.CarriesCredential(input))
                continue;

            if (replacements.TryGetValue(fieldName, out var current))
            {
                // The stored binding stays in place. Only its value changes after the save wins.
                ownedSecretValues.Add(new ReplacementValue(fieldName, input.Value!, current));
                continue;
            }

            var field = await ownedSecrets.BindAsync(
                definition, fieldName, input, retained.Contains(fieldName), createdOwnedSecrets, cancellationToken);
            if (field is not null)
                fields[fieldName] = field;
        }

        return fields;
    }
}
