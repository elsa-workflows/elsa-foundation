using Elsa.Secrets.Auditing;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Management;

/// <summary>The one way to change a stored secret: load it, apply the change, save against the loaded revision, audit.</summary>
internal sealed class SecretEditor(
    ISecretRepository repository,
    ISecretNameValidator nameValidator,
    SecretAuditTrail audit,
    TimeProvider timeProvider)
{
    /// <summary>
    /// Applies <paramref name="change"/>. A missing or deleted secret throws, and so does a save that another writer beat:
    /// with the exception of <paramref name="lostSave"/> when the caller has a more specific one.
    /// </summary>
    public async ValueTask<Secret> EditAsync(
        string tenantId,
        string name,
        string operation,
        Func<Secret, ValueTask> change,
        CancellationToken cancellationToken,
        Func<Secret, Exception>? lostSave = null) =>
        (await ApplyAsync(tenantId, name, operation, required: true, change, lostSave, cancellationToken))!;

    /// <summary>Applies <paramref name="change"/>, or returns <see langword="null"/> for a missing or deleted secret.</summary>
    public ValueTask<Secret?> TryEditAsync(string tenantId, string name, string operation, Func<Secret, ValueTask> change, CancellationToken cancellationToken) =>
        ApplyAsync(tenantId, name, operation, required: false, change, lostSave: null, cancellationToken);

    private ValueTask<Secret?> ApplyAsync(
        string tenantId,
        string name,
        string operation,
        bool required,
        Func<Secret, ValueTask> change,
        Func<Secret, Exception>? lostSave,
        CancellationToken cancellationToken) =>
        audit.RecordFailureAsync(tenantId, operation, name, async () =>
        {
            var loaded = await repository.FindWithRevisionAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
            if (loaded is null or { Secret.Status: SecretStatus.Deleted })
                return required ? throw new InvalidOperationException("Secret not found.") : (Secret?)null;

            var secret = loaded.Secret;
            await change(secret);
            secret.UpdatedAt = timeProvider.GetUtcNow();
            var saved = await repository.SaveAsync(secret, loaded.Revision, cancellationToken);
            if (saved.Status is not SecretRevisionSaveStatus.Saved)
                throw lostSave?.Invoke(secret) ?? new InvalidOperationException(saved.Status is SecretRevisionSaveStatus.NotFound ? "Secret not found." : "Secret changed concurrently.");

            await audit.RecordAsync(tenantId, operation, secret.Name, "succeeded", null, cancellationToken);
            return secret;
        }, cancellationToken);
}
