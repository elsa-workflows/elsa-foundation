using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Management;

internal sealed record PendingCredential(string FieldName, string SecretName, PendingSecretCreation Creation);

/// <summary>The secrets Connections creates for inline credential values, and deletes when no stored connection uses them.</summary>
internal sealed class OwnedSecrets(
    ConnectionSecrets secrets,
    IConnectionStore connectionStore,
    ILogger<OwnedSecrets> logger)
{
    /// <summary>
    /// Check every inline name before any write. For existing fields, retain the version used by the conditional
    /// write after save. A missing owned secret must be recreated only after that save wins.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ManagedSecretState?>> InspectInlineFieldsAsync(
        ConnectionDefinition definition,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        CancellationToken cancellationToken)
    {
        var replacements = new Dictionary<string, ManagedSecretState?>(StringComparer.Ordinal);
        foreach (var (fieldName, input) in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Value))
                continue;

            var target = ConnectionSecrets.Field(definition, fieldName);
            try
            {
                var current = await secrets.Credentials.FindAsync(target, cancellationToken);
                if (IsOwned(definition.SecretFields, fieldName, secrets.Credentials.NameOf(target)))
                    replacements.Add(fieldName, current);
                else if (current is not null)
                    throw NameConflict();
            }
            catch (SecretNameInUseException)
            {
                throw NameConflict();
            }
        }

        return replacements;
    }

    /// <summary>Turns a request's credential field into a stored one, creating the secret for an inline value.</summary>
    public async ValueTask<ConnectionSecretField?> BindAsync(
        ConnectionDefinition definition,
        string fieldName,
        ConnectionSecretFieldInput input,
        bool retainExistingOwnedSecret,
        ICollection<PendingCredential> createdOwnedSecrets,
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

        var target = ConnectionSecrets.Field(definition, fieldName);
        var secretName = secrets.Credentials.NameOf(target);
        try
        {
            var creation = await secrets.Credentials.CreatePendingAsync(target, input.Value, cancellationToken);
            createdOwnedSecrets.Add(new PendingCredential(fieldName, secretName, creation));
        }
        catch (SecretNameInUseException)
        {
            // A deleted secret frees its name, so the holder is live: a concurrent writer created it after the check above.
            throw NameConflict();
        }

        field.SecretName = secretName;
        field.IsOwnedSecret = true;
        return field;
    }

    /// <summary>Deletes the field's secret when Connections owns it and neither the retained fields nor a stored connection use it.</summary>
    public async ValueTask DeleteAsync(
        ConnectionDefinition definition,
        ConnectionSecretField field,
        IEnumerable<ConnectionSecretField>? retainedFields,
        string? excludedConnectionName,
        CancellationToken cancellationToken)
    {
        if (!field.IsOwnedSecret || string.IsNullOrWhiteSpace(field.SecretName) || string.IsNullOrWhiteSpace(definition.IncarnationId))
            return;

        if (retainedFields?.Any(retained =>
                SameName(retained.SecretName, field.SecretName)) == true)
            return;

        var target = ConnectionSecrets.Field(definition, field.FieldName);
        if (!SameName(field.SecretName, secrets.Credentials.NameOf(target)))
            return;

        if (await connectionStore.IsSecretReferencedAsync(definition.TenantId, field.SecretName, excludedConnectionName, cancellationToken))
            return;

        await DeleteOwnedAsync(target, cancellationToken);
    }

    /// <summary>Deletes the tokens the connection was granted. No other connection can use them, so nothing refers to them.</summary>
    public async ValueTask DeleteGrantAsync(ConnectionDefinition definition, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(definition.IncarnationId) ||
            !string.Equals(definition.AuthScheme, HttpAuthSchemes.OAuth2, StringComparison.OrdinalIgnoreCase))
            return;

        await DeleteOwnedAsync(ConnectionSecrets.Field(definition, OAuthGrantFields.Grant), cancellationToken);
    }

    private async ValueTask DeleteOwnedAsync(ManagedSecretField target, CancellationToken cancellationToken)
    {
        const int maxAttempts = 8;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await secrets.Credentials.DeleteAsync(target, cancellationToken);
                return;
            }
            catch (SecretNameInUseException)
            {
                // A successor with the same name belongs to someone else. Leave it untouched.
                return;
            }
            catch (SecretChangedException) when (attempt < maxAttempts)
            {
                // A rotation, or a run that refreshed the tokens, came in between. The new value has to go too.
            }
        }
    }

    /// <summary>
    /// Deletes the owned secrets a failed create or update created before its save was confirmed. Each is attempted
    /// whatever the others did, and one that a stored connection references (a save that committed and then failed)
    /// is kept. A changed or replaced secret is left alone. Each failure is logged and none escapes.
    /// </summary>
    public async ValueTask RollBackAsync(
        string tenantId,
        string connectionName,
        IReadOnlyCollection<PendingCredential> createdOwnedSecrets,
        string operation)
    {
        foreach (var field in createdOwnedSecrets)
        {
            try
            {
                if (await connectionStore.IsSecretReferencedAsync(tenantId, field.SecretName, excludedConnectionName: null, CancellationToken.None))
                    field.Creation.Commit();
                else
                    await field.Creation.RollBackAsync();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Could not roll back secret '{SecretName}' of connection '{ConnectionName}' field '{FieldName}' after its {Operation} failed.",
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
