using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Secrets.Core.Management;

namespace Elsa.Connections.Management.Update;

/// <summary>
/// The secret writes that finish an update after its save has committed. Every field is attempted. A value changed by
/// another request is a <see cref="ConnectionConflictException"/> (HTTP 409) instead of an overwrite, and any other failure
/// is a <see cref="ConnectionCredentialWriteException"/> (HTTP 500), which is not hidden behind a 409.
/// </summary>
internal sealed class ReplacedCredentials(ConnectionSecrets secrets, OwnedSecrets ownedSecrets)
{
    public async Task WriteAsync(ConnectionDefinition definition, IEnumerable<ReplacementValue> values)
    {
        var connectionName = definition.Name;
        // Every field is attempted: one that lost a race must not stop the others from taking their new values.
        var conflictedFields = new List<string>();
        var faultedFields = new List<string>();
        var faults = new List<Exception>();
        foreach (var value in values)
        {
            var target = ConnectionSecrets.Field(definition, value.FieldName);
            try
            {
                if (value.Current is null)
                {
                    await secrets.Credentials.CreateAsync(target, value.Value, cancellationToken: CancellationToken.None);
                    continue;
                }

                await secrets.Credentials.RotateAsync(target, value.Value, value.Current, CancellationToken.None);
            }
            catch (Exception exception) when (exception is SecretNameInUseException ||
                value.Current is not null && exception is (SecretChangedException or SecretNotFoundException or SecretVersionConflictException))
            {
                conflictedFields.Add(value.FieldName);
            }
            catch (Exception exception)
            {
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

    public async Task DeleteReplacedAsync(
        ConnectionDefinition definition,
        IDictionary<string, ConnectionSecretField> previous,
        IDictionary<string, ConnectionSecretField> next,
        CancellationToken cancellationToken)
    {
        var connectionName = definition.Name;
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
                await ownedSecrets.DeleteAsync(definition, field, next.Values, excludedConnectionName: null, cancellationToken);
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

    private static string QuoteAll(IEnumerable<string> fields) => string.Join(", ", fields.Select(field => $"'{field}'"));
}
