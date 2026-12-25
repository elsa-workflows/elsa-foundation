using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Management.Update;

/// <summary>
/// The secret writes that finish an update after its save has committed. Every field is attempted. A value changed by
/// another request is a <see cref="ConnectionConflictException"/> (HTTP 409) instead of an overwrite, and any other failure
/// is a <see cref="ConnectionCredentialWriteException"/> (HTTP 500), which is not hidden behind a 409.
/// </summary>
internal sealed class ReplacedCredentials(ISecretManager secretManager, OwnedSecrets ownedSecrets, ILogger<ReplacedCredentials> logger)
{
    public async ValueTask WriteAsync(string tenantId, string connectionName, IEnumerable<ReplacementValue> values)
    {
        // Every field is attempted: one that lost a race must not stop the others from taking their new values.
        var conflictedFields = new List<string>();
        var faultedFields = new List<string>();
        var faults = new List<Exception>();
        foreach (var value in values)
        {
            try
            {
                if (value.Current is null)
                {
                    await ownedSecrets.CreateAsync(tenantId, connectionName, value.FieldName, value.SecretName, value.Value, CancellationToken.None);
                    continue;
                }

                // Expecting the version read before the save keeps a later writer's value instead of overwriting it.
                await secretManager.RotateAsync(tenantId, value.SecretName, new RotateSecretRequest
                {
                    Value = value.Value,
                    ExpectedVersion = value.Current.CurrentVersion
                }, CancellationToken.None);
            }
            catch (Exception exception) when (exception is SecretVersionConflictException or SecretNameInUseException)
            {
                // A later rotation, or (for a deferred create) a concurrent writer that took the name.
                conflictedFields.Add(value.FieldName);
            }
            catch (Exception exception)
            {
                if (exception is InvalidOperationException and not SecretStoreConfigurationException &&
                    value.Current is not null &&
                    await ChangedConcurrentlyAsync(tenantId, value.SecretName, value.Current))
                {
                    conflictedFields.Add(value.FieldName);
                    continue;
                }

                faultedFields.Add(value.FieldName);
                faults.Add(exception);
            }
        }

        if (faults.Count > 0)
        {
            // A genuine fault outranks a conflict: reporting a retryable 409 would hide it.
            // The message names every field that was not written; the store's failure(s) travel as the inner exception.
            var unwritten = faultedFields.Concat(conflictedFields).ToArray();
            throw new ConnectionCredentialWriteException(
                connectionName,
                unwritten,
                $"Connection '{connectionName}' credential(s) {QuoteAll(unwritten)} were not written. Its other changes were saved.",
                faults.Count == 1 ? faults[0] : new AggregateException(faults));
        }

        if (conflictedFields.Count > 0)
        {
            throw new ConnectionConflictException(
                connectionName,
                $"Connection '{connectionName}' credential(s) {QuoteAll(conflictedFields)} changed by another request, so this update did not write the new value(s). Its other changes were saved.");
        }
    }

    public async ValueTask DeleteReplacedAsync(
        string tenantId,
        string connectionName,
        IDictionary<string, ConnectionSecretField> previous,
        IDictionary<string, ConnectionSecretField> next,
        CancellationToken cancellationToken)
    {
        // Every replaced field is attempted: one secret that cannot be deleted must not leave the others Active and unreferenced.
        var failedFields = new List<string>();
        var failures = new List<Exception>();
        foreach (var (fieldName, field) in previous)
        {
            if (next.TryGetValue(fieldName, out var current) &&
                OwnedSecrets.SameName(current.SecretName, field.SecretName))
                continue;

            try
            {
                // No connection is excluded: the stored document (this save, or a concurrent update after it) counts as a reference.
                await ownedSecrets.DeleteAsync(tenantId, field, next.Values, excludedConnectionName: null, cancellationToken);
            }
            catch (Exception exception)
            {
                failedFields.Add(fieldName);
                failures.Add(exception);
            }
        }

        if (failures.Count > 0)
        {
            throw new ConnectionCredentialWriteException(
                connectionName,
                failedFields,
                $"Connection '{connectionName}' was updated, but the replaced secret(s) of credential(s) {QuoteAll(failedFields)} could not be deleted and stay Active and unreferenced.",
                failures.Count == 1 ? failures[0] : new AggregateException(failures));
        }
    }

    /// <summary>
    /// Secrets reports a rotate of a secret that vanished, or (without an expected version) one a concurrent writer
    /// moved, as a plain <see cref="InvalidOperationException"/>. Reading the secret again tells a concurrent writer
    /// apart from a genuine fault: it is gone, or its version, status or update time differs from what was read.
    /// </summary>
    private async ValueTask<bool> ChangedConcurrentlyAsync(string tenantId, string secretName, SecretMetadata read)
    {
        try
        {
            var current = await secretManager.FindAsync(tenantId, secretName, CancellationToken.None);
            return current is null ||
                read.CurrentVersion != current.CurrentVersion || read.Status != current.Status || read.UpdatedAt != current.UpdatedAt;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not re-read secret '{SecretName}' to classify a failed write; reporting the original failure.", secretName);
            return false;
        }
    }

    private static string QuoteAll(IEnumerable<string> fields) => string.Join(", ", fields.Select(field => $"'{field}'"));
}
