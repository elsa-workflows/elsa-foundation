using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Connections.Management;

/// <summary>The secrets Connections creates for inline credential values, and deletes when no stored connection uses them.</summary>
internal sealed class OwnedSecrets(
    ISecretManager secretManager,
    IConnectionRepository repository,
    IOptions<WritableSecretStoreOptions> writableSecretStore,
    ILogger<OwnedSecrets> logger)
{
    /// <summary>Refuses an inline value whose managed secret name is held by a secret this connection does not own.</summary>
    public async ValueTask EnsureNamesAvailableAsync(
        string tenantId,
        string connectionName,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        IDictionary<string, ConnectionSecretField>? previous,
        CancellationToken cancellationToken)
    {
        foreach (var (fieldName, input) in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Value))
                continue;

            var ownedSecretName = ConnectionName.OwnedSecretName(connectionName, fieldName);
            if (await secretManager.FindAsync(tenantId, ownedSecretName, cancellationToken) is null)
                continue;

            var canRotateExistingOwnedSecret = previous is not null &&
                IsOwned(previous, fieldName, ownedSecretName);
            if (!canRotateExistingOwnedSecret)
                throw NameConflict();
        }
    }

    /// <summary>Turns a request's credential field into a stored one, creating the secret for an inline value.</summary>
    public async ValueTask<ConnectionSecretField?> BindAsync(
        string tenantId,
        string connectionName,
        string fieldName,
        ConnectionSecretFieldInput input,
        bool retainExistingOwnedSecret,
        ICollection<ConnectionSecretField> createdOwnedSecrets,
        CancellationToken cancellationToken)
    {
        var field = new ConnectionSecretField
        {
            FieldName = fieldName,
            SourceKind = SourceKindOf(input)
        };

        if (string.Equals(field.SourceKind, ConnectionCredentialSourceKinds.NamedCredential, StringComparison.OrdinalIgnoreCase))
        {
            field.NamedCredentialName = input.NamedCredentialName;
            return field;
        }

        if (!string.IsNullOrWhiteSpace(input.ExistingSecretName))
        {
            field.SecretName = input.ExistingSecretName.Trim();
            field.IsOwnedSecret = retainExistingOwnedSecret;
            return field;
        }

        if (string.IsNullOrWhiteSpace(input.Value))
            return null;

        var secretName = ConnectionName.OwnedSecretName(connectionName, fieldName);
        if (await secretManager.FindAsync(tenantId, secretName, cancellationToken) is not null)
            throw NameConflict();

        try
        {
            await CreateAsync(tenantId, connectionName, fieldName, secretName, input.Value, cancellationToken);
        }
        catch (SecretNameInUseException)
        {
            // A deleted secret frees its name, so the holder is live: a concurrent writer created it after the check above.
            throw NameConflict();
        }

        field.SecretName = secretName;
        field.IsOwnedSecret = true;
        createdOwnedSecrets.Add(field);
        return field;
    }

    public async ValueTask CreateAsync(
        string tenantId,
        string connectionName,
        string fieldName,
        string secretName,
        string value,
        CancellationToken cancellationToken) =>
        await secretManager.CreateAsync(tenantId, new CreateSecretRequest
        {
            Name = secretName,
            DisplayName = $"{connectionName} {fieldName}",
            TypeName = SecretTypeNames.Text,
            StoreName = DefaultWritableSecretStore.ResolveName(writableSecretStore.Value.DefaultWritableStoreName),
            Value = value,
            Tags = ["owned-by-connection", connectionName]
        }, cancellationToken);

    /// <summary>Deletes the field's secret when Connections owns it and neither the retained fields nor a stored connection use it.</summary>
    public async ValueTask DeleteAsync(
        string tenantId,
        ConnectionSecretField field,
        IEnumerable<ConnectionSecretField>? retainedFields,
        string? excludedConnectionName,
        CancellationToken cancellationToken)
    {
        if (!field.IsOwnedSecret || string.IsNullOrWhiteSpace(field.SecretName))
            return;

        if (retainedFields?.Any(retained =>
                SameName(retained.SecretName, field.SecretName)) == true)
            return;

        if (await repository.IsSecretReferencedAsync(tenantId, field.SecretName, excludedConnectionName, cancellationToken))
            return;

        await secretManager.DeleteAsync(tenantId, field.SecretName, cancellationToken);
    }

    /// <summary>
    /// Deletes the owned secrets a failed create or update created before its save was confirmed. Each is attempted
    /// whatever the others did, and one that a stored connection references (a save that committed and then failed)
    /// is kept. Each failure is logged and none escapes. A secret that could not be deleted stays Active and
    /// unreferenced.
    /// </summary>
    public async ValueTask RollBackAsync(
        string tenantId,
        string connectionName,
        IReadOnlyCollection<ConnectionSecretField> createdOwnedSecrets,
        string operation)
    {
        foreach (var field in createdOwnedSecrets)
        {
            try
            {
                await DeleteAsync(tenantId, field, retainedFields: null, excludedConnectionName: null, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Could not roll back secret '{SecretName}' of connection '{ConnectionName}' field '{FieldName}' after its {Operation} failed; it stays Active and unreferenced.",
                    field.SecretName, connectionName, field.FieldName, operation);
            }
        }
    }

    public static bool IsOwned(
        IDictionary<string, ConnectionSecretField> previous,
        string fieldName,
        string? selectedSecretName) =>
        previous.TryGetValue(fieldName, out var previousField) &&
        previousField.IsOwnedSecret &&
        SameName(previousField.SecretName, selectedSecretName);

    public static bool SameName(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string SourceKindOf(ConnectionSecretFieldInput input) =>
        string.IsNullOrWhiteSpace(input.SourceKind)
            ? ConnectionCredentialSourceKinds.Secret
            : input.SourceKind.Trim();

    private static ArgumentException NameConflict() =>
        new("An existing secret conflicts with this connection's managed credential name.", "input");
}
