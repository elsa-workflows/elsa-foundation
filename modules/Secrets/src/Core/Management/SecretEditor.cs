using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Persistence;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management;

/// <summary>The one way to change a stored secret: load it, apply the change, save against the loaded revision, audit.</summary>
internal sealed class SecretEditor(
    ISecretRecordStore recordStore,
    ISecretNameValidator nameValidator,
    SecretAuditTrail audit,
    TimeProvider timeProvider,
    ILogger<SecretEditor>? logger = null)
{
    /// <summary>
    /// Applies <paramref name="change"/>. A missing or deleted secret throws, and so does a save that another writer beat:
    /// with the exception of <paramref name="lostSave"/> when the caller has a more specific one.
    /// </summary>
    public async Task<Secret> EditAsync(
        string tenantId,
        string name,
        string operation,
        Func<SecretRevisionedRecord, Task> change,
        CancellationToken cancellationToken,
        Func<Secret, Exception>? lostSave = null,
        bool requireAuditDelivery = false) =>
        (await ApplyAsync(tenantId, name, operation, required: true, change, lostSave, requireAuditDelivery, cancellationToken))!;

    /// <summary>Applies <paramref name="change"/>, or returns <see langword="null"/> for a missing or deleted secret.</summary>
    public Task<Secret?> TryEditAsync(string tenantId, string name, string operation, Func<Secret, Task> change, CancellationToken cancellationToken) =>
        ApplyAsync(tenantId, name, operation, required: false, record => change(record.Secret), lostSave: null, requireAuditDelivery: false, cancellationToken);

    private Task<Secret?> ApplyAsync(
        string tenantId,
        string name,
        string operation,
        bool required,
        Func<SecretRevisionedRecord, Task> change,
        Func<Secret, Exception>? lostSave,
        bool requireAuditDelivery,
        CancellationToken cancellationToken) =>
        SecretWriteAudit.RunAsync(audit, tenantId, operation, name, logger, async attempt =>
        {
            var loaded = await recordStore.FindWithRevisionAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
            if (loaded is null or { Secret.Status: SecretStatus.Deleted })
                return required ? throw new SecretNotFoundException() : (Secret?)null;

            var secret = loaded.Secret;
            attempt.SecretId = secret.Id;
            try
            {
                await change(loaded);
            }
            catch (Exception exception) when (exception is SecretNameInUseException or SecretNotFoundException)
            {
                // The change rejected the name holder. Losing it later during the save still identifies this record.
                attempt.SecretId = null;
                throw;
            }

            secret.UpdatedAt = timeProvider.GetUtcNow();
            var saved = await recordStore.SaveAsync(secret, loaded.Revision, cancellationToken);
            if (saved.Status is not SecretRevisionSaveStatus.Saved)
                throw lostSave?.Invoke(secret) ?? (saved.Status is SecretRevisionSaveStatus.NotFound ? new SecretNotFoundException() : new SecretChangedException());

            await attempt.RecordSuccessAsync(secret.Name, requireAuditDelivery, cancellationToken);
            return secret;
        }, cancellationToken);
}
